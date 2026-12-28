using Finance.Application.Inbox;
using Finance.Domain.Inbox;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class InboxMatcherRecurringTests
{
    private static readonly Guid Bank = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly Guid SalaryCategory = Guid.NewGuid();
    private static readonly DateOnly Due = new(2027, 1, 25);
    private static readonly MatchRules Rules = new(10m, 5);

    private static BankMovement Movement(decimal signed, int days = 0, string? from = "EMPRESA EXEMPLO",
        Guid? account = null, string currency = "EUR") =>
        BankMovement.Create(account ?? Bank, DataSource.Bank, new BankMovementDraft(Guid.NewGuid().ToString(),
            Due.AddDays(days), null, Math.Abs(signed), currency,
            signed > 0 ? MovementDirection.In : MovementDirection.Out, null, from)).Value;

    private static RecurringTransaction Template(string name = "Salary", TransactionType type = TransactionType.Income,
        decimal amount = 1850m, Guid? category = null, Guid? account = null, Guid? counter = null,
        RecurrenceFrequency frequency = RecurrenceFrequency.Monthly) =>
        RecurringTransaction.Create(new RecurringDefinition(name, type, amount, "EUR", account ?? Bank, frequency, Due,
            CategoryId: category ?? (type is TransactionType.Income ? SalaryCategory : null),
            CounterAccountId: counter));

    private static ExpectedEntry Entry(RecurringTransaction? template = null, int days = 0)
    {
        var from = template ?? Template();
        return new ExpectedEntry(Guid.NewGuid(), from, Due.AddDays(days), from.Amount, from.Currency);
    }

    private static CategoryRule Rule(string merchant, RuleTarget target) =>
        CategoryRule.FromConfirmation(merchant, target, DateTimeOffset.UnixEpoch).Value;

    private static InboxMatches Match(BankMovement movement, ExpectedEntry[] entries, params CategoryRule[] learned) =>
        InboxMatcher.Match([movement], new MatchPool(entries, [], [], learned), Rules)[movement.Id];

    [Fact]
    public void The_expected_salary_is_recognised_with_no_difference()
    {
        var entry = Entry();

        var match = Match(Movement(1850m), [entry]).Match.ShouldNotBeNull();

        match.Kind.ShouldBe(InboxMatchKind.Recurring);
        match.Id.ShouldBe(entry.Id);
        match.Name.ShouldBe("Salary");
        match.DueOn.ShouldBe(Due);
        match.ShowsMonth.ShouldBeTrue();
        match.ExpectedAmount.ShouldBe(1850m);
        match.Difference.ShouldBe(0m);
        match.TolerancePercent.ShouldBe(10m);
    }

    [Theory]
    [InlineData(2035, 185)]
    [InlineData(1665, -185)]
    public void An_amount_at_the_tolerance_matches_and_says_the_difference(int amount, int difference) =>
        Match(Movement(amount), [Entry()]).Match.ShouldNotBeNull().Difference.ShouldBe(difference);

    [Fact]
    public void An_amount_outside_the_tolerance_does_not_match()
    {
        Match(Movement(2035.01m), [Entry()]).Match.ShouldBeNull();
        Match(Movement(1664.99m), [Entry()]).Match.ShouldBeNull();
    }

    [Theory]
    [InlineData(-5, true)]
    [InlineData(5, true)]
    [InlineData(-6, false)]
    [InlineData(6, false)]
    public void The_day_must_be_within_the_window(int days, bool matches) =>
        (Match(Movement(1850m, days), [Entry()]).Match is not null).ShouldBe(matches);

    [Fact]
    public void Another_account_direction_or_currency_does_not_match()
    {
        Match(Movement(1850m, account: Savings), [Entry()]).Match.ShouldBeNull();
        Match(Movement(-1850m), [Entry()]).Match.ShouldBeNull();
        Match(Movement(1850m, currency: "USD"), [Entry()]).Match.ShouldBeNull();
    }

    [Fact]
    public void A_merchant_filed_under_another_category_is_not_the_subscription()
    {
        var category = Guid.NewGuid();
        var entry = Entry(Template("Streaming", TransactionType.Expense, 10.99m, category));
        var groceries = Rule("SUPERMERCADO EXEMPLO",
            new RuleTarget(TransactionType.Expense, Guid.NewGuid(), null, null));
        var streaming = Rule("STREAMING EXEMPLO", new RuleTarget(TransactionType.Expense, category, null, null));

        Match(Movement(-10.50m, from: "SUPERMERCADO EXEMPLO"), [entry], groceries).Match.ShouldBeNull();
        Match(Movement(-10.50m, from: "STREAMING EXEMPLO"), [entry], streaming).Match.ShouldNotBeNull();
    }

    [Fact]
    public void A_transfer_to_an_own_account_matches_only_an_entry_that_names_it()
    {
        var movement = Movement(-200m, from: "Poupança");
        movement.Suggest(new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.None));

        Match(movement, [Entry(Template("Rent", TransactionType.Expense, 200m, Guid.NewGuid()))]).Match.ShouldBeNull();
        Match(movement, [Entry(Template("Put aside", TransactionType.Transfer, 200m, counter: Savings))]).Match
            .ShouldNotBeNull();
    }

    [Fact]
    public void A_transfer_is_recognised_from_the_side_that_receives_it() =>
        Match(Movement(200m, account: Savings),
                [Entry(Template("Put aside", TransactionType.Transfer, 200m, counter: Savings))]).Match
            .ShouldNotBeNull();

    [Fact]
    public void One_entry_goes_to_the_closest_movement_only()
    {
        var entry = Entry();
        var close = Movement(1850m, 1);
        var far = Movement(1850m, 3);

        var matches = InboxMatcher.Match([far, close], new MatchPool([entry], [], [], []), Rules);

        matches[close.Id].Match.ShouldNotBeNull();
        matches[far.Id].Match.ShouldBeNull();
        matches[far.Id].Candidates.ShouldBeEmpty();
    }

    [Fact]
    public void Both_sides_of_a_transfer_are_recognised_as_the_same_entry()
    {
        var entry = Entry(Template("Put aside", TransactionType.Transfer, 200m, counter: Savings));
        var sent = Movement(-200m);
        var received = Movement(200m, 1, account: Savings);

        var matches = InboxMatcher.Match([sent, received], new MatchPool([entry], [], [], []), Rules);

        matches[sent.Id].Match.ShouldNotBeNull().Id.ShouldBe(entry.Id);
        matches[received.Id].Match.ShouldNotBeNull().Id.ShouldBe(entry.Id);
    }

    [Fact]
    public void A_known_merchant_wins_over_a_closer_amount()
    {
        var category = Guid.NewGuid();
        var known = Entry(Template("Power", TransactionType.Expense, 52m, category));
        var other = Entry(Template("Water", TransactionType.Expense, 50m, Guid.NewGuid()));
        var unclassified = Entry(Template("Transfer out", TransactionType.InvestmentContribution, 50m));
        var rule = Rule("ENERGIA EXEMPLO", new RuleTarget(TransactionType.Expense, category, null, null));

        Match(Movement(-50m, from: "ENERGIA EXEMPLO"), [other, unclassified, known], rule).Match.ShouldNotBeNull()
            .Id.ShouldBe(known.Id);
    }

    [Fact]
    public void Entries_that_fit_equally_well_are_offered_with_none_chosen()
    {
        var one = Entry(Template("Gym", TransactionType.Expense, 30m, Guid.NewGuid()));
        var two = Entry(Template("Phone", TransactionType.Expense, 30m, Guid.NewGuid()));

        var result = Match(Movement(-30m), [one, two]);

        result.Match.ShouldBeNull();
        result.Candidates.Select(c => c.Id).ShouldBe([one.Id, two.Id], ignoreOrder: true);
    }

    [Fact]
    public void An_entry_confirmed_by_hand_is_already_recorded()
    {
        var movement = Movement(1900m, 4);
        var recorded = new RecordedEntry(Guid.NewGuid(), Template(), Due, Due, 1850m, "EUR");

        var match = InboxMatcher.Match([movement], new MatchPool([], [recorded], [], []), Rules)[movement.Id].Match
            .ShouldNotBeNull();

        match.Kind.ShouldBe(InboxMatchKind.AlreadyRecorded);
        match.Id.ShouldBe(recorded.TransactionId);
        match.Difference.ShouldBe(50m);
    }

    [Fact]
    public void Weekly_entries_show_the_day() =>
        Match(Movement(-20m), [Entry(Template("Cleaning", TransactionType.Expense, 20m, Guid.NewGuid(),
            frequency: RecurrenceFrequency.Weekly))]).Match.ShouldNotBeNull().ShowsMonth.ShouldBeFalse();

    [Fact]
    public void A_movement_flagged_as_likely_registered_is_left_to_the_owner()
    {
        var movement = Movement(1850m);
        movement.FlagDuplicates([Guid.NewGuid(), Guid.NewGuid()]);

        Match(movement, [Entry()]).ShouldBe(InboxMatches.None);
    }
}
