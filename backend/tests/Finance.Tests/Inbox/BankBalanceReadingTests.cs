using Finance.Domain.Accounts;

namespace Finance.Tests.Inbox;

public sealed class BankBalanceReadingTests
{
    private static readonly DateOnly Day = new(2026, 12, 25);
    private static readonly DateTimeOffset Morning = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    private static Account NewAccount() =>
        Account.Create("Conta exemplo", AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));

    private static BankBalanceReading Read(Account account, decimal amount, string type = "CLBD") =>
        BankBalanceReading.Create(account, new BankBalanceDraft(amount, "EUR", Day, type), Morning).Value;

    [Fact]
    public void A_reading_keeps_what_the_bank_reported()
    {
        var account = NewAccount();

        var reading = Read(account, 1250.00m);

        reading.AccountId.ShouldBe(account.Id);
        reading.On.ShouldBe(Day);
        reading.Amount.ShouldBe(1250.00m);
        reading.Currency.ShouldBe("EUR");
        reading.Type.ShouldBe("CLBD");
        reading.ReadAtUtc.ShouldBe(Morning);
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(0)]
    public void The_amount_keeps_the_sign_the_bank_reports(int amount) =>
        Read(NewAccount(), amount).Amount.ShouldBe(amount);

    [Fact]
    public void A_later_reading_of_the_same_day_replaces_the_earlier_one()
    {
        var account = NewAccount();
        var reading = Read(account, 1250.00m, "ITBD");

        var replaced = reading.Replace(account, new BankBalanceDraft(1190.50m, "EUR", Day, "CLBD"), Morning.AddHours(6));

        replaced.IsSuccess.ShouldBeTrue();
        reading.Amount.ShouldBe(1190.50m);
        reading.Type.ShouldBe("CLBD");
        reading.ReadAtUtc.ShouldBe(Morning.AddHours(6));
    }

    [Fact]
    public void A_reading_in_another_currency_than_the_account_is_refused()
    {
        var account = NewAccount();
        var foreign = new BankBalanceDraft(900m, "USD", Day, "CLBD");
        var reading = Read(account, 1250.00m);

        BankBalanceReading.Create(account, foreign, Morning).Error.ShouldBe(BankBalanceErrors.OtherCurrency);
        reading.Replace(account, foreign, Morning.AddHours(1)).Error.ShouldBe(BankBalanceErrors.OtherCurrency);
        reading.Amount.ShouldBe(1250.00m);
    }
}
