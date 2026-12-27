using Finance.Application.Inbox;
using Finance.Domain.Inbox;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class InboxMatcherPeopleTests
{
    private static readonly Guid Bank = Guid.NewGuid();
    private static readonly DateOnly Day = new(2027, 1, 12);
    private static readonly MatchRules Rules = new(10m, 5);

    private static BankMovement Movement(decimal signed, string? from = null, string? description = null) =>
        BankMovement.Create(Bank, DataSource.Bank, new BankMovementDraft(Guid.NewGuid().ToString(), Day, null,
            Math.Abs(signed), "EUR", signed > 0 ? MovementDirection.In : MovementDirection.Out, description,
            from)).Value;

    private static OpenPerson Person(string name, decimal balance, params decimal[] shares) =>
        new(Guid.NewGuid(), name, "EUR", balance, shares);

    private static CategoryRule FiledAs(string merchant, OpenPerson person) => CategoryRule.FromConfirmation(merchant,
        new RuleTarget(TransactionType.Transfer, null, null, person.Id), DateTimeOffset.UnixEpoch).Value;

    private static InboxMatches Match(BankMovement movement, OpenPerson[] people, params CategoryRule[] learned) =>
        InboxMatcher.Match([movement], new MatchPool([], [], people, learned), Rules)[movement.Id];

    [Theory]
    [InlineData("PESSOA EXEMPLO")]
    [InlineData("Exemplo Silva Pessôa")]
    public void Every_word_of_the_name_in_the_counterparty_is_that_person(string counterparty)
    {
        var person = Person("Pessoa Exemplo", 30m);

        var match = Match(Movement(20m, counterparty), [person]).Match.ShouldNotBeNull();

        match.Kind.ShouldBe(InboxMatchKind.Person);
        match.Id.ShouldBe(person.Id);
        match.Balance.ShouldBe(30m);
        match.BalanceAfter.ShouldBe(10m);
    }

    [Fact]
    public void The_description_is_used_when_the_bank_gives_no_counterparty() =>
        Match(Movement(20m, description: "TRF DE PESSOA EXEMPLO"), [Person("Pessoa Exemplo", 30m)]).Match
            .ShouldNotBeNull();

    [Theory]
    [InlineData("PESSOA OUTRA")]
    [InlineData("PESSOAL EXEMPLO")]
    public void Part_of_a_name_or_of_a_word_is_not_that_person(string counterparty) =>
        Match(Movement(20m, counterparty), [Person("Pessoa Exemplo", 30m)]).ShouldBe(InboxMatches.None);

    [Fact]
    public void Paying_more_than_owed_leaves_the_owner_owing() =>
        Match(Movement(50m, "Pessoa Exemplo"), [Person("Pessoa Exemplo", 30m)]).Match.ShouldNotBeNull()
            .BalanceAfter.ShouldBe(-20m);

    [Fact]
    public void Money_in_needs_a_debt_to_the_owner_and_money_out_a_debt_of_the_owner()
    {
        var owes = Person("Pessoa Exemplo", 30m);
        var owed = Person("Pessoa Exemplo", -12m);

        Match(Movement(-30m, "Pessoa Exemplo"), [owes]).ShouldBe(InboxMatches.None);
        Match(Movement(12m, "Pessoa Exemplo"), [owed]).ShouldBe(InboxMatches.None);
        Match(Movement(-12m, "Pessoa Exemplo"), [owed]).Match.ShouldNotBeNull().BalanceAfter.ShouldBe(0m);
        Match(Movement(30m, "Pessoa Exemplo"), [Person("Pessoa Exemplo", 0m)]).ShouldBe(InboxMatches.None);
    }

    [Theory]
    [InlineData(45, true)]
    [InlineData(15, true)]
    [InlineData(20, false)]
    public void Without_a_name_the_amount_must_be_the_balance_or_one_open_share(int amount, bool matches) =>
        (Match(Movement(amount, "MB WAY"), [Person("Pessoa Exemplo", 45m, 15m, 30m)]).Match is not null)
        .ShouldBe(matches);

    [Fact]
    public void Two_people_who_fit_equally_are_offered_with_none_chosen()
    {
        var one = Person("Pessoa Um", 30m);
        var two = Person("Pessoa Dois", 30m);

        var byAmount = Match(Movement(30m), [one, two]);
        var byName = Match(Movement(10m, "Pessoa Exemplo"), [Person("Pessoa", 30m), Person("Exemplo", 20m)]);

        byAmount.Match.ShouldBeNull();
        byAmount.Candidates.Count.ShouldBe(2);
        byName.Match.ShouldBeNull();
        byName.Candidates.Count.ShouldBe(2);
    }

    [Fact]
    public void The_longer_name_wins()
    {
        var full = Person("Pessoa Exemplo", 20m);

        Match(Movement(10m, "Pessoa Exemplo"), [Person("Pessoa", 30m), full]).Match.ShouldNotBeNull().Id
            .ShouldBe(full.Id);
    }

    [Fact]
    public void A_counterparty_filed_as_a_person_before_is_that_person_only_while_something_is_owed()
    {
        var owes = Person("Pessoa Exemplo", 30m);
        var settled = owes with { Balance = 0m };

        Match(Movement(20m, "ALCUNHA"), [owes], FiledAs("ALCUNHA", owes)).Match.ShouldNotBeNull().Id.ShouldBe(owes.Id);
        Match(Movement(20m, "ALCUNHA"), [settled], FiledAs("ALCUNHA", settled)).ShouldBe(InboxMatches.None);
    }

    [Fact]
    public void A_learned_rule_or_a_refund_beats_the_amount_and_loses_to_the_name()
    {
        var person = Person("Pessoa Exemplo", 30m);
        BankMovement Suggested(string from, TransactionType type, SuggestionSource source)
        {
            var movement = Movement(30m, from);
            movement.Suggest(new InboxSuggestion(type, Guid.NewGuid(), null, source));
            return movement;
        }

        Match(Suggested("LOJA", TransactionType.Income, SuggestionSource.Rule), [person]).ShouldBe(InboxMatches.None);
        Match(Suggested("LOJA", TransactionType.Expense, SuggestionSource.None), [person]).ShouldBe(InboxMatches.None);
        Match(Suggested("LOJA", TransactionType.Income, SuggestionSource.Ai), [person]).Match.ShouldNotBeNull();
        Match(Suggested("Pessoa Exemplo", TransactionType.Income, SuggestionSource.Rule), [person]).Match
            .ShouldNotBeNull();
    }

    [Fact]
    public void A_transfer_between_own_accounts_is_never_a_payment()
    {
        var movement = Movement(30m, "Pessoa Exemplo");
        movement.Suggest(new InboxSuggestion(TransactionType.Transfer, null, Guid.NewGuid(), SuggestionSource.None));

        Match(movement, [Person("Pessoa Exemplo", 30m)]).ShouldBe(InboxMatches.None);
    }

    [Fact]
    public void An_expected_entry_beats_a_person()
    {
        var movement = Movement(30m, "Pessoa Exemplo");
        var template = RecurringTransaction.Create(new RecurringDefinition("Allowance", TransactionType.Income, 30m,
            "EUR", Bank, RecurrenceFrequency.Monthly, Day, CategoryId: Guid.NewGuid()));
        var entry = new ExpectedEntry(Guid.NewGuid(), template, Day, 30m, "EUR");

        InboxMatcher.Match([movement], new MatchPool([entry], [], [Person("Pessoa Exemplo", 30m)], []), Rules)
            [movement.Id].Match.ShouldNotBeNull().Kind.ShouldBe(InboxMatchKind.Recurring);
    }
}
