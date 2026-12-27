using Finance.Application.Accounts;
using Finance.Application.Inbox;
using Finance.Domain.Accounts;
using Finance.Domain.Transactions;
using SharedKernel;
using LedgerTransaction = Finance.Domain.Transactions.Transaction;

namespace Finance.Tests.Transactions;

public sealed class BalanceAdjustmentTests
{
    private static readonly DateOnly Day = new(2026, 12, 25);
    private readonly Account _account =
        Account.Create("Conta exemplo", AccountKind.Bank, "EUR", 1000m, new DateOnly(2026, 1, 1));

    private LedgerTransaction Adjust(decimal difference) =>
        LedgerTransaction.CreateBalanceAdjustment(
            new BalanceAdjustmentDraft(_account.Id, Day, difference, "EUR"), DataSource.Manual).Value;

    private static LedgerSum SumOf(LedgerTransaction t) => new(t.AccountId, t.CounterAccountId, t.Type, t.IsRefund,
        t.FromOutside, t.OccurredOn, t.BaseAmount, t.OriginalAmount, t.RaisesBalance);

    [Theory]
    [InlineData(30, 1030)]
    [InlineData(-30, 970)]
    public void An_adjustment_moves_the_balance_by_its_signed_difference(int difference, int expected) =>
        AccountBalances.On(_account, Day, [SumOf(Adjust(difference))], [], null).ShouldBe(expected);

    [Theory]
    [InlineData(30, true)]
    [InlineData(-30, false)]
    public void The_amount_stays_positive_and_the_direction_is_apart(int difference, bool raises)
    {
        var adjustment = Adjust(difference);

        adjustment.Type.ShouldBe(TransactionType.BalanceAdjustment);
        adjustment.OccurredOn.ShouldBe(Day);
        adjustment.OriginalAmount.ShouldBe(30m);
        adjustment.BaseAmount.ShouldBe(30m);
        adjustment.RaisesBalance.ShouldBe(raises);
        adjustment.CategoryId.ShouldBeNull();
        TransactionTypes.FlowOf(adjustment.Type).ShouldBe(TransactionFlow.Movement);
    }

    [Fact]
    public void Nothing_to_adjust_is_refused() =>
        LedgerTransaction.CreateBalanceAdjustment(new BalanceAdjustmentDraft(_account.Id, Day, 0m, "EUR"),
            DataSource.Manual).Error.ShouldBe(TransactionErrors.AmountMustBePositive);

    [Fact]
    public void A_foreign_adjustment_needs_a_rate_and_converts_with_it()
    {
        var draft = new BalanceAdjustmentDraft(_account.Id, Day, -10m, "USD");

        LedgerTransaction.CreateBalanceAdjustment(draft, DataSource.Manual).Error
            .ShouldBe(TransactionErrors.FxRateRequired);
        var converted = LedgerTransaction.CreateBalanceAdjustment(draft with { FxRate = 0.9m }, DataSource.Manual).Value;
        converted.OriginalAmount.ShouldBe(10m);
        converted.BaseAmount.ShouldBe(9m);
    }

    [Fact]
    public void An_ordinary_entry_cannot_be_or_become_an_adjustment()
    {
        var typed = new TransactionDraft(TransactionType.BalanceAdjustment, Day, 30m, "EUR", _account.Id);
        var expense = new TransactionDraft(TransactionType.Expense, Day, 30m, "EUR", _account.Id, Guid.NewGuid());

        LedgerTransaction.Create(typed, DataSource.Manual).Error.ShouldBe(TransactionErrors.AdjustmentByHand);
        LedgerTransaction.Create(expense, DataSource.Manual).Value.Update(typed).Error
            .ShouldBe(TransactionErrors.AdjustmentByHand);
    }

    [Fact]
    public void An_adjustment_is_deleted_not_edited()
    {
        var adjustment = Adjust(30m);
        var expense = new TransactionDraft(TransactionType.Expense, Day, 5m, "EUR", _account.Id, Guid.NewGuid());

        adjustment.Update(expense).Error.ShouldBe(TransactionErrors.AdjustmentByHand);

        adjustment.Type.ShouldBe(TransactionType.BalanceAdjustment);
        adjustment.OriginalAmount.ShouldBe(30m);
    }

    [Fact]
    public void An_adjustment_is_never_the_duplicate_of_a_bank_movement() =>
        DuplicateFinder.DirectionOn(_account.Id, _account.Id, null, TransactionType.BalanceAdjustment, false, false)
            .ShouldBeNull();
}
