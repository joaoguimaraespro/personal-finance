using Finance.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Inbox;

/// <summary>The transactions a bank movement on an account may already be.</summary>
public static class LedgerCandidates
{
    /// <summary>
    /// Transactions on <paramref name="accountId"/> dated from <paramref name="from"/> to <paramref name="to"/> that no
    /// bank movement of that account is linked to, seen from that account.
    /// </summary>
    public static async Task<List<LedgerCandidate>> ForAsync(IFinanceDb db, Guid accountId, string accountCurrency,
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => (t.AccountId == accountId || t.CounterAccountId == accountId) &&
                        t.OccurredOn >= from && t.OccurredOn <= to &&
                        !db.BankMovements.Any(b => b.TransactionId == t.Id &&
                            b.AccountId != (t.AccountId == accountId ? t.CounterAccountId : t.AccountId)))
            .Select(t => new
            {
                t.Id,
                t.OccurredOn,
                t.AccountId,
                t.CounterAccountId,
                t.Type,
                t.IsRefund,
                t.FromOutside,
                t.BaseAmount,
                t.OriginalAmount,
            })
            .ToListAsync(ct);

        return rows
            .Select(t => DuplicateFinder.DirectionOn(accountId, t.AccountId, t.CounterAccountId, t.Type, t.IsRefund,
                    t.FromOutside) is { } direction
                ? new LedgerCandidate(t.Id, t.OccurredOn,
                    accountCurrency == Currency.Base ? t.BaseAmount : t.OriginalAmount, direction)
                : null)
            .OfType<LedgerCandidate>()
            .ToList();
    }
}
