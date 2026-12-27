using Finance.Application.Transactions;
using Finance.Domain.Accounts;
using Finance.Domain.Transactions;

namespace Finance.Tests.Sharing;

public sealed class NewPersonShareTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    private static Account Person(string name, bool archived = false)
    {
        var person = Account.Create(name, AccountKind.Person, "EUR", 0m, Today);
        if (archived)
        {
            person.Archive(Now);
        }

        return person;
    }

    private static TransactionRequest Expense(params ShareRequest[] shares) => new(TransactionType.Expense, Today, 30m,
        "EUR", Guid.NewGuid(), Guid.NewGuid(), null, null, null, null, null, "Jantar", null, Shares: shares);

    private static bool IsValid(params ShareRequest[] shares) =>
        new TransactionRequestValidator().Validate(Expense(shares)).IsValid;

    [Fact]
    public void A_share_names_an_existing_person_or_a_new_one()
    {
        IsValid(new ShareRequest(Guid.NewGuid(), 10m)).ShouldBeTrue();
        IsValid(new ShareRequest(null, 10m, "Pessoa Exemplo")).ShouldBeTrue();
    }

    [Fact]
    public void A_share_with_both_or_neither_is_refused()
    {
        IsValid(new ShareRequest(Guid.NewGuid(), 10m, "Pessoa Exemplo")).ShouldBeFalse();
        IsValid(new ShareRequest(null, 10m)).ShouldBeFalse();
        IsValid(new ShareRequest(null, 10m, "   ")).ShouldBeFalse();
    }

    [Fact]
    public void A_new_name_fits_an_account_name()
    {
        IsValid(new ShareRequest(null, 10m, new string('a', 80))).ShouldBeTrue();
        IsValid(new ShareRequest(null, 10m, new string('a', 81))).ShouldBeFalse();
    }

    [Theory]
    [InlineData("  pessoa exemplo ")]
    [InlineData("PESSOA EXEMPLO")]
    [InlineData("Pessôa Exemplo")]
    public void A_typed_name_reuses_the_person_with_the_same_name(string typed)
    {
        var existing = Person("Pessoa Exemplo");

        var match = SharePeople.Match([new ShareRequest(null, 10m, typed)], [Person("Outra Pessoa"), existing], [])
            .Value.ShouldHaveSingleItem();

        match.Person.ShouldBe(existing);
        match.Amount.ShouldBe(10m);
    }

    [Fact]
    public void A_typed_name_prefers_an_active_person_to_an_archived_one()
    {
        var active = Person("Pessoa Exemplo");

        SharePeople.Match([new ShareRequest(null, 10m, "Pessoa Exemplo")],
            [Person("Pessoa Exemplo", archived: true), active], []).Value.Single().Person.ShouldBe(active);
    }

    [Fact]
    public void A_typed_name_finds_an_archived_person()
    {
        var archived = Person("Pessoa Exemplo", archived: true);

        SharePeople.Match([new ShareRequest(null, 10m, "Pessoa Exemplo")], [archived], [])
            .Value.Single().Person.ShouldBe(archived);
    }

    [Fact]
    public void An_unknown_name_is_someone_new()
    {
        var match = SharePeople.Match([new ShareRequest(null, 10m, " Pessoa Exemplo ")], [Person("Outra Pessoa")], [])
            .Value.Single();

        match.Person.ShouldBeNull();
        match.NewName.ShouldBe("Pessoa Exemplo");
    }

    [Fact]
    public void The_same_person_twice_is_refused_however_they_are_named()
    {
        var existing = Person("Pessoa Exemplo");

        SharePeople.Match([new ShareRequest(existing.Id, 5m), new ShareRequest(null, 5m, "pessoa exemplo")], [existing], [])
            .Error.ShouldBe(ShareErrors.InvalidPerson);
        SharePeople.Match([new ShareRequest(null, 5m, "Pessoa Nova"), new ShareRequest(null, 5m, "PESSOA NOVA")], [], [])
            .Error.ShouldBe(ShareErrors.InvalidPerson);
    }

    [Fact]
    public void An_archived_person_picked_by_id_only_keeps_a_share_they_already_have()
    {
        var archived = Person("Pessoa Exemplo", archived: true);
        ShareRequest[] shares = [new(archived.Id, 5m)];

        SharePeople.Match(shares, [archived], []).Error.ShouldBe(ShareErrors.InvalidPerson);
        SharePeople.Match(shares, [archived], [archived.Id]).Value.Single().Person.ShouldBe(archived);
    }

    [Fact]
    public void An_id_that_is_not_a_person_is_refused() =>
        SharePeople.Match([new ShareRequest(Guid.NewGuid(), 5m)], [Person("Pessoa Exemplo")], [])
            .Error.ShouldBe(ShareErrors.InvalidPerson);
}
