using Finance.Application.Sharing;
using Finance.Domain.Accounts;

namespace Finance.Tests.Sharing;

public sealed class TemporaryPeopleTests
{
    private static readonly DateOnly Today = new(2026, 12, 25);
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Earlier = Now.AddDays(-3);

    private static Account Temporary(bool archived = false)
    {
        var person = Account.CreateTemporaryPerson("Pessoa Exemplo", "EUR", Today);
        if (archived)
        {
            person.Archive(Earlier);
        }

        return person;
    }

    [Fact]
    public void A_settled_temporary_person_is_archived()
    {
        var person = Temporary();

        TemporaryPeople.Apply(person, 0m, Now);

        person.ArchivedAtUtc.ShouldBe(Now);
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(-10)]
    public void A_temporary_person_with_something_owed_either_way_stays(double balance)
    {
        var person = Temporary();

        TemporaryPeople.Apply(person, (decimal)balance, Now);

        person.ArchivedAtUtc.ShouldBeNull();
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-10)]
    public void An_archived_temporary_person_comes_back_when_something_is_owed_again(double balance)
    {
        var person = Temporary(archived: true);

        TemporaryPeople.Apply(person, (decimal)balance, Now);

        person.ArchivedAtUtc.ShouldBeNull();
    }

    [Fact]
    public void An_archived_person_still_at_zero_keeps_the_day_they_were_archived()
    {
        var person = Temporary(archived: true);

        TemporaryPeople.Apply(person, 0m, Now);

        person.ArchivedAtUtc.ShouldBe(Earlier);
    }

    [Fact]
    public void A_permanent_person_is_never_archived_or_restored()
    {
        var active = Account.Create("Pessoa Exemplo", AccountKind.Person, "EUR", 0m, Today);
        var archived = Account.Create("Outra Pessoa", AccountKind.Person, "EUR", 0m, Today);
        archived.Archive(Earlier);

        TemporaryPeople.Apply(active, 0m, Now);
        TemporaryPeople.Apply(archived, 10m, Now);

        active.ArchivedAtUtc.ShouldBeNull();
        archived.ArchivedAtUtc.ShouldBe(Earlier);
    }

    [Fact]
    public void A_person_the_owner_keeps_stays_at_zero()
    {
        var person = Temporary();
        person.Keep();

        TemporaryPeople.Apply(person, 0m, Now);

        person.ArchivedAtUtc.ShouldBeNull();
    }
}
