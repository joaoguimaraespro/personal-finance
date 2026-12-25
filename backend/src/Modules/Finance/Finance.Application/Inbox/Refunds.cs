using Finance.Application.Abstractions;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Finance.Application.Inbox;

/// <summary>Money paid to a merchant that is in the ledger, with the category it was filed under.</summary>
public sealed record EarlierExpense(string MerchantKey, decimal Amount, string Currency, DateOnly BookedOn,
    Guid? CategoryId);

/// <summary>
/// Money coming back from a merchant that was paid the same amount up to <see cref="WindowDays"/> days before is
/// suggested as a refund: an expense in the category of the latest match, which confirming books as money returned.
/// A learned income or an own-account transfer is kept.
/// </summary>
public static class Refunds
{
    public const int WindowDays = 90;

    public static void Suggest(IEnumerable<BankMovement> added, IReadOnlyCollection<EarlierExpense> expenses,
        IReadOnlyDictionary<Guid, CategoryType> activeCategories)
    {
        foreach (var movement in added.Where(CouldBeRefund))
        {
            var refunded = expenses
                .Where(e => e.MerchantKey == movement.MerchantKey && e.Amount == movement.Amount &&
                            e.Currency == movement.Currency && e.BookedOn <= movement.BookedOn &&
                            e.BookedOn >= movement.BookedOn.AddDays(-WindowDays))
                .MaxBy(e => e.BookedOn);
            if (refunded is null)
            {
                continue;
            }

            var isActive = refunded.CategoryId is { } id && activeCategories.TryGetValue(id, out var kind) &&
                           kind == CategoryType.Expense;
            movement.Suggest(new InboxSuggestion(TransactionType.Expense, isActive ? refunded.CategoryId : null, null,
                SuggestionSource.None));
        }
    }

    /// <summary>The movement is suggested as a refund, whether or not a category could be proposed.</summary>
    public static bool IsSuggested(BankMovement movement) =>
        movement.Direction == MovementDirection.In && movement.SuggestedType == TransactionType.Expense;

    /// <summary>
    /// The account's outgoing movements that <paramref name="added"/> could refund and that are in the ledger as an
    /// expense.
    /// </summary>
    public static async Task<IReadOnlyCollection<EarlierExpense>> ExpensesAsync(IFinanceDb db, Guid accountId,
        IReadOnlyList<BankMovement> added, CancellationToken ct)
    {
        var refunds = added.Where(CouldBeRefund).ToList();
        if (refunds.Count == 0)
        {
            return [];
        }

        var merchants = refunds.Select(m => m.MerchantKey).Distinct().ToList();
        var from = refunds.Min(m => m.BookedOn).AddDays(-WindowDays);
        var to = refunds.Max(m => m.BookedOn);
        return await db.BankMovements.AsNoTracking()
            .Where(m => m.AccountId == accountId && m.Direction == MovementDirection.Out && m.BookedOn >= from &&
                        m.BookedOn <= to && merchants.Contains(m.MerchantKey))
            .Join(db.Transactions.AsNoTracking().Where(t => t.Type == TransactionType.Expense),
                m => m.TransactionId, t => (Guid?)t.Id,
                (m, t) => new EarlierExpense(m.MerchantKey!, m.Amount, m.Currency, m.BookedOn, t.CategoryId))
            .ToListAsync(ct);
    }

    private static bool CouldBeRefund(BankMovement movement) =>
        movement.State == BankMovementState.New && movement.Direction == MovementDirection.In &&
        movement.MerchantKey is not null && movement.SuggestedType == TransactionType.Income &&
        movement.SuggestionSource == SuggestionSource.None;
}
