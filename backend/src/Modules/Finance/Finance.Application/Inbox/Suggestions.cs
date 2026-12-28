using System.Globalization;
using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Finance.Application.Inbox;

/// <summary>An active category the AI may choose from.</summary>
public sealed record ActiveCategory(Guid Id, string Key, string Name, CategoryType Type);

/// <summary>
/// Proposes how to file a new inbox item, without the AI: a transfer when the counterparty is another of the owner's
/// own accounts, else the learned rule for the merchant when its category is active and fits the direction, else the
/// plain type from the direction with no category. A rule that points to a person proposes nothing here: whether it is a
/// payment depends on what is owed when the owner looks (<see cref="InboxMatcher"/>).
/// </summary>
public static class Suggestions
{
    public static InboxSuggestion For(BankMovement movement, string? counterpartyAccountSuffix,
        IReadOnlyDictionary<string, CategoryRule> rulesByMerchant,
        IReadOnlyDictionary<Guid, CategoryType> activeCategories,
        IReadOnlyDictionary<string, Guid> ownAccountsBySuffix, IReadOnlySet<Guid>? people = null)
    {
        if (counterpartyAccountSuffix is not null &&
            ownAccountsBySuffix.TryGetValue(counterpartyAccountSuffix, out var own) && own != movement.AccountId)
        {
            return new InboxSuggestion(TransactionType.Transfer, null, own, SuggestionSource.None);
        }

        var plain = PlainType(movement);
        if (movement.MerchantKey is { } key && rulesByMerchant.TryGetValue(key, out var rule) &&
            FromRule(rule, movement, activeCategories, people) is { } learned)
        {
            return learned;
        }

        return new InboxSuggestion(plain, null, null, SuggestionSource.None);
    }

    /// <summary>
    /// Applies new or changed <paramref name="rules"/> to the movements still waiting, with the precedence of
    /// <see cref="For"/>: a transfer seen by the counterparty's account is kept, and a rule that no longer fits takes
    /// back what a rule had suggested.
    /// </summary>
    public static void Refresh(IEnumerable<BankMovement> waiting, IReadOnlyCollection<CategoryRule> rules,
        IReadOnlyDictionary<Guid, CategoryType> activeCategories, IReadOnlySet<Guid>? people = null)
    {
        var byMerchant = rules.ToDictionary(r => r.MerchantKey, StringComparer.Ordinal);
        foreach (var movement in waiting.Where(m => m.State == BankMovementState.New && !IsOwnAccountTransfer(m)))
        {
            if (movement.MerchantKey is not { } key || !byMerchant.TryGetValue(key, out var rule))
            {
                continue;
            }

            if (FromRule(rule, movement, activeCategories, people) is { } learned)
            {
                movement.Suggest(learned);
            }
            else if (movement.SuggestionSource == SuggestionSource.Rule)
            {
                movement.Suggest(new InboxSuggestion(PlainType(movement), null, null, SuggestionSource.None));
            }
        }
    }

    /// <summary>Refreshes every waiting movement of the merchants of <paramref name="rules"/> and saves.</summary>
    public static async Task RefreshWaitingAsync(IFinanceDb db, IReadOnlyCollection<CategoryRule> rules,
        CancellationToken ct)
    {
        if (rules.Count == 0)
        {
            return;
        }

        var merchants = rules.Select(r => r.MerchantKey).ToList();
        var waiting = await db.BankMovements
            .Where(m => m.State == BankMovementState.New && merchants.Contains(m.MerchantKey!))
            .ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return;
        }

        var active = await db.Categories.AsNoTracking().Where(c => c.ArchivedAtUtc == null)
            .ToDictionaryAsync(c => c.Id, c => c.Type, ct);
        Refresh(waiting, rules, active, await PeopleAsync(db, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Every person, archived or not: the accounts a rule can point to that are not the owner's.</summary>
    public static async Task<IReadOnlySet<Guid>> PeopleAsync(IFinanceDb db, CancellationToken ct) =>
        (await db.Accounts.AsNoTracking().Where(a => a.Kind == AccountKind.Person).Select(a => a.Id).ToListAsync(ct))
        .ToHashSet();

    private static bool IsOwnAccountTransfer(BankMovement movement) =>
        movement.SuggestedType == TransactionType.Transfer && movement.SuggestionSource == SuggestionSource.None;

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

    private static TransactionType PlainType(BankMovement movement) =>
        movement.Direction == MovementDirection.In ? TransactionType.Income : TransactionType.Expense;

    private static InboxSuggestion? FromRule(CategoryRule rule, BankMovement movement,
        IReadOnlyDictionary<Guid, CategoryType> activeCategories, IReadOnlySet<Guid>? people)
    {
        var plain = PlainType(movement);
        if (rule.Type == TransactionType.Transfer)
        {
            return rule.CounterAccountId is { } target && target != movement.AccountId &&
                   people?.Contains(target) != true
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
