using System.Globalization;
using Finance.Application.Abstractions;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;

namespace Finance.Application.Inbox;

/// <summary>An active category the AI may choose from.</summary>
public sealed record ActiveCategory(Guid Id, string Key, string Name, CategoryType Type);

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

    /// <summary>
    /// When the owner turned AI suggestions on, asks <paramref name="suggester"/> once for every new item that still has
    /// no category or transfer target, refunds aside, and keeps only answers naming an active category of the item's
    /// kind. Returns how many items got an AI suggestion.
    /// </summary>
    public static async Task<int> AddAiSuggestionsAsync(IReadOnlyList<BankMovement> movements, bool enabled,
        ICategorySuggester suggester, IReadOnlyList<ActiveCategory> activeCategories, CancellationToken ct)
    {
        if (!enabled)
        {
            return 0;
        }

        var open = movements
            .Where(m => m.State == BankMovementState.New && !m.HasSuggestion && !Refunds.IsSuggested(m) &&
                        m.SuggestedType != TransactionType.Transfer && !string.IsNullOrWhiteSpace(m.Description))
            .ToList();
        if (open.Count == 0 || activeCategories.Count == 0)
        {
            return 0;
        }

        var items = open
            .Select((m, i) => new CategorySuggestionItem(i.ToString(CultureInfo.InvariantCulture), m.Description!, m.Direction))
            .ToList();
        var answers = await suggester.SuggestAsync(items,
            activeCategories.Select(c => new CategoryChoice(c.Key, c.Name, DirectionOf(c.Type))).ToList(), ct);

        var suggested = 0;
        for (var i = 0; i < open.Count; i++)
        {
            var movement = open[i];
            if (answers.TryGetValue(items[i].Key, out var key) &&
                activeCategories.FirstOrDefault(c => c.Key == key && DirectionOf(c.Type) == movement.Direction) is { } category)
            {
                movement.Suggest(new InboxSuggestion(movement.SuggestedType, category.Id, null, SuggestionSource.Ai));
                suggested++;
            }
        }

        return suggested;
    }

    private static MovementDirection DirectionOf(CategoryType type) =>
        type == CategoryType.Income ? MovementDirection.In : MovementDirection.Out;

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
