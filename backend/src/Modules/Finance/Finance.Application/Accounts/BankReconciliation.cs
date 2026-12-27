using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Application.Interest;
using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Accounts;

/// <summary>
/// The day of an account's latest bank reading, and how much more the bank had that day than the owner's records
/// (negative when it had less).
/// </summary>
public sealed record BankDifference(DateOnly On, decimal Amount);

/// <summary>Compares what the bank reports with the owner's records, and books the difference when asked.</summary>
public static class BankReconciliation
{
    public static readonly Error NoReading =
        Error.Conflict("Account.NoBankBalance", "The bank has not reported a balance for this account yet.");

    public static readonly Error NoDifference =
        Error.Conflict("Account.NoBankDifference", "The records already add up to the bank's balance.");

    /// <summary>
    /// Difference = reading − (records on the reading's day + inbox items still waiting, booked on or before it, that
    /// no unlinked record already accounts for).
    /// Accounts whose shown balance is not the bank's (no reading, or a loan with terms) are left out.
    /// </summary>
    public static async Task<Dictionary<Guid, BankDifference>> ComputeAsync(IFinanceDb db,
        IReadOnlyCollection<Account> accounts, DateOnly today, CancellationToken ct)
    {
        var ids = accounts.Select(a => a.Id).ToList();
        var latest = (await db.BankBalanceReadings.AsNoTracking()
                .Where(r => ids.Contains(r.AccountId) && r.On <= today &&
                            !db.BankBalanceReadings.Any(o => o.AccountId == r.AccountId && o.On > r.On && o.On <= today) &&
                            !db.Loans.Any(l => l.AccountId == r.AccountId && l.Rates.Any()))
                .ToListAsync(ct))
            .ToDictionary(r => r.AccountId);
        if (latest.Count == 0)
        {
            return [];
        }

        var read = accounts.Where(a => latest.ContainsKey(a.Id)).ToList();
        var records = await AccountBalances.LedgerAsync(db, read, latest.ToDictionary(r => r.Key, r => r.Value.On), ct);
        var readIds = latest.Keys.ToList();
        var waiting = (await db.BankMovements.AsNoTracking()
                .Where(m => m.State == BankMovementState.New && readIds.Contains(m.AccountId))
                .ToListAsync(ct))
            .Where(m => m.BookedOn <= latest[m.AccountId].On)
            .ToLookup(m => m.AccountId);
        var differences = new Dictionary<Guid, BankDifference>();
        foreach (var account in read)
        {
            var reading = latest[account.Id];
            var inInbox = (await NotInRecordsAsync(db, account, reading.On,
                    waiting[account.Id].Where(m => m.Currency == account.Currency).ToList(), ct))
                .Sum(m => m.Direction == MovementDirection.In ? m.Amount : -m.Amount);
            differences[account.Id] = new BankDifference(reading.On, reading.Amount - records[account.Id] - inInbox);
        }

        return differences;
    }

    /// <summary>
    /// The waiting movements the records on <paramref name="day"/> do not hold yet: a hand-typed transaction the inbox
    /// could still link (flagged as likely registered, or typed after the sync) already counts in the records.
    /// </summary>
    private static async Task<IReadOnlyList<BankMovement>> NotInRecordsAsync(IFinanceDb db, Account account,
        DateOnly day, List<BankMovement> waiting, CancellationToken ct)
    {
        if (waiting.Count == 0)
        {
            return waiting;
        }

        var pool = await LedgerCandidates.ForAsync(db, account.Id, account.Currency,
            waiting.Min(m => m.BookedOn).AddDays(-DuplicateFinder.WindowDays), day, ct);
        return DuplicateFinder.Unmatched(waiting, pool);
    }

    public static async Task<Result<Transaction>> AdjustAsync(IFinanceDb db, InterestAccrualService interest,
        Guid accountId, DateOnly today, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.ArchivedAtUtc == null, ct);
        if (account is null)
        {
            return AccountEndpoints.NotFound;
        }

        var bank = (await ComputeAsync(db, [account], today, ct)).GetValueOrDefault(accountId);
        if (bank is null)
        {
            return NoReading;
        }

        if (bank.Amount == 0)
        {
            return NoDifference;
        }

        var fxRate = account.Currency == Currency.Base ? null : await interest.LatestFxRateAsync(account.Currency, ct);
        var adjustment = Transaction.CreateBalanceAdjustment(
            new BalanceAdjustmentDraft(accountId, bank.On, bank.Amount, account.Currency, fxRate), DataSource.Manual);
        if (adjustment.IsFailure)
        {
            return adjustment;
        }

        db.Transactions.Add(adjustment.Value);
        await db.SaveChangesAsync(ct);
        await interest.TryRecalculateAsync([accountId], ct);
        return adjustment;
    }
}
