using Finance.Application.Accounts;
using Finance.Domain.Accounts;
using Finance.Domain.Loans;
using Finance.Domain.Transactions;

namespace Finance.Tests.Accounts;

public sealed class AccountBalancesReadingTests
{
    private static readonly DateOnly Opened = new(2026, 1, 1);
    private static readonly DateOnly ReadOn = new(2026, 12, 25);

    private readonly Account _account = Account.Create("Conta exemplo", AccountKind.Bank, "EUR", 1000m, Opened);

    private static BankBalanceReading Reading(Account account, decimal amount, DateOnly on) =>
        BankBalanceReading.Create(account, new BankBalanceDraft(amount, account.Currency, on, "CLBD"),
            new DateTimeOffset(on, new TimeOnly(8, 0), TimeSpan.Zero)).Value;

    private LedgerSum Entry(TransactionType type, decimal amount, DateOnly on) =>
        new(_account.Id, null, type, false, false, on, amount, amount);

    private decimal BalanceOn(DateOnly day, IReadOnlyList<LedgerSum> sums, params BankBalanceReading[] readings) =>
        AccountBalances.On(_account, day, sums, readings, null);

    [Fact]
    public void Without_a_reading_the_balance_is_the_sum_of_the_movements() =>
        BalanceOn(ReadOn, [Entry(TransactionType.Expense, 20m, ReadOn), Entry(TransactionType.Income, 200m, Opened)])
            .ShouldBe(1180m);

    [Fact]
    public void A_later_expense_comes_off_the_reading()
    {
        var after = ReadOn.AddDays(1);
        LedgerSum[] sums = [Entry(TransactionType.Income, 180m, Opened), Entry(TransactionType.Expense, 20m, after)];

        BalanceOn(after, sums, Reading(_account, 1250m, ReadOn)).ShouldBe(1230m);
    }

    [Fact]
    public void Movements_on_the_day_of_the_reading_are_already_in_it() =>
        BalanceOn(ReadOn, [Entry(TransactionType.Expense, 20m, ReadOn)], Reading(_account, 1250m, ReadOn))
            .ShouldBe(1250m);

    [Fact]
    public void Money_arriving_from_another_account_after_the_reading_counts()
    {
        var after = ReadOn.AddDays(1);
        var transfer = new LedgerSum(Guid.NewGuid(), _account.Id, TransactionType.Transfer, false, false, after, 75m, 75m);

        BalanceOn(after, [transfer], Reading(_account, 1250m, ReadOn)).ShouldBe(1325m);
    }

    [Fact]
    public void A_day_before_the_first_reading_uses_the_ledger() =>
        BalanceOn(ReadOn.AddDays(-1), [Entry(TransactionType.Income, 180m, Opened)], Reading(_account, 1250m, ReadOn))
            .ShouldBe(1180m);

    [Fact]
    public void Each_day_uses_the_latest_reading_on_or_before_it()
    {
        BankBalanceReading[] readings =
            [Reading(_account, 1250m, ReadOn), Reading(_account, 900m, ReadOn.AddDays(-10))];
        LedgerSum[] sums = [Entry(TransactionType.Expense, 20m, ReadOn.AddDays(-5))];

        BalanceOn(ReadOn.AddDays(-10), sums, readings).ShouldBe(900m);
        BalanceOn(ReadOn.AddDays(-1), sums, readings).ShouldBe(880m);
        BalanceOn(ReadOn, sums, readings).ShouldBe(1250m);
    }

    [Fact]
    public void A_reading_of_another_account_changes_nothing()
    {
        var other = Account.Create("Outra conta", AccountKind.Bank, "EUR", 0m, Opened);

        BalanceOn(ReadOn, [], Reading(other, 5m, ReadOn)).ShouldBe(1000m);
    }

    [Fact]
    public void A_card_owing_money_keeps_the_sign_of_the_bank() =>
        BalanceOn(ReadOn, [], Reading(_account, -300m, ReadOn)).ShouldBe(-300m);

    [Fact]
    public void A_foreign_account_adds_later_movements_in_its_own_currency()
    {
        var dollars = Account.Create("Conta em dólares", AccountKind.Bank, "USD", 0m, Opened);
        var after = ReadOn.AddDays(1);
        var expense = new LedgerSum(dollars.Id, null, TransactionType.Expense, false, false, after, 9m, 10m);

        AccountBalances.On(dollars, after, [expense], [Reading(dollars, 500m, ReadOn)], null).ShouldBe(490m);
    }

    [Fact]
    public void A_loan_with_terms_keeps_its_schedule()
    {
        var first = new DateOnly(2026, 1, 5);
        var account = Account.Create("Crédito exemplo", AccountKind.Loan, "EUR", 0m, Opened);
        var loan = Loan.Create(account,
            new LoanTermsDraft(24_000m, first, 24, LoanRateType.Fixed, null, null, null)).Value;
        loan.SetRate(first, 0m, null).ShouldBeNull();

        AccountBalances.On(account, ReadOn, [], [Reading(account, -1m, ReadOn)], loan).ShouldBe(-12_000m);
    }
}
