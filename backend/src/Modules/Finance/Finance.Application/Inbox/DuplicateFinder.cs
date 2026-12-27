using Finance.Application.Accounts;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;

namespace Finance.Application.Inbox;

/// <summary>
/// A transaction on the movement's app account that is not linked to a bank movement yet, seen from that account:
/// the amount in the account's currency and whether money came in or left.
/// </summary>
public sealed record LedgerCandidate(Guid TransactionId, DateOnly OccurredOn, decimal Amount, MovementDirection Direction);

/// <summary>
/// Finds the hand-typed transactions a bank movement may already be: same account, amount and direction, dated
/// within <see cref="WindowDays"/> days. One match links the movement automatically; two or more flag it.
/// </summary>
public static class DuplicateFinder
{
    public const int WindowDays = 3;

    /// <summary>Matching transactions, closest date first and the older first on a tie.</summary>
    public static IReadOnlyList<Guid> Find(BankMovement movement, IEnumerable<LedgerCandidate> pool) =>
        pool.Where(c => c.Amount == movement.Amount && c.Direction == movement.Direction &&
                        Math.Abs(c.OccurredOn.DayNumber - movement.BookedOn.DayNumber) <= WindowDays)
            .OrderBy(c => Math.Abs(c.OccurredOn.DayNumber - movement.BookedOn.DayNumber))
            .ThenBy(c => c.OccurredOn)
            .Select(c => c.TransactionId)
            .ToList();

    /// <summary>
    /// Links each movement with exactly one match to it and flags those with more; a transaction linked here is not
    /// offered to the movements after it. Returns how many were linked.
    /// </summary>
    public static int Resolve(IEnumerable<BankMovement> movements, IEnumerable<LedgerCandidate> pool,
        DateTimeOffset now)
    {
        var free = pool.ToList();
        var linked = 0;
        foreach (var movement in movements)
        {
            var matches = Find(movement, free);
            if (matches.Count == 1)
            {
                movement.Link(matches[0], automatically: true, now);
                free.RemoveAll(c => c.TransactionId == matches[0]);
                linked++;
            }
            else if (matches.Count > 1)
            {
                movement.FlagDuplicates(matches);
            }
        }

        return linked;
    }

    /// <summary>
    /// The movements no transaction in <paramref name="pool"/> already accounts for, oldest first; each transaction
    /// accounts for one movement at most.
    /// </summary>
    public static IReadOnlyList<BankMovement> Unmatched(IEnumerable<BankMovement> movements,
        IEnumerable<LedgerCandidate> pool)
    {
        var free = pool.ToList();
        var unmatched = new List<BankMovement>();
        foreach (var movement in movements.OrderBy(m => m.BookedOn))
        {
            var matches = Find(movement, free);
            if (matches.Count == 0)
            {
                unmatched.Add(movement);
            }
            else
            {
                free.RemoveAll(c => c.TransactionId == matches[0]);
            }
        }

        return unmatched;
    }

    /// <summary>Whether a transaction put money into <paramref name="accountId"/> or took it out, as balances count it.</summary>
    public static MovementDirection? DirectionOn(Guid accountId, Guid transactionAccountId, Guid? counterAccountId,
        TransactionType type, bool isRefund, bool fromOutside)
    {
        if (type == TransactionType.BalanceAdjustment || AccountBalances.IsEarmark(type, counterAccountId))
        {
            return null;
        }

        if (transactionAccountId == accountId)
        {
            return AccountBalances.IsInflow(type, isRefund, fromOutside) ? MovementDirection.In : MovementDirection.Out;
        }

        if (counterAccountId == accountId)
        {
            return type == TransactionType.InvestmentSale ? MovementDirection.Out : MovementDirection.In;
        }

        return null;
    }
}
