using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Application.Interest;
using Finance.Application.Transactions;
using Finance.Domain;
using Finance.Domain.Accounts;
using Finance.Domain.Transactions;
using Integration.Tests.Infrastructure;
using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;
using Investments.Application.Abstractions;
using Investments.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

[CollectionDefinition(Name)]
public sealed class NetWorthAfterReadingCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "net-worth-after-reading";
}

/// <summary>A bank balance dated before today corrects the net worth already recorded for the days it covers.</summary>
[Collection(NetWorthAfterReadingCollection.Name)]
public sealed class NetWorthAfterReadingTests(ApiFactory factory)
{
    private const decimal Opening = 1000m;
    private const decimal Reading = 1250m;
    private const decimal Spent = 20m;
    private const decimal ClosedSince = 70m;
    private const decimal Invested = 500m;
    private const decimal Flat = 300m;
    private const decimal Debt = 40m;
    private const decimal RecordedAssets = Opening + ClosedSince + Invested + Flat;

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateOnly ReadOn = Today.AddDays(-2);

    private sealed class OneBalance(decimal amount, DateOnly on) : IBankProviderFactory, IBankProvider
    {
        public BankProviderKind Kind => BankProviderKind.Demo;

        public Task<IBankProvider> CreateAsync(BankProviderKind kind, CancellationToken ct) =>
            Task.FromResult<IBankProvider>(this);

        public Task<IReadOnlyList<BankBalance>> GetBalancesAsync(string sessionId, string accountId,
            CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<BankBalance>>([new BankBalance(amount, "EUR", "CLBD", on)]);

        public Task<BankTransactionPage> GetTransactionsAsync(string sessionId, string accountId, DateOnly from,
            string? continuationKey, CancellationToken ct) => Task.FromResult(new BankTransactionPage([], null));

        public Task<IReadOnlyList<BankInstitution>> GetInstitutionsAsync(string country, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<ConsentStart> StartConsentAsync(ConsentRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<BankSession> CompleteConsentAsync(string code, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<BankAccountInfo>> GetAccountsAsync(string sessionId, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task RevokeConsentAsync(string sessionId, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Recorded_days_from_the_reading_on_follow_the_bank_and_keep_everything_else()
    {
        await factory.OwnerAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var finance = services.GetRequiredService<IFinanceDb>();
        var investments = services.GetRequiredService<IInvestmentsDb>();
        var opened = Today.AddDays(-30);
        var bank = Account.Create("Reading bank", AccountKind.Bank, "EUR", Opening, opened);
        var closed = Account.Create("Closed today", AccountKind.Bank, "EUR", ClosedSince, opened);
        closed.Archive(DateTimeOffset.UtcNow);
        finance.Accounts.AddRange(bank, closed);
        await finance.SaveChangesAsync(CancellationToken.None);
        (await TransactionCommands.CreateAsync(finance, services.GetRequiredService<InterestAccrualService>(),
            new TransactionDraft(TransactionType.Expense, Today.AddDays(-1), Spent, "EUR", bank.Id,
                SystemCatalog.CategoryId("groceries")), DataSource.Manual, CancellationToken.None)).IsSuccess
            .ShouldBeTrue();
        var flat = ManualAsset.Create("Flat", ManualAssetKind.RealEstate, "EUR");
        flat.Value(opened, Flat);
        var debt = ManualAsset.Create("Debt", ManualAssetKind.OtherDebt, "EUR");
        debt.Value(opened, Debt);
        investments.ManualAssets.AddRange(flat, debt);
        var breakdown = JsonSerializer.Serialize(new
        {
            Cash = Opening + ClosedSince,
            Investments = Invested,
            ManualAssets = Flat,
            Liabilities = Debt,
        });
        foreach (var daysAgo in new[] { 3, 2, 1 })
        {
            investments.NetWorthSnapshots.Add(NetWorthSnapshot.Create(Today.AddDays(-daysAgo), RecordedAssets, Debt,
                breakdown));
        }

        await investments.SaveChangesAsync(CancellationToken.None);
        var connection = await LinkAsync(services, bank.Id);

        var result = await ActivatorUtilities.CreateInstance<BankSyncPipeline>(services, new OneBalance(Reading, ReadOn))
            .RunAsync(connection, SyncTrigger.Manual, CancellationToken.None);

        result.Outcome.ShouldBe(SyncOutcome.Succeeded);
        var recorded = await investments.NetWorthSnapshots.AsNoTracking().Where(s => s.Date < Today)
            .ToDictionaryAsync(s => s.Date);
        recorded[Today.AddDays(-3)].AssetsBase.ShouldBe(RecordedAssets);
        recorded[ReadOn].AssetsBase.ShouldBe(RecordedAssets + Reading - Opening);
        recorded[Today.AddDays(-1)].AssetsBase.ShouldBe(RecordedAssets + Reading - Opening - Spent);
        recorded.Values.ShouldAllBe(s => s.LiabilitiesBase == Debt);
        var parts = JsonDocument.Parse(recorded[ReadOn].Breakdown).RootElement;
        parts.GetProperty("Cash").GetDecimal().ShouldBe(Reading + ClosedSince);
        parts.GetProperty("Investments").GetDecimal().ShouldBe(Invested);
    }

    private static async Task<Guid> LinkAsync(IServiceProvider services, Guid appAccount)
    {
        var db = services.GetRequiredService<IIntegrationsDb>();
        var connection = BankConnection.Create(BankProviderKind.Demo, "Banco Demo", "PT", "Demo");
        connection.Activate(services.GetRequiredService<ICredentialProtector>(), "demo-session", Today.AddDays(180));
        var link = BankAccountLink.Create(connection.Id, new BankAccountInfo("demo-reading", "Conta", "EUR", null), Today);
        link.MapTo(appAccount, link.SyncFrom);
        db.BankConnections.Add(connection);
        db.BankAccounts.Add(link);
        await db.SaveChangesAsync(CancellationToken.None);
        return connection.Id;
    }
}
