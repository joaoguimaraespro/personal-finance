using Finance.Application.Inbox;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Tests.Inbox;

public sealed class InboxCommandTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Restaurants = Guid.NewGuid();
    private static readonly Guid Salary = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
    private static readonly ConfirmRequest AsSuggested = new();

    private static BankMovement Movement(MovementDirection direction = MovementDirection.Out,
        InboxSuggestion? suggestion = null, string currency = "EUR")
    {
        var m = BankMovement.Create(Account, DataSource.Bank, new BankMovementDraft("e-1", new DateOnly(2026, 12, 15),
            new DateOnly(2026, 12, 14), 40m, currency, direction, "COMPRA 1234 SUPERMERCADO EXEMPLO",
            "Supermercado Exemplo")).Value;
        if (suggestion is not null)
        {
            m.Suggest(suggestion);
        }

        return m;
    }

    private static InboxSuggestion Expense(Guid category) =>
        new(TransactionType.Expense, category, null, SuggestionSource.Rule);

    [Fact]
    public void Confirming_as_suggested_books_the_movement_on_its_account_date_and_amount()
    {
        var draft = InboxCommands.DraftFor(Movement(suggestion: Expense(Groceries)), AsSuggested).Value;

        draft.Type.ShouldBe(TransactionType.Expense);
        draft.OccurredOn.ShouldBe(new DateOnly(2026, 12, 15));
        draft.Amount.ShouldBe(40m);
        draft.Currency.ShouldBe("EUR");
        draft.AccountId.ShouldBe(Account);
        draft.CategoryId.ShouldBe(Groceries);
        draft.Description.ShouldBe("Supermercado Exemplo");
        draft.IsRefund.ShouldBeFalse();
    }

    [Fact]
    public void The_owner_can_change_category_nature_and_description()
    {
        var draft = InboxCommands.DraftFor(Movement(suggestion: Expense(Groceries)),
            new ConfirmRequest(CategoryId: Restaurants, Nature: ExpenseNature.Fixed, Description: "Team lunch")).Value;

        draft.CategoryId.ShouldBe(Restaurants);
        draft.Nature.ShouldBe(ExpenseNature.Fixed);
        draft.Description.ShouldBe("Team lunch");
    }

    [Fact]
    public void An_incoming_movement_confirmed_as_income_takes_the_income_category()
    {
        var draft = InboxCommands.DraftFor(Movement(MovementDirection.In),
            new ConfirmRequest(CategoryId: Salary)).Value;

        draft.Type.ShouldBe(TransactionType.Income);
        draft.CategoryId.ShouldBe(Salary);
    }

    [Fact]
    public void An_incoming_movement_confirmed_as_an_expense_is_a_refund()
    {
        var draft = InboxCommands.DraftFor(Movement(MovementDirection.In),
            new ConfirmRequest(Type: TransactionType.Expense, CategoryId: Groceries)).Value;

        draft.Type.ShouldBe(TransactionType.Expense);
        draft.IsRefund.ShouldBeTrue();
    }

    [Fact]
    public void An_outgoing_movement_cannot_be_income() =>
        InboxCommands.DraftFor(Movement(), new ConfirmRequest(Type: TransactionType.Income, CategoryId: Salary))
            .Error.ShouldBe(InboxErrors.TypeDoesNotFitDirection);

    [Fact]
    public void An_outgoing_transfer_goes_from_the_movement_account_to_the_other()
    {
        var draft = InboxCommands.DraftFor(
            Movement(suggestion: new InboxSuggestion(TransactionType.Transfer, null, Savings, SuggestionSource.None)),
            AsSuggested).Value;

        draft.Type.ShouldBe(TransactionType.Transfer);
        draft.AccountId.ShouldBe(Account);
        draft.CounterAccountId.ShouldBe(Savings);
        draft.CategoryId.ShouldBeNull();
    }

    [Fact]
    public void An_incoming_transfer_comes_from_the_other_account()
    {
        var draft = InboxCommands.DraftFor(Movement(MovementDirection.In),
            new ConfirmRequest(Type: TransactionType.Transfer, CounterAccountId: Savings)).Value;

        draft.AccountId.ShouldBe(Savings);
        draft.CounterAccountId.ShouldBe(Account);
    }

    [Fact]
    public void A_transfer_needs_the_other_account() =>
        InboxCommands.DraftFor(Movement(), new ConfirmRequest(Type: TransactionType.Transfer))
            .Error.ShouldBe(InboxErrors.CounterAccountRequired);

    [Fact]
    public void A_foreign_currency_movement_passes_the_rate_on() =>
        InboxCommands.DraftFor(Movement(suggestion: Expense(Groceries), currency: "USD"),
            new ConfirmRequest(FxRate: 0.9123m)).Value.FxRate.ShouldBe(0.9123m);

    [Fact]
    public void The_transaction_carries_the_movement_identity() =>
        InboxCommands.ExternalId(Movement()).ShouldStartWith("bank:");

    [Fact]
    public void An_expense_confirmation_teaches_the_merchant_its_category()
    {
        var draft = InboxCommands.DraftFor(Movement(), new ConfirmRequest(CategoryId: Restaurants,
            Nature: ExpenseNature.Variable)).Value;

        InboxCommands.RuleTargetFor(draft, Account)
            .ShouldBe(new RuleTarget(TransactionType.Expense, Restaurants, ExpenseNature.Variable, null));
    }

    [Fact]
    public void A_transfer_confirmation_teaches_the_other_account_whichever_the_direction()
    {
        var incoming = InboxCommands.DraftFor(Movement(MovementDirection.In),
            new ConfirmRequest(Type: TransactionType.Transfer, CounterAccountId: Savings)).Value;

        InboxCommands.RuleTargetFor(incoming, Account)
            .ShouldBe(new RuleTarget(TransactionType.Transfer, null, null, Savings));
    }

    [Fact]
    public void A_refund_teaches_nothing()
    {
        var refund = InboxCommands.DraftFor(Movement(MovementDirection.In),
            new ConfirmRequest(Type: TransactionType.Expense, CategoryId: Groceries)).Value;

        InboxCommands.RuleTargetFor(refund, Account).ShouldBeNull();
    }

    [Fact]
    public void Confirm_all_takes_suggested_items_only()
    {
        Movement(suggestion: Expense(Groceries)).IsReadyToConfirm().ShouldBeTrue();
        Movement().IsReadyToConfirm().ShouldBeFalse();
    }

    [Fact]
    public void Confirm_all_skips_flagged_items()
    {
        var flagged = Movement(suggestion: Expense(Groceries));
        flagged.FlagDuplicates([Guid.NewGuid(), Guid.NewGuid()]);

        flagged.IsReadyToConfirm().ShouldBeFalse();
    }

    [Fact]
    public void Confirm_all_skips_decided_items()
    {
        var ignored = Movement(suggestion: Expense(Groceries));
        ignored.Ignore(Now);

        ignored.IsReadyToConfirm().ShouldBeFalse();
    }
}
