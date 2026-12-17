using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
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

        var first = await inbox.AddAsync(account.Id, DataSource.Bank, batch, CancellationToken.None);
        var second = await inbox.AddAsync(account.Id, DataSource.Bank, batch, CancellationToken.None);

        first.Value.ShouldBe(new InboxAddResult(Added: 2, Known: 0, Pending: 1, Invalid: 0));
        second.Value.ShouldBe(new InboxAddResult(Added: 0, Known: 2, Pending: 1, Invalid: 0));
        (await db.BankMovements.CountAsync(m => m.AccountId == account.Id)).ShouldBe(2);
        (await db.Transactions.IgnoreQueryFilters().CountAsync()).ShouldBe(transactionsBefore);
    }

    [Fact]
    public async Task An_unknown_account_is_refused()
    {
        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();

        var result = await inbox.AddAsync(Guid.NewGuid(), DataSource.Bank, [Booked("x")], CancellationToken.None);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }
}
