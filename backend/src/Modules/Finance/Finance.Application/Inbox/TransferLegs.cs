using Finance.Application.Abstractions;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Finance.Application.Inbox;

/// <summary>
/// A transfer between two of the owner's linked accounts reaches the inbox twice, once from each bank account. These
/// are the two legs of one ledger transaction: the opposite direction, the same amount and currency, booked within
/// <see cref="DuplicateFinder.WindowDays"/> days.
/// </summary>
public static class TransferLegs
{
    /// <summary>
    /// The waiting movement on <paramref name="otherAccountId"/> that is the other side of <paramref name="leg"/>: the
    /// closest one already suggested as a transfer with the leg's account, else the only plain one that fits.
    /// </summary>
    public static BankMovement? Find(BankMovement leg, Guid otherAccountId, IEnumerable<BankMovement> waiting)
    {
        int DaysApart(BankMovement m) => Math.Abs(m.BookedOn.DayNumber - leg.BookedOn.DayNumber);

        var matches = waiting
            .Where(m => m.State == BankMovementState.New && m.AccountId == otherAccountId && m.Amount == leg.Amount &&
                        m.Currency == leg.Currency && m.Direction != leg.Direction &&
                        DaysApart(m) <= DuplicateFinder.WindowDays)
            .OrderBy(DaysApart)
            .ThenBy(m => m.BookedOn)
            .ToList();
        var named = matches.FirstOrDefault(m =>
            m.SuggestedType == TransactionType.Transfer && m.SuggestedCounterAccountId == leg.AccountId);
        if (named is not null)
        {
            return named;
        }

        var plain = matches.Where(m => m.SuggestedType != TransactionType.Transfer && !m.IsFlagged).ToList();
        return plain.Count == 1 ? plain[0] : null;
    }

    /// <summary>
    /// Suggests a transfer on the waiting other side of each added transfer: a leg that was synced before the other
    /// account was linked arrived as a plain expense or income.
    /// </summary>
    public static void SuggestOtherSide(IEnumerable<BankMovement> added, IEnumerable<BankMovement> waiting)
    {
        var free = waiting.ToList();
        foreach (var movement in added.Where(IsWaitingTransfer))
        {
            if (Find(movement, movement.SuggestedCounterAccountId!.Value, free) is not { } other)
            {
                continue;
            }

            free.Remove(other);
            if (other.SuggestedType != TransactionType.Transfer)
            {
                other.Suggest(new InboxSuggestion(TransactionType.Transfer, null, movement.AccountId,
                    SuggestionSource.None));
            }
        }
    }

    public static bool IsWaitingTransfer(BankMovement movement) =>
        movement.State == BankMovementState.New && movement.SuggestedType == TransactionType.Transfer &&
        movement.SuggestedCounterAccountId is not null;

    /// <summary>Inbox items on <paramref name="accountIds"/> that could be a leg of a movement booked in the period.</summary>
    public static Task<List<BankMovement>> WaitingAsync(IFinanceDb db, IReadOnlyCollection<Guid> accountIds,
        DateOnly from, DateOnly to, CancellationToken ct)
    {
        var earliest = from.AddDays(-DuplicateFinder.WindowDays);
        var latest = to.AddDays(DuplicateFinder.WindowDays);
        return db.BankMovements
            .Where(m => m.State == BankMovementState.New && accountIds.Contains(m.AccountId) &&
                        m.BookedOn >= earliest && m.BookedOn <= latest)
            .ToListAsync(ct);
    }
}
