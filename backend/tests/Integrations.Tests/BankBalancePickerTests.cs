using Integrations.Application.Banks;

namespace Integrations.Tests;

public sealed class BankBalancePickerTests
{
    private static readonly DateOnly Day = new(2026, 12, 25);

    private static BankBalance Balance(string type, decimal amount = 100m, string currency = "EUR") =>
        new(amount, currency, type, Day);

    [Fact]
    public void The_closing_booked_balance_wins_whatever_the_order()
    {
        var closing = Balance("CLBD", 1250m);

        BankBalancePicker.Pick([Balance("OTHR"), Balance("ITBD"), closing], "EUR").ShouldBe(closing);
    }

    [Fact]
    public void Without_a_closing_balance_the_interim_booked_one_is_used()
    {
        var interim = Balance("ITBD", 1240m);

        BankBalancePicker.Pick([Balance("ITAV"), Balance("OTHR"), interim], "EUR").ShouldBe(interim);
    }

    [Fact]
    public void Without_a_booked_type_the_first_in_the_account_currency_is_used()
    {
        var first = Balance("OTHR", 10m);

        BankBalancePicker.Pick([Balance("OTHR", 5m, "USD"), first, Balance("VALU", 20m)], "EUR").ShouldBe(first);
    }

    [Theory]
    [InlineData("XPCD")]
    [InlineData("CLAV")]
    [InlineData("ITAV")]
    [InlineData("OPAV")]
    [InlineData("FWAV")]
    [InlineData("itav")]
    public void Expected_and_available_balances_are_never_used(string type)
    {
        var other = Balance("OTHR");

        BankBalancePicker.Pick([Balance(type)], "EUR").ShouldBeNull();
        BankBalancePicker.Pick([Balance(type), other], "EUR").ShouldBe(other);
    }

    [Fact]
    public void A_booked_balance_in_another_currency_is_ignored() =>
        BankBalancePicker.Pick([Balance("CLBD", currency: "USD")], "EUR").ShouldBeNull();

    [Fact]
    public void No_balances_give_no_reading() => BankBalancePicker.Pick([], "EUR").ShouldBeNull();
}
