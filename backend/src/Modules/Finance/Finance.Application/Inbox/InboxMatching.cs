using Finance.Application.Abstractions;
using Finance.Application.Sharing;
using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
using Finance.Domain.Recurring;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Inbox;

/// <summary>What the owner can file a waiting movement as, besides a category or an own account.</summary>
public sealed record InboxOptionsDto(IReadOnlyList<InboxMatch> Entries, IReadOnlyList<InboxMatch> People);

/// <summary>
/// Reads what <see cref="InboxMatcher"/> needs. Matches are worked out on every read and never stored, so they always
/// follow the current entries, balances and rules.
/// </summary>
public static class InboxMatching
{
    /// <summary>The matches of every movement that waits in the inbox, by movement.</summary>
    /// <param name="arriving">Movements of the batch being added, not stored yet.</param>
    public static async Task<IReadOnlyDictionary<Guid, InboxMatches>> ForWaitingAsync(IFinanceDb db,
        CancellationToken ct, IReadOnlyList<BankMovement>? arriving = null)
    {
        var waiting = await db.BankMovements.AsNoTracking().Where(m => m.State == BankMovementState.New)
            .ToListAsync(ct);
        waiting.AddRange((arriving ?? []).Where(m => m.State == BankMovementState.New));
        if (waiting.Count == 0)
        {
            return new Dictionary<Guid, InboxMatches>();
        }

        var settings = await InboxEndpoints.SettingsAsync(db, ct);
        var rules = new MatchRules(settings.AmountTolerancePercent, settings.MatchWindowDays);
        var from = waiting.Min(m => m.BookedOn).AddDays(-rules.WindowDays);
        var to = waiting.Max(m => m.BookedOn).AddDays(rules.WindowDays);
        var merchants = waiting.Select(m => m.MerchantKey).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var taken = (arriving ?? []).Select(m => m.TransactionId).OfType<Guid>().ToHashSet();
        var recorded = await RecordedAsync(db, from, to, ct);
        var pool = new MatchPool(
            await PendingAsync(db, db.ExpectedTransactions.Where(e => e.DueOn >= from && e.DueOn <= to), ct),
            recorded.Where(r => !taken.Contains(r.TransactionId)).ToList(),
            await PeopleAsync(db, ct),
            await db.CategoryRules.AsNoTracking().Where(r => merchants.Contains(r.MerchantKey)).ToListAsync(ct));
        return InboxMatcher.Match(waiting, pool, rules);
    }

    /// <summary>Every pending entry on the movement's account and direction, closest day first, and every person.</summary>
    public static async Task<Result<InboxOptionsDto>> OptionsAsync(IFinanceDb db, Guid movementId, CancellationToken ct)
    {
        var movement = await db.BankMovements.AsNoTracking().FirstOrDefaultAsync(m => m.Id == movementId, ct);
        if (movement is null)
        {
            return BankMovementErrors.NotFound;
        }

        if (movement.State != BankMovementState.New)
        {
            return BankMovementErrors.NotNew;
        }

        var entries = await PendingAsync(db, db.ExpectedTransactions, ct);
        var people = await PeopleAsync(db, ct);
        return new InboxOptionsDto(
            entries.Where(e => InboxMatcher.IsSameFlow(movement, e.Template))
                .OrderBy(e => Math.Abs(e.DueOn.DayNumber - movement.BookedOn.DayNumber))
                .Select(e => InboxMatcher.Describe(movement, e)).ToList(),
            people.Where(p => p.Currency == movement.Currency)
                .Select(p => InboxMatcher.Describe(movement, p)).ToList());
    }

    private static async Task<List<ExpectedEntry>> PendingAsync(IFinanceDb db, IQueryable<ExpectedTransaction> among,
        CancellationToken ct)
    {
        var rows = await (
            from e in among.AsNoTracking()
            join r in db.RecurringTransactions on e.RecurringTransactionId equals r.Id
            where e.Status == ExpectedStatus.Pending
            orderby e.DueOn
            select new { Entry = e, Template = r }).ToListAsync(ct);
        return rows.Select(x => new ExpectedEntry(x.Entry.Id, x.Template, x.Entry.DueOn, x.Entry.Amount,
            x.Entry.Currency)).ToList();
    }

    private static async Task<List<RecordedEntry>> RecordedAsync(IFinanceDb db, DateOnly first, DateOnly last,
        CancellationToken ct)
    {
        var rows = await (
            from t in db.Transactions.AsNoTracking()
            join e in db.ExpectedTransactions on t.ExpectedTransactionId equals e.Id
            join r in db.RecurringTransactions on e.RecurringTransactionId equals r.Id
            where t.Source == DataSource.Recurring && t.OccurredOn >= first && t.OccurredOn <= last &&
                  !db.BankMovements.Any(m => m.TransactionId == t.Id)
            select new { Transaction = t, e.DueOn, Template = r }).ToListAsync(ct);
        return rows
            .Where(x => x.Transaction.AccountId == x.Template.AccountId)
            .Select(x => new RecordedEntry(x.Transaction.Id, x.Template, x.DueOn, x.Transaction.OccurredOn,
                x.Transaction.OriginalAmount, x.Transaction.OriginalCurrency)).ToList();
    }

    private static async Task<List<OpenPerson>> PeopleAsync(IFinanceDb db, CancellationToken ct)
    {
        var currencies = await db.Accounts.AsNoTracking()
            .Where(a => a.Kind == AccountKind.Person && a.ArchivedAtUtc == null)
            .ToDictionaryAsync(a => a.Id, a => a.Currency, ct);
        if (currencies.Count == 0)
        {
            return [];
        }

        return (await SharingEndpoints.OverviewAsync(db, ct)).People
            .Select(p => new OpenPerson(p.Id, p.Name, currencies[p.Id], p.Balance,
                p.Open.Select(o => o.Outstanding).ToList()))
            .ToList();
    }
}
