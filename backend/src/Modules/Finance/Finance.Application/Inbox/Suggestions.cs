using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;

namespace Finance.Application.Inbox;

/// <summary>
/// Proposes how to file a new inbox item, without the AI: a transfer when the counterparty is another of the owner's
/// own accounts, else the learned rule for the merchant when its category is active and fits the direction, else the
/// plain type from the direction with no category.
/// </summary>
public static class Suggestions
{
    public static InboxSuggestion For(BankMovement movement, string? counterpartyAccountSuffix,
        IReadOnlyDictionary<string, CategoryRule> rulesByMerchant,
        IReadOnlyDictionary<Guid, CategoryType> activeCategories,
        IReadOnlyDictionary<string, Guid> ownAccountsBySuffix)
    {
        if (counterpartyAccountSuffix is not null &&
            ownAccountsBySuffix.TryGetValue(counterpartyAccountSuffix, out var own) && own != movement.AccountId)
        {
            return new InboxSuggestion(TransactionType.Transfer, null, own, SuggestionSource.None);
        }

        var plain = movement.Direction == MovementDirection.In ? TransactionType.Income : TransactionType.Expense;
        if (movement.MerchantKey is { } key && rulesByMerchant.TryGetValue(key, out var rule) &&
            FromRule(rule, plain, activeCategories) is { } learned)
        {
            return learned;
        }

        return new InboxSuggestion(plain, null, null, SuggestionSource.None);
    }

    private static InboxSuggestion? FromRule(CategoryRule rule, TransactionType plain,
        IReadOnlyDictionary<Guid, CategoryType> activeCategories)
    {
        if (rule.Type == TransactionType.Transfer)
        {
            return rule.CounterAccountId is { } target
                ? new InboxSuggestion(TransactionType.Transfer, null, target, SuggestionSource.Rule)
                : null;
        }

        var expected = plain == TransactionType.Income ? CategoryType.Income : CategoryType.Expense;
        return rule.Type == plain && rule.CategoryId is { } category &&
               activeCategories.TryGetValue(category, out var kind) && kind == expected
            ? new InboxSuggestion(plain, category, null, SuggestionSource.Rule)
            : null;
    }
}
