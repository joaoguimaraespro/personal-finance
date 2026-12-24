using Finance.Application.Inbox;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class TransferLegsTests
{
    private static readonly Guid Current = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly DateOnly Booked = new(2026, 11, 26);

    private static BankMovement Movement(Guid account, MovementDirection direction, Guid? transferWith = null,
        int dayOffset = 0, decimal amount = 200m, string currency = "EUR")
    {
        var m = BankMovement.Create(account, DataSource.Bank, new BankMovementDraft(Guid.NewGuid().ToString(),
            Booked.AddDays(dayOffset), null, amount, currency, direction, "TRF EXEMPLO", null)).Value;
        if (transferWith is { } other)
        {
            m.Suggest(new InboxSuggestion(TransactionType.Transfer, null, other, SuggestionSource.None));
        }

        return m;
    }

    private static BankMovement Outgoing() => Movement(Current, MovementDirection.Out, Savings);

    [Fact]
    public void The_other_leg_is_the_opposite_movement_on_the_other_account()
    {
        var incoming = Movement(Savings, MovementDirection.In, Current);

        TransferLegs.Find(Outgoing(), Savings, [incoming]).ShouldBe(incoming);
    }

    [Fact]
    public void Another_amount_currency_direction_account_or_a_day_out_of_the_window_is_no_leg() =>
        TransferLegs.Find(Outgoing(), Savings,
        [
            Movement(Savings, MovementDirection.In, Current, amount: 200.01m),
            Movement(Savings, MovementDirection.In, Current, currency: "USD"),
            Movement(Savings, MovementDirection.Out, Current),
            Movement(Guid.NewGuid(), MovementDirection.In, Current),
            Movement(Savings, MovementDirection.In, Current, dayOffset: 4),
        ]).ShouldBeNull();

    [Fact]
    public void A_decided_movement_is_no_leg()
    {
        var ignored = Movement(Savings, MovementDirection.In, Current);
        ignored.Ignore(DateTimeOffset.UnixEpoch);

        TransferLegs.Find(Outgoing(), Savings, [ignored]).ShouldBeNull();
    }

    [Fact]
    public void The_closest_leg_that_names_this_account_wins_over_a_plain_one()
    {
        var plain = Movement(Savings, MovementDirection.In);
        var far = Movement(Savings, MovementDirection.In, Current, dayOffset: 2);
        var near = Movement(Savings, MovementDirection.In, Current, dayOffset: 1);

        TransferLegs.Find(Outgoing(), Savings, [plain, far, near]).ShouldBe(near);
    }

    [Fact]
    public void A_plain_movement_is_the_leg_only_when_no_other_could_be()
    {
        var one = Movement(Savings, MovementDirection.In);
        var two = Movement(Savings, MovementDirection.In, dayOffset: 1);

        TransferLegs.Find(Outgoing(), Savings, [one]).ShouldBe(one);
        TransferLegs.Find(Outgoing(), Savings, [one, two]).ShouldBeNull();
    }

    [Fact]
    public void A_leg_synced_before_the_other_account_was_mapped_becomes_a_transfer()
    {
        var earlier = Movement(Current, MovementDirection.Out);
        var added = Movement(Savings, MovementDirection.In, Current);

        TransferLegs.SuggestOtherSide([added], [earlier]);

        earlier.SuggestedType.ShouldBe(TransactionType.Transfer);
        earlier.SuggestedCounterAccountId.ShouldBe(Savings);
        earlier.HasSuggestion.ShouldBeTrue();
    }

    [Fact]
    public void Each_waiting_leg_pairs_with_one_added_movement()
    {
        var first = Movement(Current, MovementDirection.Out, Savings);
        var second = Movement(Current, MovementDirection.Out, dayOffset: 1);
        BankMovement[] added =
        [
            Movement(Savings, MovementDirection.In, Current),
            Movement(Savings, MovementDirection.In, Current, dayOffset: 1),
        ];

        TransferLegs.SuggestOtherSide(added, [first, second]);

        second.SuggestedCounterAccountId.ShouldBe(Savings);
    }
}
