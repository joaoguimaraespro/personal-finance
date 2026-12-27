using Finance.Application.Inbox;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

/// <summary>What a new or changed rule does to a movement that already waits in the inbox.</summary>
public sealed class RuleChangeTests
{
    private const string Merchant = "SUPERMERCADO EXEMPLO";
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Restaurants = Guid.NewGuid();
    private static readonly Guid Salary = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<Guid, CategoryType> Active = new Dictionary<Guid, CategoryType>
    {
        [Groceries] = CategoryType.Expense,
        [Restaurants] = CategoryType.Expense,
        [Salary] = CategoryType.Income,
    };

    private static BankMovement Waiting(InboxSuggestion? suggested = null,
        MovementDirection direction = MovementDirection.Out)
    {
        var movement = BankMovement.Create(Account, DataSource.Bank, new BankMovementDraft("e-1",
            new DateOnly(2026, 12, 15), null, 40m, "EUR", direction, Merchant, null)).Value;
        if (suggested is not null)
        {
            movement.Suggest(suggested);
        }

        return movement;
    }

    private static CategoryRule Rule(TransactionType type, Guid? category, Guid? counter = null) =>
        CategoryRule.FromConfirmation(Merchant, new RuleTarget(type, category, null, counter), Now).Value;

    private static InboxSuggestion Suggested(BankMovement m) =>
        new(m.SuggestedType, m.SuggestedCategoryId, m.SuggestedCounterAccountId, m.SuggestionSource);

    private static InboxSuggestion After(BankMovement movement, CategoryRule rule)
    {
        Suggestions.Refresh([movement], [rule], Active);
        return Suggested(movement);
    }

    [Theory]
    [InlineData(SuggestionSource.Rule)]
    [InlineData(SuggestionSource.Ai)]
    public void The_rule_replaces_an_earlier_rule_or_ai_suggestion(SuggestionSource earlier) =>
        After(Waiting(new InboxSuggestion(TransactionType.Expense, Restaurants, null, earlier)),
                Rule(TransactionType.Expense, Groceries))
            .ShouldBe(new InboxSuggestion(TransactionType.Expense, Groceries, null, SuggestionSource.Rule));

    [Fact]
    public void A_transfer_to_an_own_account_seen_by_its_iban_is_kept()
    {
        var transfer = new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.None);

        After(Waiting(transfer), Rule(TransactionType.Expense, Groceries)).ShouldBe(transfer);
    }

    [Fact]
    public void A_refund_is_kept_when_the_rule_is_about_spending()
    {
        var refund = new InboxSuggestion(TransactionType.Expense, Groceries, null, SuggestionSource.None);

        After(Waiting(refund, MovementDirection.In), Rule(TransactionType.Expense, Restaurants)).ShouldBe(refund);
    }

    [Fact]
    public void A_rule_that_no_longer_fits_takes_its_suggestion_back() =>
        After(Waiting(new InboxSuggestion(TransactionType.Expense, Groceries, null, SuggestionSource.Rule)),
                Rule(TransactionType.Income, Salary))
            .ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));

    [Fact]
    public void A_transfer_rule_never_points_an_account_at_itself() =>
        After(Waiting(), Rule(TransactionType.Transfer, null, Account))
            .ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));

    [Fact]
    public void A_decided_movement_is_left_alone()
    {
        var movement = Waiting();
        movement.Ignore(Now);

        After(movement, Rule(TransactionType.Expense, Groceries)).CategoryId.ShouldBeNull();
    }
}
