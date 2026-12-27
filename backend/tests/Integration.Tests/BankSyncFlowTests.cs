using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Integration.Tests.Infrastructure;
using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;
using Integrations.Infrastructure.Banks.Demo;
using Investments.Application.NetWorth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Integration.Tests;

/// <summary>The bank sync reads mapped demo accounts into the inbox, once per movement, and stores no secrets.</summary>
[Collection(ApiCollection.Name)]
public sealed class BankSyncFlowTests(ApiFactory factory)
{
    private const string Session = "demo-session-flow-0001";

    private sealed class FailingProviders(Exception error) : IBankProviderFactory
    {
        public Task<IBankProvider> CreateAsync(BankProviderKind kind, CancellationToken ct) => throw error;
    }

    private static async Task<(BankConnection Connection, Guid AppAccount)> LinkDemoBankAsync(IServiceProvider services,
        string accountName, bool mapSavings = false)
    {
        var finance = services.GetRequiredService<IFinanceDb>();
        var db = services.GetRequiredService<IIntegrationsDb>();
        var protector = services.GetRequiredService<ICredentialProtector>();
        var account = Account.Create(accountName, AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));
        finance.Accounts.Add(account);
        await finance.SaveChangesAsync(CancellationToken.None);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Demo");
        connection.Activate(protector, Session, today.AddDays(180));
        db.BankConnections.Add(connection);
        var demo = new DemoBankProvider(TimeProvider.System);
        foreach (var info in await demo.GetAccountsAsync(Session, CancellationToken.None))
        {
            var link = BankAccountLink.Create(connection.Id, info, today);
            if (info.Name == "Conta Demo" || mapSavings)
            {
                link.MapTo(account.Id, link.SyncFrom);
            }

            db.BankAccounts.Add(link);
        }

        await db.SaveChangesAsync(CancellationToken.None);
        return (connection, account.Id);
    }

    [Fact]
    public async Task Two_syncs_over_the_same_demo_data_add_each_movement_once()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var (connection, appAccount) = await LinkDemoBankAsync(scope.ServiceProvider, "Bank sync twice");
        var pipeline = scope.ServiceProvider.GetRequiredService<BankSyncPipeline>();
        var finance = scope.ServiceProvider.GetRequiredService<IFinanceDb>();

        var first = await pipeline.RunAsync(connection.Id, SyncTrigger.Manual, CancellationToken.None);
        var stored = await finance.BankMovements.CountAsync(m => m.AccountId == appAccount);
        var second = await pipeline.RunAsync(connection.Id, SyncTrigger.Manual, CancellationToken.None);

        first.Outcome.ShouldBe(SyncOutcome.Succeeded);
        (first.Imported + first.Linked).ShouldBe(stored);
        stored.ShouldBeGreaterThan(0);
        second.Outcome.ShouldBe(SyncOutcome.Succeeded);
        second.Imported.ShouldBe(0);
        (await finance.BankMovements.CountAsync(m => m.AccountId == appAccount)).ShouldBe(stored);
    }

    [Fact]
    public async Task Unmapped_accounts_are_skipped()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var (connection, appAccount) = await LinkDemoBankAsync(scope.ServiceProvider, "Bank sync current only");
        var pipeline = scope.ServiceProvider.GetRequiredService<BankSyncPipeline>();
        var finance = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();

        await pipeline.RunAsync(connection.Id, SyncTrigger.Manual, CancellationToken.None);

        var links = await db.BankAccounts.AsNoTracking().Where(l => l.ConnectionId == connection.Id).ToListAsync();
        links.Single(l => l.AppAccountId is null).LastBookedOn.ShouldBeNull();
        links.Single(l => l.AppAccountId == appAccount).LastBookedOn.ShouldNotBeNull();
        (await finance.BankMovements.CountAsync(m => m.AccountId == appAccount && m.Amount == 1850m))
            .ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task The_session_is_stored_encrypted()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var (connection, _) = await LinkDemoBankAsync(scope.ServiceProvider, "Bank sync encrypted");
        var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
        var protector = scope.ServiceProvider.GetRequiredService<ICredentialProtector>();

        var stored = await db.BankConnections.AsNoTracking().SingleAsync(c => c.Id == connection.Id);

        stored.ProtectedSession.ShouldNotBeNull();
        stored.ProtectedSession.ShouldNotContain(Session);
        stored.SessionId(protector).ShouldBe(Session);
    }

    [Fact]
    public async Task Errors_are_stored_without_payloads()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var (connection, _) = await LinkDemoBankAsync(services, "Bank sync failing");
        var db = services.GetRequiredService<IIntegrationsDb>();
        const string payload = "{\"iban\":\"PT50000000000000000009999\",\"session\":\"demo-session-flow-0001\"}";
        var pipeline = new BankSyncPipeline(db, services.GetRequiredService<ICredentialProtector>(),
            new FailingProviders(new HttpRequestException(payload)), services.GetRequiredService<BankAccountSync>(),
            services.GetRequiredService<NetWorthService>(), TimeProvider.System, NullLogger<BankSyncPipeline>.Instance);

        var result = await pipeline.RunAsync(connection.Id, SyncTrigger.Manual, CancellationToken.None);

        result.Outcome.ShouldBe(SyncOutcome.Failed);
        var job = await db.BankSyncJobs.AsNoTracking().SingleAsync(j => j.Id == result.JobId);
        var stored = await db.BankConnections.AsNoTracking().SingleAsync(c => c.Id == connection.Id);
        JsonSerializer.Deserialize<string[]>(job.Errors).ShouldNotBeEmpty();
        job.Errors.ShouldNotContain("PT50");
        job.Errors.ShouldNotContain(Session);
        stored.LastError.ShouldNotBeNull();
        stored.LastError.ShouldNotContain("PT50");
        stored.LastSuccessfulSyncUtc.ShouldBeNull();
    }
}
