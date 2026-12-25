using Finance.Domain.Accounts;

namespace Finance.Tests.Accounts;

public sealed class TemporaryPersonTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);

    [Fact]
    public void A_temporary_person_starts_owing_nothing()
    {
        var person = Account.CreateTemporaryPerson("  Pessoa Exemplo ", "EUR", Today);

        person.Name.ShouldBe("Pessoa Exemplo");
        person.Kind.ShouldBe(AccountKind.Person);
        person.Currency.ShouldBe("EUR");
        person.OpeningBalance.ShouldBe(0m);
        person.OpeningBalanceOn.ShouldBe(Today);
        person.IsTemporary.ShouldBeTrue();
        person.ArchivedAtUtc.ShouldBeNull();
    }

    [Theory]
    [InlineData(AccountKind.Person)]
    [InlineData(AccountKind.Bank)]
    [InlineData(AccountKind.Savings)]
    public void An_account_created_the_usual_way_is_permanent(AccountKind kind) =>
        Account.Create("Exemplo", kind, "EUR", 0m, Today).IsTemporary.ShouldBeFalse();

    [Fact]
    public void Keeping_a_temporary_person_makes_them_permanent()
    {
        var person = Account.CreateTemporaryPerson("Pessoa Exemplo", "EUR", Today);

        person.Keep();

        person.IsTemporary.ShouldBeFalse();
        person.IsPerson.ShouldBeTrue();
    }

    [Fact]
    public void Editing_a_temporary_person_leaves_them_temporary()
    {
        var person = Account.CreateTemporaryPerson("Pessoa Exemplo", "EUR", Today);

        person.Update("Outra Pessoa", 0m, Today, null, null);

        person.IsTemporary.ShouldBeTrue();
    }
}
