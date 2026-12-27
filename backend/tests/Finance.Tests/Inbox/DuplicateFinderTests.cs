using Finance.Application.Inbox;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class DuplicateFinderTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly DateOnly Booked = new(2026, 12, 15);
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static BankMovement Movement(decimal amount = 12.50m, MovementDirection direction = MovementDirection.Out,
        DateOnly? booked = null, string identity = "e-1") =>
        BankMovement.Create(Account, DataSource.Bank, new BankMovementDraft(identity, booked ?? Booked, null, amount,
            "EUR", direction, "COMPRA LOJA EXEMPLO", null)).Value;

    private static LedgerCandidate Typed(int dayOffset = 0, decimal amount = 12.50m,
        MovementDirection direction = MovementDirection.Out, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), Booked.AddDays(dayOffset), amount, direction);

    [Fact]
    public void Exactly_one_candidate_links_the_movement_automatically()
    {
        var typed = Typed(dayOffset: -2);
        var m = Movement();

        var linked = DuplicateFinder.Resolve([m], [typed], Now);

        linked.ShouldBe(1);
        m.State.ShouldBe(BankMovementState.Linked);
        m.LinkedAutomatically.ShouldBeTrue();
        m.TransactionId.ShouldBe(typed.TransactionId);
        m.DuplicateCandidates.ShouldBeEmpty();
    }

    [Fact]
    public void Two_candidates_leave_the_movement_new_with_both_listed_closest_first()
    {
        var far = Typed(dayOffset: 3);
        var near = Typed(dayOffset: -1);
        var m = Movement();

        DuplicateFinder.Resolve([m], [far, near], Now).ShouldBe(0);

        m.State.ShouldBe(BankMovementState.New);
        m.IsFlagged.ShouldBeTrue();
        m.DuplicateCandidates.ShouldBe([near.TransactionId, far.TransactionId]);
    }

    [Fact]
    public void Equally_close_candidates_list_the_older_first()
    {
        var later = Typed(dayOffset: 2);
        var earlier = Typed(dayOffset: -2);

        DuplicateFinder.Find(Movement(), [later, earlier]).ShouldBe([earlier.TransactionId, later.TransactionId]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(-4)]
    public void Four_days_apart_is_no_candidate(int dayOffset) =>
        DuplicateFinder.Find(Movement(), [Typed(dayOffset)]).ShouldBeEmpty();

    [Theory]
    [InlineData(3)]
    [InlineData(-3)]
    public void Three_days_apart_is_a_candidate(int dayOffset) =>
        DuplicateFinder.Find(Movement(), [Typed(dayOffset)]).ShouldHaveSingleItem();

    [Fact]
    public void Another_amount_or_direction_is_no_candidate() =>
        DuplicateFinder.Find(Movement(), [Typed(amount: 12.51m), Typed(direction: MovementDirection.In)])
            .ShouldBeEmpty();

    [Fact]
    public void A_transaction_linked_earlier_in_the_batch_is_not_linked_twice()
    {
        var typed = Typed();
        var first = Movement(identity: "e-1");
        var second = Movement(identity: "e-2");

        DuplicateFinder.Resolve([first, second], [typed], Now).ShouldBe(1);

        first.State.ShouldBe(BankMovementState.Linked);
        second.State.ShouldBe(BankMovementState.New);
        second.DuplicateCandidates.ShouldBeEmpty();
    }

    [Fact]
    public void A_first_sync_over_typed_months_puts_only_the_missing_ones_in_the_inbox()
    {
        var typedJan = Typed(dayOffset: -30, amount: 20m);
        var typedFeb = Typed(dayOffset: -1, amount: 30m);
        var jan = Movement(20m, booked: Booked.AddDays(-29), identity: "jan");
        var feb = Movement(30m, identity: "feb");
        var missing = Movement(45m, booked: Booked.AddDays(-10), identity: "missing");

        DuplicateFinder.Resolve([jan, feb, missing], [typedJan, typedFeb], Now).ShouldBe(2);

        jan.TransactionId.ShouldBe(typedJan.TransactionId);
        feb.TransactionId.ShouldBe(typedFeb.TransactionId);
        missing.State.ShouldBe(BankMovementState.New);
        missing.IsFlagged.ShouldBeFalse();
    }

    [Theory]
    [InlineData(TransactionType.Expense, false, MovementDirection.Out)]
    [InlineData(TransactionType.Expense, true, MovementDirection.In)]
    [InlineData(TransactionType.Income, false, MovementDirection.In)]
    [InlineData(TransactionType.Transfer, false, MovementDirection.Out)]
    [InlineData(TransactionType.InvestmentSale, false, MovementDirection.In)]
    public void Direction_on_the_paying_account_follows_the_balance(TransactionType type, bool isRefund,
        MovementDirection expected) =>
        DuplicateFinder.DirectionOn(Account, Account, Other, type, isRefund, fromOutside: false).ShouldBe(expected);

    [Theory]
    [InlineData(TransactionType.Transfer, MovementDirection.In)]
    [InlineData(TransactionType.Savings, MovementDirection.In)]
    [InlineData(TransactionType.InvestmentSale, MovementDirection.Out)]
    public void Direction_on_the_counter_account_is_the_other_way(TransactionType type, MovementDirection expected) =>
        DuplicateFinder.DirectionOn(Account, Other, Account, type, isRefund: false, fromOutside: false)
            .ShouldBe(expected);

    [Fact]
    public void Savings_kept_in_the_same_account_moves_no_money() =>
        DuplicateFinder.DirectionOn(Account, Account, null, TransactionType.Savings, isRefund: false, fromOutside: false)
            .ShouldBeNull();

    [Fact]
    public void Flagging_with_fewer_than_two_candidates_is_no_flag()
    {
        var m = Movement();
        m.FlagDuplicates([Guid.NewGuid()]);

        m.IsFlagged.ShouldBeFalse();
    }

    [Fact]
    public void Unmatched_keeps_the_movements_no_transaction_accounts_for_and_uses_each_transaction_once()
    {
        var first = Movement(identity: "e-1");
        var second = Movement(identity: "e-2", booked: Booked.AddDays(1));
        var other = Movement(amount: 30m, identity: "e-3");

        var unmatched = DuplicateFinder.Unmatched([second, first, other], [Typed(dayOffset: -1)]);

        unmatched.ShouldBe([other, second]);
    }
}
