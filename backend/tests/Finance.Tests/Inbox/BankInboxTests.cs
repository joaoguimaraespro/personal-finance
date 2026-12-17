using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Inbox;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class BankInboxTests
{
    private static readonly Guid Account = Guid.NewGuid();

    private static IncomingMovement Booked(string identity, decimal amount = 12.50m) =>
        new(new BankMovementDraft(identity, new DateOnly(2026, 12, 15), null, amount, "EUR", MovementDirection.Out,
            "COMPRA 1234 SUPERMERCADO EXEMPLO", null), IsBooked: true);

    private static IncomingMovement Pending(string identity) => Booked(identity) with { IsBooked = false };

    private static BankInbox.Admission Admit(IReadOnlySet<string> known, params IncomingMovement[] batch) =>
        BankInbox.Admit(Account, DataSource.Bank, batch, known);

    [Fact]
    public void New_booked_movements_enter_the_inbox_as_new_items()
    {
        var admission = Admit(new HashSet<string>(), Booked("a"), Booked("b"));

        admission.Result.ShouldBe(new InboxAddResult(Added: 2, Known: 0, Pending: 0, Invalid: 0));
        admission.Movements.Select(m => m.Identity).ShouldBe(["a", "b"]);
        admission.Movements.ShouldAllBe(m => m.AccountId == Account && m.Source == DataSource.Bank &&
                                             m.State == BankMovementState.New && m.TransactionId == null);
    }

    [Fact]
    public void Known_identities_add_nothing_whatever_their_state()
    {
        var admission = Admit(new HashSet<string> { "confirmed", "ignored", "linked", "new" },
            Booked("confirmed"), Booked("ignored"), Booked("linked"), Booked("new"), Booked("fresh"));

        admission.Result.ShouldBe(new InboxAddResult(Added: 1, Known: 4, Pending: 0, Invalid: 0));
        admission.Movements.ShouldHaveSingleItem().Identity.ShouldBe("fresh");
    }

    [Fact]
    public void Identities_are_compared_trimmed() =>
        Admit(new HashSet<string> { "a" }, Booked("  a ")).Result.Known.ShouldBe(1);

    [Fact]
    public void The_same_identity_twice_in_one_batch_is_added_once()
    {
        var admission = Admit(new HashSet<string>(), Booked("a"), Booked("a"));

        admission.Result.ShouldBe(new InboxAddResult(Added: 1, Known: 1, Pending: 0, Invalid: 0));
        admission.Movements.ShouldHaveSingleItem();
    }

    [Fact]
    public void Pending_movements_are_rejected()
    {
        var admission = Admit(new HashSet<string>(), Pending("p"), Booked("b"));

        admission.Result.ShouldBe(new InboxAddResult(Added: 1, Known: 0, Pending: 1, Invalid: 0));
        admission.Movements.ShouldHaveSingleItem().Identity.ShouldBe("b");
    }

    [Fact]
    public void Invalid_movements_are_counted_and_left_out()
    {
        var admission = Admit(new HashSet<string>(), Booked("zero", amount: 0m), Booked(" "), Booked("ok"));

        admission.Result.ShouldBe(new InboxAddResult(Added: 1, Known: 0, Pending: 0, Invalid: 2));
        admission.Movements.ShouldHaveSingleItem().Identity.ShouldBe("ok");
    }

    [Fact]
    public void A_file_batch_keeps_its_source() =>
        BankInbox.Admit(Account, DataSource.BankFile, [Booked("a")], new HashSet<string>())
            .Movements.ShouldHaveSingleItem().Source.ShouldBe(DataSource.BankFile);
}
