using Finance.Domain.Inbox;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class BankMovementTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static BankMovementDraft Draft(decimal amount = 12.50m, string currency = "EUR",
        MovementDirection direction = MovementDirection.Out, string? description = "COMPRA 1234 SUPERMERCADO EXEMPLO",
        string? counterparty = null, string identity = "entry-001") =>
        new(identity, new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 14), amount, currency, direction,
            description, counterparty);

    private static BankMovement New() => BankMovement.Create(Account, DataSource.Bank, Draft()).Value;

    [Fact]
    public void Create_keeps_the_bank_values_and_starts_new()
    {
        var m = BankMovement.Create(Account, DataSource.BankFile, Draft(direction: MovementDirection.In)).Value;

        m.AccountId.ShouldBe(Account);
        m.Source.ShouldBe(DataSource.BankFile);
        m.Identity.ShouldBe("entry-001");
        m.BookedOn.ShouldBe(new DateOnly(2026, 12, 15));
        m.ValueOn.ShouldBe(new DateOnly(2026, 12, 14));
        m.Amount.ShouldBe(12.50m);
        m.Currency.ShouldBe("EUR");
        m.Direction.ShouldBe(MovementDirection.In);
        m.State.ShouldBe(BankMovementState.New);
        m.TransactionId.ShouldBeNull();
        m.LinkedAutomatically.ShouldBeFalse();
        m.MerchantKey.ShouldBe(MerchantKey.From(null, "Supermercado Exemplo"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-12.50)]
    public void Amount_must_be_positive(decimal amount) =>
        BankMovement.Create(Account, DataSource.Bank, Draft(amount)).Error
            .ShouldBe(BankMovementErrors.AmountMustBePositive);

    [Fact]
    public void Currency_must_be_an_iso_code() =>
        BankMovement.Create(Account, DataSource.Bank, Draft(currency: "eur")).Error
            .ShouldBe(BankMovementErrors.InvalidCurrency);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Identity_is_required(string identity) =>
        BankMovement.Create(Account, DataSource.Bank, Draft(identity: identity)).Error
            .ShouldBe(BankMovementErrors.IdentityRequired);

    [Theory]
    [InlineData(DataSource.Manual)]
    [InlineData(DataSource.Csv)]
    public void Only_bank_sources_are_accepted(DataSource source) =>
        BankMovement.Create(Account, source, Draft()).Error.ShouldBe(BankMovementErrors.InvalidSource);

    [Fact]
    public void Description_and_counterparty_are_sanitised_and_capped_at_300()
    {
        var m = BankMovement.Create(Account, DataSource.Bank,
            Draft(description: "  Loja\u0000  Exemplo\r\n\t" + new string('x', 400),
                counterparty: "  Loja \u0007Exemplo  ")).Value;

        m.Description!.Length.ShouldBe(BankMovement.MaxTextLength);
        m.Description.ShouldStartWith("Loja Exemplo xxx");
        m.Description.ShouldNotContain('\u0000');
        m.Counterparty.ShouldBe("Loja Exemplo");
    }

    [Fact]
    public void Blank_description_is_null()
    {
        var m = BankMovement.Create(Account, DataSource.Bank, Draft(description: " \t ")).Value;

        m.Description.ShouldBeNull();
        m.MerchantKey.ShouldBeNull();
    }

    [Fact]
    public void Confirm_records_the_transaction()
    {
        var m = New();
        var tx = Guid.NewGuid();

        m.Confirm(tx, Now).IsSuccess.ShouldBeTrue();

        m.State.ShouldBe(BankMovementState.Confirmed);
        m.TransactionId.ShouldBe(tx);
        m.DecidedAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void Link_points_at_an_existing_transaction()
    {
        var m = New();
        var tx = Guid.NewGuid();

        m.Link(tx, automatically: true, Now).IsSuccess.ShouldBeTrue();

        m.State.ShouldBe(BankMovementState.Linked);
        m.TransactionId.ShouldBe(tx);
        m.LinkedAutomatically.ShouldBeTrue();
    }

    [Fact]
    public void Ignore_then_restore_returns_to_new()
    {
        var m = New();

        m.Ignore(Now).IsSuccess.ShouldBeTrue();
        m.State.ShouldBe(BankMovementState.Ignored);

        m.Restore().IsSuccess.ShouldBeTrue();
        m.State.ShouldBe(BankMovementState.New);
        m.DecidedAtUtc.ShouldBeNull();
    }

    [Fact]
    public void Ignored_movement_cannot_be_confirmed_or_linked_before_restore()
    {
        var m = New();
        m.Ignore(Now);

        m.Confirm(Guid.NewGuid(), Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Link(Guid.NewGuid(), automatically: false, Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Ignore(Now).Error.ShouldBe(BankMovementErrors.NotNew);
    }

    [Fact]
    public void Confirmed_is_final()
    {
        var m = New();
        var tx = Guid.NewGuid();
        m.Confirm(tx, Now);

        m.Confirm(Guid.NewGuid(), Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Link(Guid.NewGuid(), automatically: false, Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Ignore(Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Restore().Error.ShouldBe(BankMovementErrors.NotIgnored);
        m.Unlink().Error.ShouldBe(BankMovementErrors.NotLinkedAutomatically);

        m.State.ShouldBe(BankMovementState.Confirmed);
        m.TransactionId.ShouldBe(tx);
    }

    [Fact]
    public void Linked_by_the_owner_is_final()
    {
        var m = New();
        var tx = Guid.NewGuid();
        m.Link(tx, automatically: false, Now);

        m.Confirm(Guid.NewGuid(), Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Ignore(Now).Error.ShouldBe(BankMovementErrors.NotNew);
        m.Restore().Error.ShouldBe(BankMovementErrors.NotIgnored);
        m.Unlink().Error.ShouldBe(BankMovementErrors.NotLinkedAutomatically);

        m.State.ShouldBe(BankMovementState.Linked);
        m.TransactionId.ShouldBe(tx);
    }

    [Fact]
    public void Unlink_sends_an_automatic_link_back_to_new()
    {
        var m = New();
        m.Link(Guid.NewGuid(), automatically: true, Now);

        m.Unlink().IsSuccess.ShouldBeTrue();

        m.State.ShouldBe(BankMovementState.New);
        m.TransactionId.ShouldBeNull();
        m.LinkedAutomatically.ShouldBeFalse();
        m.DecidedAtUtc.ShouldBeNull();
    }

    [Fact]
    public void Restore_needs_an_ignored_movement() =>
        New().Restore().Error.ShouldBe(BankMovementErrors.NotIgnored);

    [Fact]
    public void Decided_errors_are_conflicts() =>
        BankMovementErrors.NotNew.Type.ShouldBe(ErrorType.Conflict);
}
