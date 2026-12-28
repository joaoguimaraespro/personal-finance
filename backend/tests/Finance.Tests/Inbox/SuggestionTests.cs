using Finance.Application.Inbox;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class SuggestionTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Salary = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<Guid, CategoryType> Active = new Dictionary<Guid, CategoryType>
    {
        [Groceries] = CategoryType.Expense,
        [Salary] = CategoryType.Income,
    };

    private static BankMovement Movement(MovementDirection direction, string description = "SUPERMERCADO EXEMPLO") =>
        BankMovement.Create(Account, DataSource.Bank, new BankMovementDraft("e-1", new DateOnly(2026, 12, 15), null,
            40m, "EUR", direction, description, null)).Value;

    private static CategoryRule Rule(string merchant, TransactionType type, Guid? category, Guid? counter = null) =>
        CategoryRule.FromConfirmation(merchant, new RuleTarget(type, category, null, counter), Now).Value;

    private static InboxSuggestion Suggest(BankMovement m, string? counterpartySuffix = null,
        IReadOnlyList<CategoryRule>? rules = null, IReadOnlyDictionary<Guid, CategoryType>? active = null,
        IReadOnlyDictionary<string, Guid>? ownAccounts = null) =>
        Suggestions.For(m, counterpartySuffix, (rules ?? []).ToDictionary(r => r.MerchantKey), active ?? Active,
            ownAccounts ?? new Dictionary<string, Guid>());

    [Fact]
    public void Outgoing_without_a_rule_is_an_expense_with_no_category()
    {
        var s = Suggest(Movement(MovementDirection.Out));

        s.ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));
    }

    [Fact]
    public void Incoming_without_a_rule_is_an_income_with_no_category() =>
        Suggest(Movement(MovementDirection.In)).Type.ShouldBe(TransactionType.Income);

    [Fact]
    public void A_matching_rule_gives_its_category_and_says_so()
    {
        var s = Suggest(Movement(MovementDirection.Out, "COMPRA 1234 SUPERMERCADO EXEMPLO 12/03"),
            rules: [Rule("SUPERMERCADO EXEMPLO", TransactionType.Expense, Groceries)]);

        s.ShouldBe(new InboxSuggestion(TransactionType.Expense, Groceries, null, SuggestionSource.Rule));
    }

    [Fact]
    public void A_rule_with_an_archived_category_suggests_nothing() =>
        Suggest(Movement(MovementDirection.Out), rules: [Rule("SUPERMERCADO EXEMPLO", TransactionType.Expense, Groceries)],
                active: new Dictionary<Guid, CategoryType> { [Salary] = CategoryType.Income })
            .ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));

    [Fact]
    public void An_incoming_movement_gets_an_income_category_only()
    {
        var expenseRule = Rule("SUPERMERCADO EXEMPLO", TransactionType.Expense, Groceries);

        Suggest(Movement(MovementDirection.In), rules: [expenseRule])
            .ShouldBe(new InboxSuggestion(TransactionType.Income, null, null, SuggestionSource.None));
    }

    [Fact]
    public void An_incoming_movement_with_an_income_rule_gets_the_income_category() =>
        Suggest(Movement(MovementDirection.In, "EMPRESA EXEMPLO SALARIO"),
                rules: [Rule("EMPRESA EXEMPLO SALARIO", TransactionType.Income, Salary)])
            .ShouldBe(new InboxSuggestion(TransactionType.Income, Salary, null, SuggestionSource.Rule));

    [Fact]
    public void An_outgoing_movement_never_gets_an_income_category() =>
        Suggest(Movement(MovementDirection.Out, "EMPRESA EXEMPLO SALARIO"),
                rules: [Rule("EMPRESA EXEMPLO SALARIO", TransactionType.Income, Salary)])
            .ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));

    [Fact]
    public void A_rule_category_whose_kind_changed_is_not_used() =>
        Suggest(Movement(MovementDirection.Out), rules: [Rule("SUPERMERCADO EXEMPLO", TransactionType.Expense, Groceries)],
                active: new Dictionary<Guid, CategoryType> { [Groceries] = CategoryType.Income })
            .CategoryId.ShouldBeNull();

    [Theory]
    [InlineData(MovementDirection.Out)]
    [InlineData(MovementDirection.In)]
    public void Counterparty_iban_suffix_of_another_own_account_is_a_transfer(MovementDirection direction) =>
        Suggest(Movement(direction), counterpartySuffix: "4321",
                ownAccounts: new Dictionary<string, Guid> { ["4321"] = Savings, ["9999"] = Account })
            .ShouldBe(new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.None));

    [Fact]
    public void Own_account_match_wins_over_a_rule() =>
        Suggest(Movement(MovementDirection.Out), counterpartySuffix: "4321",
                rules: [Rule("SUPERMERCADO EXEMPLO", TransactionType.Expense, Groceries)],
                ownAccounts: new Dictionary<string, Guid> { ["4321"] = Savings })
            .Type.ShouldBe(TransactionType.Transfer);

    [Fact]
    public void The_movement_own_account_is_not_a_transfer_target() =>
        Suggest(Movement(MovementDirection.Out), counterpartySuffix: "9999",
                ownAccounts: new Dictionary<string, Guid> { ["9999"] = Account })
            .Type.ShouldBe(TransactionType.Expense);

    [Fact]
    public void Unknown_iban_suffix_is_not_a_transfer() =>
        Suggest(Movement(MovementDirection.Out), counterpartySuffix: "1111",
                ownAccounts: new Dictionary<string, Guid> { ["4321"] = Savings })
            .Type.ShouldBe(TransactionType.Expense);

    [Fact]
    public void A_transfer_rule_suggests_a_transfer_to_its_account() =>
        Suggest(Movement(MovementDirection.Out, "POUPANCA EXEMPLO"),
                rules: [Rule("POUPANCA EXEMPLO", TransactionType.Transfer, null, Savings)])
            .ShouldBe(new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.Rule));

    [Fact]
    public void A_rule_that_points_to_a_person_suggests_the_plain_type()
    {
        var person = Guid.NewGuid();
        var rule = Rule("PESSOA EXEMPLO", TransactionType.Transfer, null, person);
        InboxSuggestion With(MovementDirection direction) => Suggestions.For(Movement(direction, "PESSOA EXEMPLO"), null,
            new Dictionary<string, CategoryRule> { [rule.MerchantKey] = rule }, Active, new Dictionary<string, Guid>(),
            new HashSet<Guid> { person });

        With(MovementDirection.In).ShouldBe(new InboxSuggestion(TransactionType.Income, null, null, SuggestionSource.None));
        With(MovementDirection.Out).ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));
    }

    [Fact]
    public void Suggest_stores_the_suggestion_on_the_movement()
    {
        var m = Movement(MovementDirection.Out);

        m.Suggest(new InboxSuggestion(TransactionType.Expense, Groceries, null, SuggestionSource.Rule));

        m.SuggestedType.ShouldBe(TransactionType.Expense);
        m.SuggestedCategoryId.ShouldBe(Groceries);
        m.SuggestedCounterAccountId.ShouldBeNull();
        m.SuggestionSource.ShouldBe(SuggestionSource.Rule);
        m.HasSuggestion.ShouldBeTrue();
    }

    [Fact]
    public void A_movement_without_a_category_or_transfer_target_has_no_suggestion()
    {
        var m = Movement(MovementDirection.Out);
        m.Suggest(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));
        m.HasSuggestion.ShouldBeFalse();

        m.Suggest(new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.None));
        m.HasSuggestion.ShouldBeTrue();
    }
}
