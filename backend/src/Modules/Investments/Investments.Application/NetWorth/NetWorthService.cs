using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Application.Accounts;
using Finance.Domain.Accounts;
using Investments.Application.Abstractions;
using Investments.Application.Fx;
using Investments.Application.Portfolio;
using Investments.Domain;
using Microsoft.EntityFrameworkCore;

namespace Investments.Application.NetWorth;

public sealed record NetWorthLine(string Group, string Name, decimal Value);

public sealed record NetWorthBreakdown(
    DateOnly Date,
    decimal Assets,
    decimal Liabilities,
    decimal NetWorth,
    decimal Cash,
    decimal Investments,
    decimal ManualAssets,
    IReadOnlyList<NetWorthLine> Lines,
    decimal Restricted = 0,
    decimal Receivable = 0);

public sealed record NetWorthHistory(NetWorthBreakdown Current, decimal? ChangeSinceStart,
    decimal? ChangeSinceStartPercent, DateOnly? StartDate, IReadOnlyList<NetWorthPoint> Series);

public sealed record NetWorthPoint(DateOnly Date, decimal Assets, decimal Liabilities, decimal NetWorth);

/// <summary>Assets − liabilities, across bank accounts, broker accounts and manually valued items.</summary>
public sealed class NetWorthService(IInvestmentsDb db, IFinanceDb finance, PortfolioQueries portfolio, FxRates fx,
    TimeProvider clock)
{
    private const string InvestmentsGroup = "investments";

    public async Task<NetWorthBreakdown> ComputeAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var accounts = await finance.Accounts.AsNoTracking()
            .Where(a => a.ArchivedAtUtc == null && a.Kind != AccountKind.Broker).ToListAsync(ct);
        var assets = await db.ManualAssets.AsNoTracking().Include(m => m.Valuations)
            .Where(m => m.ArchivedAtUtc == null).ToListAsync(ct);
        var factors = await fx.EurPerUnitAsync(accounts.Select(a => a.Currency).Concat(assets.Select(a => a.Currency)),
            today, ct);
        var lines = await LinesOnAsync(today, accounts, assets, factors, ct);
        var summary = await portfolio.SummaryAsync(new PortfolioScope(), ct);
        lines.AddRange(summary.Accounts.Select(a => new NetWorthLine(InvestmentsGroup, a.Name, a.MarketValue + a.Cash)));
        return Total(today, lines);
    }

    /// <summary>
    /// Everything but the broker accounts at the end of <paramref name="day"/>: bank, cash, card, loan and people
    /// accounts from their balances, and hand-entered assets at their value then.
    /// </summary>
    private async Task<List<NetWorthLine>> LinesOnAsync(DateOnly day, IReadOnlyCollection<Account> accounts,
        IEnumerable<ManualAsset> assets, IReadOnlyDictionary<string, decimal> factors, CancellationToken ct)
    {
        var lines = new List<NetWorthLine>();
        var balances = await AccountBalances.ComputeAsync(finance, accounts, day, ct);
        foreach (var a in accounts)
        {
            var eur = decimal.Round(balances[a.Id] * factors.GetValueOrDefault(a.Currency, 0), 2);
            // Restricted money (a meal card) is an asset, shown apart from money that can pay anything. People owe the
            // owner (receivable) or are owed by the owner (a liability) what their shared costs left open.
            if (a.IsPerson)
            {
                lines.Add(eur >= 0
                    ? new NetWorthLine("receivable", a.Name, eur)
                    : new NetWorthLine("liability", a.Name, -eur));
                continue;
            }

            lines.Add(a.IsLiability
                ? new NetWorthLine("liability", a.Name, Math.Max(0, -eur))
                : new NetWorthLine(a.RestrictedUse ? "restricted" : "cash", a.Name, eur));
        }

        foreach (var m in assets)
        {
            var value = decimal.Round((m.ValueOn(day) ?? 0) * factors.GetValueOrDefault(m.Currency, 0), 2);
            lines.Add(new NetWorthLine(m.IsLiability ? "liability" : "manual", m.Name, value));
        }

        return lines;
    }

    private static NetWorthBreakdown Total(DateOnly day, List<NetWorthLine> lines)
    {
        var cash = lines.Where(l => l.Group == "cash").Sum(l => l.Value);
        var restricted = lines.Where(l => l.Group == "restricted").Sum(l => l.Value);
        var investments = lines.Where(l => l.Group == InvestmentsGroup).Sum(l => l.Value);
        var manual = lines.Where(l => l.Group == "manual").Sum(l => l.Value);
        var receivable = lines.Where(l => l.Group == "receivable").Sum(l => l.Value);
        var liabilities = lines.Where(l => l.Group == "liability").Sum(l => l.Value);
        var totalAssets = cash + restricted + investments + manual + receivable;
        return new NetWorthBreakdown(day, totalAssets, liabilities, totalAssets - liabilities, cash, investments,
            manual, lines, restricted, receivable);
    }

    public async Task<NetWorthHistory> HistoryAsync(CancellationToken ct)
    {
        var current = await ComputeAsync(ct);
        var snapshots = await db.NetWorthSnapshots.AsNoTracking().OrderBy(s => s.Date).ToListAsync(ct);
        var recorded = snapshots.Where(s => s.Date != current.Date)
            .Select(s => new NetWorthPoint(s.Date, s.AssetsBase, s.LiabilitiesBase, s.NetWorthBase))
            .ToList();
        var firstRecorded = recorded.Count > 0 ? recorded[0].Date : current.Date;
        var series = (await ReconstructedAsync(firstRecorded, ct)).Concat(recorded)
            .Append(new NetWorthPoint(current.Date, current.Assets, current.Liabilities, current.NetWorth))
            .ToList();
        var first = series[0];
        var change = series.Count > 1 ? current.NetWorth - first.NetWorth : (decimal?)null;
        // A percentage from an almost empty start (the first deposit) says nothing: only the amount is shown then.
        var meaningful = change is not null && first.NetWorth != 0 &&
                         Math.Abs(first.NetWorth) >= Math.Abs(current.NetWorth) * 0.1m;
        return new NetWorthHistory(current, change,
            meaningful ? decimal.Round(change!.Value / Math.Abs(first.NetWorth), 6) : null,
            series.Count > 1 ? first.Date : null, series);
    }

    /// <summary>At most this far back, one point per month end.</summary>
    private const int MaxReconstructedMonths = 120;

    /// <summary>
    /// Net worth before daily snapshots began (a new install, or after starting fresh), one point per month end: ledger
    /// balances on that day, each broker account at its last valuation on or before it (from its own history or the
    /// reconstructed one) and hand-entered assets at their value then. Computed on the fly, so later edits show.
    /// Foreign-currency balances use today's rate.
    /// </summary>
    private async Task<List<NetWorthPoint>> ReconstructedAsync(DateOnly before, CancellationToken ct)
    {
        var valuations = await db.PortfolioSnapshots.AsNoTracking()
            .Where(s => s.Date < before)
            .Select(s => new { s.AccountId, s.Date, Value = s.MarketValueBase + s.CashBase })
            .ToListAsync(ct);
        var accounts = await finance.Accounts.AsNoTracking()
            .Where(a => a.ArchivedAtUtc == null && a.Kind != AccountKind.Broker).ToListAsync(ct);
        var assets = await db.ManualAssets.AsNoTracking().Include(m => m.Valuations)
            .Where(m => m.ArchivedAtUtc == null).ToListAsync(ct);
        var starts = valuations.Select(v => v.Date)
            .Concat(accounts.Select(a => a.OpeningBalanceOn))
            .Where(d => d < before).ToList();
        if (starts.Count == 0)
        {
            return [];
        }

        var monthEnds = new List<DateOnly>();
        var first = starts.Min();
        var end = new DateOnly(first.Year, first.Month, 1).AddMonths(1).AddDays(-1);
        for (; end < before; end = end.AddDays(1).AddMonths(1).AddDays(-1))
        {
            monthEnds.Add(end);
        }

        monthEnds = monthEnds.TakeLast(MaxReconstructedMonths).ToList();
        if (monthEnds.Count == 0)
        {
            return [];
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var factors = await fx.EurPerUnitAsync(accounts.Select(a => a.Currency).Concat(assets.Select(a => a.Currency)),
            today, ct);
        var balances = await AccountBalances.ComputeOnAsync(finance, accounts, monthEnds, ct);
        var byAccount = valuations.GroupBy(v => v.AccountId)
            .Select(g => g.OrderBy(v => v.Date).Select(v => (v.Date, v.Value)).ToList()).ToList();
        var points = new List<NetWorthPoint>();
        foreach (var day in monthEnds)
        {
            decimal assetsTotal = 0, liabilities = 0;
            foreach (var a in accounts.Where(a => a.OpeningBalanceOn <= day))
            {
                var eur = balances[day][a.Id] * factors.GetValueOrDefault(a.Currency, 0);
                if (a.IsLiability || (a.IsPerson && eur < 0))
                {
                    liabilities += Math.Max(0, -eur);
                }
                else
                {
                    assetsTotal += eur;
                }
            }

            assetsTotal += byAccount.Sum(list => list.LastOrDefault(v => v.Date <= day).Value);
            foreach (var m in assets)
            {
                var value = (m.ValueOn(day) ?? 0) * factors.GetValueOrDefault(m.Currency, 0);
                if (m.IsLiability)
                {
                    liabilities += value;
                }
                else
                {
                    assetsTotal += value;
                }
            }

            assetsTotal = decimal.Round(assetsTotal, 2);
            liabilities = decimal.Round(liabilities, 2);
            if (assetsTotal != 0 || liabilities != 0)
            {
                points.Add(new NetWorthPoint(day, assetsTotal, liabilities, assetsTotal - liabilities));
            }
        }

        return points;
    }

    /// <summary>Daily snapshot so net worth can be charted over time. Idempotent per day.</summary>
    public async Task SnapshotAsync(CancellationToken ct)
    {
        var current = await ComputeAsync(ct);
        var breakdown = Serialise(current);
        var existing = await db.NetWorthSnapshots.FirstOrDefaultAsync(s => s.Date == current.Date, ct);
        if (existing is null)
        {
            db.NetWorthSnapshots.Add(NetWorthSnapshot.Create(current.Date, current.Assets, current.Liabilities, breakdown));
        }
        else
        {
            existing.Update(current.Assets, current.Liabilities, breakdown);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Recomputes the days already recorded that the bank balances read since <paramref name="readSince"/> cover: a
    /// bank often reports a balance dated before the day it is read. Investments keep the value recorded that day. A
    /// day whose recorded investments or exchange rates are missing is left as it is.
    /// </summary>
    public async Task RefreshAfterReadingsAsync(DateTimeOffset readSince, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var from = await finance.BankBalanceReadings.Where(r => r.ReadAtUtc >= readSince)
            .MinAsync(r => (DateOnly?)r.On, ct);
        var recorded = await db.NetWorthSnapshots.Where(s => s.Date >= from && s.Date < today).ToListAsync(ct);
        if (recorded.Count == 0)
        {
            return;
        }

        var accounts = await finance.Accounts.AsNoTracking().Where(a => a.Kind != AccountKind.Broker).ToListAsync(ct);
        var assets = await db.ManualAssets.AsNoTracking().Include(m => m.Valuations).ToListAsync(ct);
        foreach (var snapshot in recorded)
        {
            if (RecordedInvestments(snapshot) is not { } investments)
            {
                continue;
            }

            var day = snapshot.Date;
            var held = accounts.Where(a => a.OpeningBalanceOn <= day && WasOpen(a.ArchivedAtUtc, day)).ToList();
            var owned = assets.Where(m => WasOpen(m.ArchivedAtUtc, day)).ToList();
            var currencies = held.Select(a => a.Currency).Concat(owned.Select(m => m.Currency)).Distinct().ToList();
            var factors = await fx.EurPerUnitAsync(currencies, day, ct);
            if (currencies.Exists(c => !factors.ContainsKey(c)))
            {
                continue;
            }

            var lines = await LinesOnAsync(day, held, owned, factors, ct);
            lines.Add(new NetWorthLine(InvestmentsGroup, InvestmentsGroup, investments));
            var total = Total(day, lines);
            snapshot.Update(total.Assets, total.Liabilities, Serialise(total));
        }

        await db.SaveChangesAsync(ct);
    }

    private static bool WasOpen(DateTimeOffset? archivedAtUtc, DateOnly day) =>
        archivedAtUtc is not { } archived || DateOnly.FromDateTime(archived.UtcDateTime) > day;

    private static decimal? RecordedInvestments(NetWorthSnapshot snapshot)
    {
        using var parts = JsonDocument.Parse(snapshot.Breakdown);
        return parts.RootElement.TryGetProperty(nameof(NetWorthBreakdown.Investments), out var value) &&
               value.TryGetDecimal(out var investments)
            ? investments
            : null;
    }

    private static string Serialise(NetWorthBreakdown breakdown) => JsonSerializer.Serialize(new
    {
        breakdown.Cash,
        breakdown.Investments,
        breakdown.ManualAssets,
        breakdown.Liabilities,
    });
}
