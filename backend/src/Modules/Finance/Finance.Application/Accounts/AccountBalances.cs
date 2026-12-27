using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Loans;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Accounts;

/// <summary>One day's movements of one kind between the same accounts, in EUR and in their own currency.</summary>
public sealed record LedgerSum(Guid AccountId, Guid? CounterAccountId, TransactionType Type, bool IsRefund,
    bool FromOutside, DateOnly OccurredOn, decimal Base, decimal Original, bool RaisesBalance = false);

public static class AccountBalances
{
    /// <summary>
    /// The balance each account shows: the bank's latest reading plus the movements dated after it, or the ledger sum
    /// for an account without a reading. A loan with terms owes what its amortisation plan says on that day.
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> ComputeAsync(IFinanceDb db, IReadOnlyCollection<Account> accounts,
        DateOnly? asOf, CancellationToken ct)
    {
        var day = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var sums = await SumsAsync(db, asOf, ct);
        var readings = await ReadingsAsync(db, accounts, day, ct);
        var loans = await LoansAsync(db, accounts, ct);
        return accounts.ToDictionary(a => a.Id,
            a => Shown(a, day, sums, Latest(a, day, readings), loans.GetValueOrDefault(a.Id)));
    }

    /// <summary>
    /// What the owner's records add up to at the end of each account's day in <paramref name="until"/>, whatever the
    /// bank says: opening balance + inflows − outflows, in the account's currency. Estimated interest is not a record.
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> LedgerAsync(IFinanceDb db, IReadOnlyCollection<Account> accounts,
        IReadOnlyDictionary<Guid, DateOnly> until, CancellationToken ct)
    {
        var last = until.Values.Max();
        var sums = await SumsAsync(db.Transactions.AsNoTracking()
            .Where(t => t.OccurredOn <= last && t.Source != DataSource.InterestEstimate), ct);
        return accounts.ToDictionary(a => a.Id,
            a => a.OpeningBalance + Net(a, sums.Where(s => s.OccurredOn <= until[a.Id])));
    }

    /// <summary>Balances at the end of each of <paramref name="days"/>, with one read of the ledger for all of them.</summary>
    public static async Task<Dictionary<DateOnly, Dictionary<Guid, decimal>>> ComputeOnAsync(IFinanceDb db,
        IReadOnlyCollection<Account> accounts, IReadOnlyList<DateOnly> days, CancellationToken ct)
    {
        var last = days.Max();
        var sums = await SumsAsync(db, last, ct);
        var readings = await ReadingsAsync(db, accounts, last, ct);
        var loans = await LoansAsync(db, accounts, ct);
        return days.Distinct().ToDictionary(day => day, day => accounts.ToDictionary(a => a.Id,
            a => On(a, day, sums, readings, loans.GetValueOrDefault(a.Id))));
    }

    /// <summary>The balance <paramref name="account"/> showed at the end of <paramref name="day"/>.</summary>
    public static decimal On(Account account, DateOnly day, IReadOnlyCollection<LedgerSum> sums,
        IReadOnlyCollection<BankBalanceReading> readings, Loan? loan) =>
        Shown(account, day, sums.Where(s => s.OccurredOn <= day), Latest(account, day, readings), loan);

    public static bool IsInflow(TransactionType type, bool isRefund, bool fromOutside = false,
        bool raisesBalance = false) =>
        type is TransactionType.Income or TransactionType.InvestmentSale || type == TransactionType.Expense && isRefund ||
        type == TransactionType.Transfer && fromOutside || type == TransactionType.BalanceAdjustment && raisesBalance;

    /// <summary>
    /// Savings without a destination account set money aside in a bucket while it stays in the source account: it
    /// counts as saved that month, but no money moved, so no balance changes (it would vanish from net worth).
    /// </summary>
    public static bool IsEarmark(TransactionType type, Guid? counterAccountId) =>
        type == TransactionType.Savings && counterAccountId is null;

    private static decimal Shown(Account account, DateOnly day, IEnumerable<LedgerSum> sums, BankBalanceReading? reading,
        Loan? loan)
    {
        if (loan is { Rates.Count: > 0 })
        {
            return -LoanSchedule.StatusOn(loan.Plan(), loan.Principal, day).Outstanding;
        }

        return reading is null
            ? account.OpeningBalance + Net(account, sums)
            : reading.Amount + Net(account, sums.Where(s => s.OccurredOn > reading.On));
    }

    private static BankBalanceReading? Latest(Account account, DateOnly day, IEnumerable<BankBalanceReading> readings) =>
        readings.Where(r => r.AccountId == account.Id && r.On <= day).MaxBy(r => r.On);

    /// <summary>EUR accounts use the EUR base amount; foreign-currency accounts only accept same-currency entries.</summary>
    private static decimal Net(Account account, IEnumerable<LedgerSum> sums)
    {
        var net = 0m;
        foreach (var s in sums.Where(s => !IsEarmark(s.Type, s.CounterAccountId)))
        {
            var amount = account.Currency == Currency.Base ? s.Base : s.Original;
            if (s.AccountId == account.Id)
            {
                net += IsInflow(s.Type, s.IsRefund, s.FromOutside, s.RaisesBalance) ? amount : -amount;
            }
            else if (s.CounterAccountId == account.Id)
            {
                net += s.Type == TransactionType.InvestmentSale ? -amount : amount;
            }
        }

        return net;
    }

    private static Task<List<LedgerSum>> SumsAsync(IFinanceDb db, DateOnly? until, CancellationToken ct)
    {
        var query = db.Transactions.AsNoTracking();
        if (until is { } last)
        {
            query = query.Where(t => t.OccurredOn <= last);
        }

        return SumsAsync(query, ct);
    }

    private static Task<List<LedgerSum>> SumsAsync(IQueryable<Transaction> query, CancellationToken ct) =>
        query
            .GroupBy(t => new
            {
                t.AccountId,
                t.CounterAccountId,
                t.Type,
                t.OccurredOn,
                t.IsRefund,
                t.FromOutside,
                t.RaisesBalance,
            })
            .Select(g => new LedgerSum(g.Key.AccountId, g.Key.CounterAccountId, g.Key.Type, g.Key.IsRefund,
                g.Key.FromOutside, g.Key.OccurredOn, g.Sum(t => t.BaseAmount), g.Sum(t => t.OriginalAmount),
                g.Key.RaisesBalance))
            .ToListAsync(ct);

    private static Task<List<BankBalanceReading>> ReadingsAsync(IFinanceDb db, IReadOnlyCollection<Account> accounts,
        DateOnly until, CancellationToken ct)
    {
        var ids = accounts.Select(a => a.Id).ToList();
        return db.BankBalanceReadings.AsNoTracking().Where(r => ids.Contains(r.AccountId) && r.On <= until)
            .ToListAsync(ct);
    }

    private static async Task<Dictionary<Guid, Loan>> LoansAsync(IFinanceDb db, IReadOnlyCollection<Account> accounts,
        CancellationToken ct)
    {
        var ids = accounts.Where(a => a.Kind == AccountKind.Loan).Select(a => a.Id).ToList();
        return ids.Count == 0
            ? []
            : await db.Loans.AsNoTracking().Include(l => l.Rates).Include(l => l.Prepayments)
                .Where(l => ids.Contains(l.AccountId)).ToDictionaryAsync(l => l.AccountId, ct);
    }
}
