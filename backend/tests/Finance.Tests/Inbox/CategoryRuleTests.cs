using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;

namespace Finance.Tests.Inbox;

public sealed class CategoryRuleTests
{
    private const string Merchant = "SUPERMERCADO EXEMPLO";
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Restaurants = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static RuleTarget Expense(Guid category) =>
        new(TransactionType.Expense, category, ExpenseNature.Variable, null);

    [Fact]
    public void A_confirmation_creates_a_rule_with_one_hit()
    {
        var rule = CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value;

        rule.MerchantKey.ShouldBe(Merchant);
        rule.Type.ShouldBe(TransactionType.Expense);
        rule.CategoryId.ShouldBe(Groceries);
        rule.Nature.ShouldBe(ExpenseNature.Variable);
        rule.Hits.ShouldBe(1);
        rule.LastUsedUtc.ShouldBe(Now);
    }

    [Fact]
    public void A_later_confirmation_with_another_category_updates_the_rule()
    {
        var rule = CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value;

        rule.Learn(Expense(Restaurants), Now.AddDays(1)).IsSuccess.ShouldBeTrue();

        rule.CategoryId.ShouldBe(Restaurants);
        rule.Hits.ShouldBe(2);
        rule.LastUsedUtc.ShouldBe(Now.AddDays(1));
    }

    [Fact]
    public void Every_confirmation_counts_a_hit()
    {
        var rule = CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value;

        rule.Learn(Expense(Groceries), Now);
        rule.Learn(Expense(Groceries), Now);

        rule.Hits.ShouldBe(3);
    }

    [Fact]
    public void An_owner_edit_changes_the_target_without_a_hit()
    {
        var rule = CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value;

        rule.Edit(new RuleTarget(TransactionType.Income, Restaurants, null, null)).IsSuccess.ShouldBeTrue();

        rule.Type.ShouldBe(TransactionType.Income);
        rule.CategoryId.ShouldBe(Restaurants);
        rule.Hits.ShouldBe(1);
    }

    [Fact]
    public void A_rule_suggests_while_its_category_is_active() =>
        CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value
            .CanSuggest(new HashSet<Guid> { Groceries }).ShouldBeTrue();

    [Fact]
    public void A_rule_is_skipped_when_its_category_is_archived() =>
        CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value
            .CanSuggest(new HashSet<Guid> { Restaurants }).ShouldBeFalse();

    [Fact]
    public void A_transfer_rule_has_no_category_and_always_suggests()
    {
        var account = Guid.NewGuid();
        var rule = CategoryRule.FromConfirmation(Merchant,
            new RuleTarget(TransactionType.Transfer, null, null, account), Now).Value;

        rule.CounterAccountId.ShouldBe(account);
        rule.CanSuggest(new HashSet<Guid>()).ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Merchant_key_is_required(string key) =>
        CategoryRule.FromConfirmation(key, Expense(Groceries), Now).Error
            .ShouldBe(CategoryRuleErrors.MerchantKeyRequired);

    [Theory]
    [InlineData(TransactionType.Expense)]
    [InlineData(TransactionType.Income)]
    public void Expense_and_income_rules_need_a_category(TransactionType type)
    {
        CategoryRule.FromConfirmation(Merchant, new RuleTarget(type, null, null, null), Now).Error
            .ShouldBe(CategoryRuleErrors.CategoryRequired);

        var rule = CategoryRule.FromConfirmation(Merchant, Expense(Groceries), Now).Value;
        rule.Learn(new RuleTarget(type, null, null, null), Now).Error.ShouldBe(CategoryRuleErrors.CategoryRequired);
        rule.Edit(new RuleTarget(type, null, null, null)).Error.ShouldBe(CategoryRuleErrors.CategoryRequired);
        rule.CategoryId.ShouldBe(Groceries);
    }

    [Theory]
    [InlineData(TransactionType.Savings)]
    [InlineData(TransactionType.InvestmentContribution)]
    [InlineData(TransactionType.InvestmentSale)]
    public void Only_expense_income_and_transfer_rules_exist(TransactionType type) =>
        CategoryRule.FromConfirmation(Merchant, new RuleTarget(type, Groceries, null, null), Now).Error
            .ShouldBe(CategoryRuleErrors.UnsupportedType);

    [Fact]
    public void A_restored_rule_keeps_its_hits_and_last_use()
    {
        var rule = CategoryRule.Restore(Merchant, Expense(Groceries), hits: 7, Now).Value;

        rule.MerchantKey.ShouldBe(Merchant);
        rule.CategoryId.ShouldBe(Groceries);
        rule.Hits.ShouldBe(7);
        rule.LastUsedUtc.ShouldBe(Now);
    }

    [Fact]
    public void A_restored_rule_follows_the_same_checks_as_a_learned_one()
    {
        CategoryRule.Restore(" ", Expense(Groceries), hits: 1, Now).Error
            .ShouldBe(CategoryRuleErrors.MerchantKeyRequired);
        CategoryRule.Restore(Merchant, new RuleTarget(TransactionType.Expense, null, null, null), hits: 1, Now).Error
            .ShouldBe(CategoryRuleErrors.CategoryRequired);
        CategoryRule.Restore(Merchant, Expense(Groceries), hits: -1, Now).Value.Hits.ShouldBe(0);
    }

    [Fact]
    public void Inbox_settings_start_with_ai_suggestions_off()
    {
        var settings = InboxSettings.CreateDefault();

        settings.AiSuggestionsEnabled.ShouldBeFalse();

        settings.SetAiSuggestions(true);
        settings.AiSuggestionsEnabled.ShouldBeTrue();
    }
}
