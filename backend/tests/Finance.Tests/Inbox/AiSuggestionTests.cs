using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class AiSuggestionTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Salary = Guid.NewGuid();

    private static readonly IReadOnlyList<ActiveCategory> Active =
    [
        new(Groceries, "groceries", "Groceries", CategoryType.Expense),
        new(Salary, "salary", "Salary", CategoryType.Income),
    ];

    private sealed class FakeSuggester(Func<IReadOnlyList<CategorySuggestionItem>, IReadOnlyDictionary<string, string>> answer)
        : ICategorySuggester
    {
        public List<(IReadOnlyList<CategorySuggestionItem> Items, IReadOnlyList<CategoryChoice> Categories)> Calls { get; } = [];

        public Task<IReadOnlyDictionary<string, string>> SuggestAsync(IReadOnlyList<CategorySuggestionItem> items,
            IReadOnlyList<CategoryChoice> categories, CancellationToken ct)
        {
            Calls.Add((items, categories));
            return Task.FromResult(answer(items));
        }
    }

    private static FakeSuggester Answering(params string?[] categoryKeys) =>
        new(items => items.Select((item, i) => (item.Key, Category: i < categoryKeys.Length ? categoryKeys[i] : null))
            .Where(x => x.Category is not null)
            .ToDictionary(x => x.Key, x => x.Category!));

    private static BankMovement Movement(MovementDirection direction = MovementDirection.Out,
        string description = "LOJA EXEMPLO", InboxSuggestion? suggestion = null)
    {
        var m = BankMovement.Create(Account, DataSource.Bank, new BankMovementDraft($"e-{Guid.NewGuid()}",
            new DateOnly(2026, 12, 15), null, 40m, "EUR", direction, description, null)).Value;
        m.Suggest(suggestion ?? new InboxSuggestion(
            direction == MovementDirection.In ? TransactionType.Income : TransactionType.Expense, null, null,
            SuggestionSource.None));
        return m;
    }

    private static Task<int> Apply(ICategorySuggester suggester, bool enabled, params BankMovement[] movements) =>
        Suggestions.AddAiSuggestionsAsync(movements, enabled, suggester, Active, CancellationToken.None);

    [Fact]
    public async Task Disabled_makes_no_call_and_suggests_nothing()
    {
        var suggester = Answering("groceries");
        var m = Movement();

        (await Apply(suggester, enabled: false, m)).ShouldBe(0);

        suggester.Calls.ShouldBeEmpty();
        m.SuggestionSource.ShouldBe(SuggestionSource.None);
        m.SuggestedCategoryId.ShouldBeNull();
    }

    [Fact]
    public void Ai_suggestions_are_off_by_default() =>
        InboxSettings.CreateDefault().AiSuggestionsEnabled.ShouldBeFalse();

    [Fact]
    public async Task Enabled_suggests_an_active_category_and_says_it_came_from_the_ai()
    {
        var m = Movement();

        (await Apply(Answering("groceries"), enabled: true, m)).ShouldBe(1);

        m.SuggestedType.ShouldBe(TransactionType.Expense);
        m.SuggestedCategoryId.ShouldBe(Groceries);
        m.SuggestionSource.ShouldBe(SuggestionSource.Ai);
    }

    [Fact]
    public async Task One_call_per_batch_with_only_the_unsuggested_new_items()
    {
        var suggester = Answering("groceries", "salary");
        var ruled = Movement(suggestion: new InboxSuggestion(TransactionType.Expense, Groceries, null, SuggestionSource.Rule));
        var transfer = Movement(suggestion: new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.None));
        var open = Movement(description: "LOJA EXEMPLO");
        var income = Movement(MovementDirection.In, "EMPRESA EXEMPLO");

        await Apply(suggester, enabled: true, ruled, transfer, open, income);

        var call = suggester.Calls.ShouldHaveSingleItem();
        call.Items.Select(i => (i.Description, i.Direction)).ShouldBe(
            [("LOJA EXEMPLO", MovementDirection.Out), ("EMPRESA EXEMPLO", MovementDirection.In)]);
        ruled.SuggestionSource.ShouldBe(SuggestionSource.Rule);
        transfer.SuggestedType.ShouldBe(TransactionType.Transfer);
        income.SuggestedCategoryId.ShouldBe(Salary);
    }

    [Fact]
    public async Task Automatically_linked_movements_are_not_sent()
    {
        var suggester = Answering("groceries");
        var linked = Movement();
        linked.Link(Guid.NewGuid(), automatically: true, DateTimeOffset.UnixEpoch);

        await Apply(suggester, enabled: true, linked);

        suggester.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Nothing_to_suggest_makes_no_call()
    {
        var suggester = Answering();

        await Apply(suggester, enabled: true);

        suggester.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_ai_sees_only_the_owner_active_category_names_with_their_kind()
    {
        var suggester = Answering();

        await Apply(suggester, enabled: true, Movement());

        suggester.Calls.ShouldHaveSingleItem().Categories.ShouldBe(
        [
            new CategoryChoice("groceries", "Groceries", MovementDirection.Out),
            new CategoryChoice("salary", "Salary", MovementDirection.In),
        ]);
    }

    [Fact]
    public async Task Unknown_category_keys_are_dropped()
    {
        var m = Movement();

        (await Apply(Answering("not-a-category"), enabled: true, m)).ShouldBe(0);

        m.SuggestedCategoryId.ShouldBeNull();
        m.SuggestionSource.ShouldBe(SuggestionSource.None);
    }

    [Fact]
    public async Task A_category_of_the_wrong_kind_is_dropped()
    {
        var m = Movement(MovementDirection.Out);

        (await Apply(Answering("salary"), enabled: true, m)).ShouldBe(0);

        m.SuggestedCategoryId.ShouldBeNull();
    }

    [Fact]
    public async Task Answers_for_items_that_were_not_asked_are_ignored()
    {
        var m = Movement();
        var suggester = new FakeSuggester(_ => new Dictionary<string, string> { ["999"] = "groceries" });

        (await Apply(suggester, enabled: true, m)).ShouldBe(0);

        m.SuggestedCategoryId.ShouldBeNull();
    }
}
