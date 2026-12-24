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

    private static IncomingMovement FileRow(string identity, string description, int day = 15, decimal amount = 2.40m,
        MovementDirection direction = MovementDirection.Out, string currency = "EUR") =>
        new(new BankMovementDraft(identity, new DateOnly(2026, 12, day), null, amount, currency, direction,
            description, null), IsBooked: true);

    private static BankMovement Synced(string identity, string description) =>
        BankMovement.Create(Account, DataSource.Bank, FileRow(identity, description).Draft).Value;

    private static BankInbox.Admission AdmitFile(IReadOnlyList<BankMovement> synced, params IncomingMovement[] rows) =>
        BankInbox.Admit(Account, DataSource.BankFile, rows, new HashSet<string>(), synced);

    [Fact]
    public void A_file_row_for_a_synced_movement_is_known_even_when_the_bank_words_it_differently()
    {
        var admission = AdmitFile([Synced("ref:1", "COMPRA 4521 CAFE EXEMPLO")], FileRow("h:1", "Cafe Exemplo Lisboa"));

        admission.Result.ShouldBe(new InboxAddResult(Added: 0, Known: 1, Pending: 0, Invalid: 0));
        admission.Outcomes.ShouldBe([InboxAdmission.Known]);
    }

    [Fact]
    public void Each_synced_movement_covers_only_one_identical_file_row()
    {
        var admission = AdmitFile([Synced("ref:1", "Cafe Exemplo")],
            FileRow("h:1", "Cafe Exemplo"), FileRow("h:2", "Cafe Exemplo"));

        admission.Outcomes.ShouldBe([InboxAdmission.Known, InboxAdmission.New]);
    }

    [Fact]
    public void A_synced_movement_covers_the_row_of_the_same_merchant_first()
    {
        var admission = AdmitFile([Synced("ref:1", "COMPRA 4521 CAFE EXEMPLO")],
            FileRow("h:1", "Padaria Exemplo"), FileRow("h:2", "Cafe Exemplo"));

        admission.Movements.ShouldHaveSingleItem().Identity.ShouldBe("h:1");
    }

    [Fact]
    public void Another_day_amount_direction_or_currency_is_another_movement()
    {
        var admission = AdmitFile([Synced("ref:1", "Cafe Exemplo")],
            FileRow("h:1", "Cafe Exemplo", day: 16),
            FileRow("h:2", "Cafe Exemplo", amount: 2.41m),
            FileRow("h:3", "Cafe Exemplo", direction: MovementDirection.In),
            FileRow("h:4", "Cafe Exemplo", currency: "USD"));

        admission.Result.Added.ShouldBe(4);
    }
}
