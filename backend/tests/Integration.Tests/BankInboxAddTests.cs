using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Application.Interest;
using Finance.Domain.Accounts;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>Bank movements added through the inbox are stored once per identity and never touch the ledger.</summary>
[Collection(ApiCollection.Name)]
public sealed class BankInboxAddTests(ApiFactory factory)
{
    private static IncomingMovement Booked(string identity) =>
        new(new BankMovementDraft(identity, new DateOnly(2026, 12, 15), null, 12.50m, "EUR", MovementDirection.Out,
            "COMPRA 1234 SUPERMERCADO EXEMPLO", null), IsBooked: true);

    private static InboxBatch Batch(Guid account, IReadOnlyList<IncomingMovement> movements) =>
        new(account, DataSource.Bank, movements, new Dictionary<string, Guid>());

    [Fact]
    public async Task Adding_twice_stores_each_movement_once_and_writes_no_transaction()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var account = Account.Create("Inbox add bank", AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));
        db.Accounts.Add(account);
        await db.SaveChangesAsync(CancellationToken.None);
        var transactionsBefore = await db.Transactions.IgnoreQueryFilters().CountAsync();
        IncomingMovement[] batch = [Booked("add-a"), Booked("add-b"), Booked("add-p") with { IsBooked = false }];

        var first = await inbox.AddAsync(Batch(account.Id, batch), CancellationToken.None);
        var second = await inbox.AddAsync(Batch(account.Id, batch), CancellationToken.None);

        first.Value.ShouldBe(new InboxAddResult(Added: 2, Known: 0, Pending: 1, Invalid: 0));
        second.Value.ShouldBe(new InboxAddResult(Added: 0, Known: 2, Pending: 1, Invalid: 0));
        (await db.BankMovements.CountAsync(m => m.AccountId == account.Id)).ShouldBe(2);
        (await db.Transactions.IgnoreQueryFilters().CountAsync()).ShouldBe(transactionsBefore);
    }

    [Fact]
    public async Task Added_movements_carry_the_learned_rule_suggestion()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var account = Account.Create("Inbox rule bank", AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));
        db.Accounts.Add(account);
        var category = await db.Categories.FirstAsync(c => c.Type == CategoryType.Expense && c.ArchivedAtUtc == null);
        const string merchant = "LOJA REGRA EXEMPLO";
        db.CategoryRules.Add(CategoryRule.FromConfirmation(merchant,
            new RuleTarget(TransactionType.Expense, category.Id, null, null), DateTimeOffset.UtcNow).Value);
        await db.SaveChangesAsync(CancellationToken.None);
        var movement = new IncomingMovement(new BankMovementDraft("rule-a", new DateOnly(2026, 12, 15), null, 9.99m,
            "EUR", MovementDirection.Out, $"COMPRA 1234 {merchant}", null), IsBooked: true);

        await inbox.AddAsync(Batch(account.Id, [movement]), CancellationToken.None);

        var stored = await db.BankMovements.AsNoTracking().SingleAsync(m => m.AccountId == account.Id);
        stored.SuggestedType.ShouldBe(TransactionType.Expense);
        stored.SuggestedCategoryId.ShouldBe(category.Id);
        stored.SuggestionSource.ShouldBe(SuggestionSource.Rule);
    }

    [Fact]
    public async Task A_movement_typed_by_hand_is_linked_automatically_and_stays_out_of_the_inbox()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var account = Account.Create("Inbox duplicate bank", AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));
        db.Accounts.Add(account);
        var category = await db.Categories.FirstAsync(c => c.Type == CategoryType.Expense && c.ArchivedAtUtc == null);
        var typed = Transaction.Create(new TransactionDraft(TransactionType.Expense, new DateOnly(2026, 12, 13), 12.50m,
            "EUR", account.Id, category.Id, Description: "Lunch"), DataSource.Manual).Value;
        db.Transactions.Add(typed);
        await db.SaveChangesAsync(CancellationToken.None);
        var transactionsBefore = await db.Transactions.IgnoreQueryFilters().CountAsync();

        var result = await inbox.AddAsync(Batch(account.Id, [Booked("dup-a"), Booked("dup-b")]), CancellationToken.None);

        result.Value.ShouldBe(new InboxAddResult(Added: 1, Known: 0, Pending: 0, Invalid: 0, Linked: 1));
        var stored = await db.BankMovements.AsNoTracking().Where(m => m.AccountId == account.Id)
            .OrderBy(m => m.Identity).ToListAsync();
        stored[0].State.ShouldBe(BankMovementState.Linked);
        stored[0].LinkedAutomatically.ShouldBeTrue();
        stored[0].TransactionId.ShouldBe(typed.Id);
        stored[1].State.ShouldBe(BankMovementState.New);
        (await db.Transactions.IgnoreQueryFilters().CountAsync()).ShouldBe(transactionsBefore);

        var again = await inbox.AddAsync(Batch(account.Id, [Booked("dup-c")]), CancellationToken.None);

        again.Value.Linked.ShouldBe(0);
    }

    [Fact]
    public async Task Money_back_from_a_merchant_is_suggested_as_a_refund_of_the_confirmed_expense()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var interest = scope.ServiceProvider.GetRequiredService<InterestAccrualService>();
        var account = Account.Create("Inbox refund bank", AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));
        db.Accounts.Add(account);
        var category = await db.Categories.FirstAsync(c => c.Type == CategoryType.Expense && c.ArchivedAtUtc == null);
        await db.SaveChangesAsync(CancellationToken.None);
        var refundDay = new DateOnly(2026, 12, 10);
        IncomingMovement Movement(string identity, DateOnly day, MovementDirection direction, string merchant,
            decimal amount = 9.99m) =>
            new(new BankMovementDraft(identity, day, null, amount, "EUR", direction, merchant, null), IsBooked: true);
        await inbox.AddAsync(Batch(account.Id,
        [
            Movement("ref-paid", refundDay.AddDays(-9), MovementDirection.Out, "Cafe Reembolso"),
            Movement("ref-old-paid", refundDay.AddDays(-91), MovementDirection.Out, "Livraria Reembolso"),
            Movement("ref-waiting-paid", refundDay.AddDays(-2), MovementDirection.Out, "Loja Reembolso"),
        ]), CancellationToken.None);
        var toConfirm = await db.BankMovements.Where(m => m.AccountId == account.Id && m.Identity != "ref-waiting-paid")
            .Select(m => m.Id).ToListAsync();
        foreach (var id in toConfirm)
        {
            (await InboxCommands.ConfirmAsync(db, interest, TimeProvider.System, id,
                new ConfirmRequest(CategoryId: category.Id), CancellationToken.None)).IsSuccess.ShouldBeTrue();
        }

        await inbox.AddAsync(Batch(account.Id,
        [
            Movement("ref-back", refundDay, MovementDirection.In, "Cafe Reembolso"),
            Movement("ref-other-amount", refundDay, MovementDirection.In, "Cafe Reembolso", 5m),
            Movement("ref-old-back", refundDay, MovementDirection.In, "Livraria Reembolso"),
            Movement("ref-waiting-back", refundDay, MovementDirection.In, "Loja Reembolso"),
            Movement("ref-other-merchant", refundDay, MovementDirection.In, "Empresa Reembolso"),
        ]), CancellationToken.None);

        var stored = await db.BankMovements.AsNoTracking().Where(m => m.AccountId == account.Id)
            .ToDictionaryAsync(m => m.Identity);
        stored["ref-back"].SuggestedType.ShouldBe(TransactionType.Expense);
        stored["ref-back"].SuggestedCategoryId.ShouldBe(category.Id);
        string[] plain = ["ref-other-amount", "ref-old-back", "ref-waiting-back", "ref-other-merchant"];
        plain.ShouldAllBe(identity => stored[identity].SuggestedType == TransactionType.Income &&
                                      stored[identity].SuggestedCategoryId == null);
        var refund = await InboxCommands.ConfirmAsync(db, interest, TimeProvider.System, stored["ref-back"].Id,
            new ConfirmRequest(), CancellationToken.None);
        refund.Value.IsRefund.ShouldBeTrue();
        refund.Value.CategoryId.ShouldBe(category.Id);
    }

    [Fact]
    public async Task An_unknown_account_is_refused()
    {
        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();

        var result = await inbox.AddAsync(Batch(Guid.NewGuid(), [Booked("x")]), CancellationToken.None);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }
}
