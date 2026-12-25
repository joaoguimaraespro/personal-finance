using Finance.Domain.Categories;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Domain.Inbox;

/// <summary>What a rule files a merchant's movements as. Transfers name the other own account, not a category.</summary>
public sealed record RuleTarget(TransactionType Type, Guid? CategoryId, ExpenseNature? Nature, Guid? CounterAccountId);

/// <summary>
/// A learned merchant → type and category mapping: created by the first confirmation of a movement from the merchant,
/// moved to whatever the owner chose on each later confirmation, and editable by the owner.
/// </summary>
public sealed class CategoryRule : Entity, IAuditable
{
    private CategoryRule() { }

    public string MerchantKey { get; private set; } = string.Empty;
    public TransactionType Type { get; private set; }
    public Guid? CategoryId { get; private set; }
    public ExpenseNature? Nature { get; private set; }
    public Guid? CounterAccountId { get; private set; }
    public int Hits { get; private set; }
    public DateTimeOffset LastUsedUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public static Result<CategoryRule> FromConfirmation(string merchantKey, RuleTarget target, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(merchantKey))
        {
            return CategoryRuleErrors.MerchantKeyRequired;
        }

        var rule = new CategoryRule { MerchantKey = merchantKey.Trim() };
        var learned = rule.Learn(target, now);
        return learned.IsSuccess ? rule : Result.Failure<CategoryRule>(learned.Error);
    }

    /// <summary>A rule read back from an archive, with the use it already had.</summary>
    public static Result<CategoryRule> Restore(string merchantKey, RuleTarget target, int hits,
        DateTimeOffset lastUsed)
    {
        var restored = FromConfirmation(merchantKey, target, lastUsed);
        if (restored.IsSuccess)
        {
            restored.Value.Hits = Math.Max(0, hits);
        }

        return restored;
    }

    /// <summary>The owner confirmed another movement from this merchant as <paramref name="target"/>.</summary>
    public Result Learn(RuleTarget target, DateTimeOffset now)
    {
        var applied = Edit(target);
        if (applied.IsFailure)
        {
            return applied;
        }

        Hits++;
        LastUsedUtc = now;
        return Result.Success();
    }

    /// <summary>The owner changed the rule by hand; it does not count as a use.</summary>
    public Result Edit(RuleTarget target)
    {
        if (Validate(target) is { } error)
        {
            return error;
        }

        Type = target.Type;
        CategoryId = target.Type == TransactionType.Transfer ? null : target.CategoryId;
        Nature = target.Type == TransactionType.Expense ? target.Nature : null;
        CounterAccountId = target.Type == TransactionType.Transfer ? target.CounterAccountId : null;
        return Result.Success();
    }

    /// <summary>A rule whose category was archived (not in <paramref name="activeCategoryIds"/>) suggests nothing.</summary>
    public bool CanSuggest(IReadOnlySet<Guid> activeCategoryIds) =>
        CategoryId is not { } category || activeCategoryIds.Contains(category);

    private static Error? Validate(RuleTarget target) => target.Type switch
    {
        TransactionType.Expense or TransactionType.Income when target.CategoryId is null =>
            CategoryRuleErrors.CategoryRequired,
        TransactionType.Expense or TransactionType.Income or TransactionType.Transfer => null,
        _ => CategoryRuleErrors.UnsupportedType,
    };
}

public static class CategoryRuleErrors
{
    public static readonly Error NotFound = Error.NotFound("CategoryRule.NotFound", "Rule not found.");

    public static readonly Error MerchantKeyRequired =
        Error.Validation("CategoryRule.MerchantKey", "A rule needs a merchant.");

    public static readonly Error CategoryRequired =
        Error.Validation("CategoryRule.Category", "Expense and income rules need a category.");

    public static readonly Error UnsupportedType =
        Error.Validation("CategoryRule.Type", "A rule files movements as an expense, an income or a transfer.");
}
