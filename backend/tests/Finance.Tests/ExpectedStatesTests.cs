using Finance.Application.Abstractions;
using Finance.Application.Recurring;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;

namespace Finance.Tests;

public sealed class ExpectedStatesTests
{
    private const int Window = 5;
    private static readonly DateOnly Due = new(2026, 12, 10);
    private static readonly Guid Bank = Guid.NewGuid();
    private static readonly Guid Entry = Guid.NewGuid();
    private static readonly Guid Cash = Guid.NewGuid();

    private static readonly IReadOnlyDictionary<Guid, BankFeed> Feeds =
        new Dictionary<Guid, BankFeed> { [Bank] = new(Due) };

    private static ExpectedState State(DateOnly today, Guid account, Guid? counter = null,
        TransactionType type = TransactionType.Expense, bool inInbox = false)
    {
        var template = RecurringTransaction.Create(new RecurringDefinition("Renda", type, 500m, "EUR", account,
            RecurrenceFrequency.Monthly, Due, CounterAccountId: counter));
        return ExpectedStates.Of(Entry, template, Due,
            new BankWait(Feeds, Window, inInbox ? new HashSet<Guid> { Entry } : []), today);
    }

    [Fact]
    public void On_a_fed_account_it_waits_until_the_window_ends()
    {
        State(Due.AddDays(-3), Bank).ShouldBe(ExpectedState.WaitingForBank);
        State(Due, Bank).ShouldBe(ExpectedState.WaitingForBank);
        State(Due.AddDays(Window), Bank).ShouldBe(ExpectedState.WaitingForBank);
        State(Due.AddDays(Window + 1), Bank).ShouldBe(ExpectedState.NotSeen);
    }

    [Fact]
    public void It_is_not_missing_while_its_movement_waits_in_the_inbox()
    {
        State(Due.AddDays(30), Bank, inInbox: true).ShouldBe(ExpectedState.WaitingForBank);
        State(Due.AddDays(30), Cash, inInbox: true).ShouldBe(ExpectedState.ToConfirm);
    }

    [Fact]
    public void On_an_account_no_bank_feeds_it_is_the_owners_to_confirm() =>
        State(Due.AddDays(30), Cash).ShouldBe(ExpectedState.ToConfirm);

    [Fact]
    public void A_transfer_waits_when_either_side_is_fed()
    {
        State(Due, Bank, Cash, TransactionType.Transfer).ShouldBe(ExpectedState.WaitingForBank);
        State(Due, Cash, Bank, TransactionType.Transfer).ShouldBe(ExpectedState.WaitingForBank);
    }

    [Fact]
    public void Savings_kept_in_the_same_account_have_no_bank_movement_to_wait_for() =>
        State(Due, Bank, type: TransactionType.Savings).ShouldBe(ExpectedState.ToConfirm);
}
