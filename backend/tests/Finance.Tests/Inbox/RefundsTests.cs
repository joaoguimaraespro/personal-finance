using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class RefundsTests
{
    private const string Merchant = "CAFE EXEMPLO";
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Restaurants = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Salary = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 15);

    private static readonly IReadOnlyDictionary<Guid, CategoryType> Active = new Dictionary<Guid, CategoryType>
    {
        [Restaurants] = CategoryType.Expense,
        [Groceries] = CategoryType.Expense,
        [Salary] = CategoryType.Income,
    };

    private static BankMovement Movement(MovementDirection direction = MovementDirection.In, string merchant = Merchant,
        decimal amount = 9.99m)
    {
        var movement = BankMovement.Create(Account, DataSource.Bank, new BankMovementDraft(Guid.NewGuid().ToString(),
            Day, null, amount, "EUR", direction, merchant, null)).Value;
        movement.Suggest(Suggestions.For(movement, null, new Dictionary<string, CategoryRule>(), Active,
            new Dictionary<string, Guid>()));
        return movement;
    }

    private static EarlierExpense Expense(int daysBefore = 5, Guid? category = null, string merchant = Merchant,
        decimal amount = 9.99m, string currency = "EUR") =>
        new(merchant, amount, currency, Day.AddDays(-daysBefore), category);

    private static InboxSuggestion Suggested(BankMovement m) =>
        new(m.SuggestedType, m.SuggestedCategoryId, m.SuggestedCounterAccountId, m.SuggestionSource);

    private static readonly InboxSuggestion PlainIncome = new(TransactionType.Income, null, null, SuggestionSource.None);

    [Fact]
    public void Money_back_for_an_earlier_expense_is_suggested_as_its_refund()
    {
        var back = Movement();

        Refunds.Suggest([back], [Expense(category: Restaurants)], Active);

        Suggested(back).ShouldBe(new InboxSuggestion(TransactionType.Expense, Restaurants, null, SuggestionSource.None));
        var draft = InboxCommands.DraftFor(back, new ConfirmRequest()).Value;
        draft.IsRefund.ShouldBeTrue();
        draft.CategoryId.ShouldBe(Restaurants);
    }

    [Fact]
    public void The_latest_matching_expense_gives_the_category()
    {
        var back = Movement();

        Refunds.Suggest([back], [Expense(20, Groceries), Expense(2, Restaurants), Expense(9, Groceries)], Active);

        back.SuggestedCategoryId.ShouldBe(Restaurants);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void An_expense_from_the_same_day_up_to_ninety_days_before_matches(int daysBefore)
    {
        var back = Movement();

        Refunds.Suggest([back], [Expense(daysBefore, Restaurants)], Active);

        back.SuggestedCategoryId.ShouldBe(Restaurants);
    }

    public static TheoryData<EarlierExpense> OtherExpenses =>
    [
        Expense(category: Restaurants, merchant: "OUTRA LOJA EXEMPLO"),
        Expense(category: Restaurants, amount: 10m),
        Expense(category: Restaurants, currency: "USD"),
        Expense(daysBefore: -1, category: Restaurants),
        Expense(daysBefore: Refunds.WindowDays + 1, category: Restaurants),
    ];

    [Theory]
    [MemberData(nameof(OtherExpenses))]
    public void An_expense_that_does_not_match_leaves_an_income(EarlierExpense other)
    {
        var back = Movement();

        Refunds.Suggest([back], [other], Active);

        Suggested(back).ShouldBe(PlainIncome);
    }

    [Fact]
    public void A_learned_income_or_a_transfer_is_kept()
    {
        var income = Movement();
        income.Suggest(new InboxSuggestion(TransactionType.Income, Salary, null, SuggestionSource.Rule));
        var transfer = Movement();
        transfer.Suggest(new InboxSuggestion(TransactionType.Transfer, null, Guid.NewGuid(), SuggestionSource.None));

        Refunds.Suggest([income, transfer], [Expense(category: Restaurants)], Active);

        income.SuggestedCategoryId.ShouldBe(Salary);
        transfer.SuggestedType.ShouldBe(TransactionType.Transfer);
    }

    [Fact]
    public void Money_going_out_again_is_not_a_refund()
    {
        var again = Movement(MovementDirection.Out);

        Refunds.Suggest([again], [Expense(category: Restaurants)], Active);

        again.SuggestedCategoryId.ShouldBeNull();
    }

    [Fact]
    public void An_archived_category_is_left_for_the_owner_to_pick()
    {
        var back = Movement();

        Refunds.Suggest([back], [Expense(category: Guid.NewGuid())], Active);

        Suggested(back).ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));
        back.HasSuggestion.ShouldBeFalse();
    }

    [Fact]
    public async Task The_ai_is_not_asked_to_file_a_refund_as_income()
    {
        var back = Movement();
        Refunds.Suggest([back], [Expense()], Active);

        await Suggestions.AddAiSuggestionsAsync([back], enabled: true, new SalaryForEverything(),
            [new ActiveCategory(Salary, "salary", "Salary", CategoryType.Income)], CancellationToken.None);

        Suggested(back).ShouldBe(new InboxSuggestion(TransactionType.Expense, null, null, SuggestionSource.None));
    }

    private sealed class SalaryForEverything : ICategorySuggester
    {
        public Task<IReadOnlyDictionary<string, string>> SuggestAsync(IReadOnlyList<CategorySuggestionItem> items,
            IReadOnlyList<CategoryChoice> categories, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(items.ToDictionary(i => i.Key, _ => "salary"));
    }
}
