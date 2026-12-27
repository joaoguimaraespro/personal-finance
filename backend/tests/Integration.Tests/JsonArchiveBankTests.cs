using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Finance.Application.Abstractions;
using Finance.Domain;
using Finance.Domain.Accounts;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Integration.Tests.Infrastructure;
using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;
using Integrations.Infrastructure.Banks.Demo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>The JSON archive carries the bank inbox: every movement decision and rule, and never a key or a session.</summary>
[Collection(ApiCollection.Name)]
public sealed class JsonArchiveBankTests(ApiFactory factory)
{
    private const string BankName = "Archive inbox bank";
    private const string SavingsName = "Archive inbox savings";
    private const string ExpenseMerchant = "ARQUIVO MERCADO EXEMPLO";
    private const string TransferMerchant = "ARQUIVO POUPANCA EXEMPLO";
    private const string Session = "demo-session-archive-0001";
    private const string ApplicationId = "00000000-test-app-archive";
    private static readonly DateOnly Day = new(2036, 3, 10);
    private static readonly DateTimeOffset DecidedAt = new(2036, 3, 12, 9, 30, 0, TimeSpan.Zero);

    private sealed record MovementView(string Identity, DataSource Source, DateOnly BookedOn, DateOnly? ValueOn,
        decimal Amount, string Currency, MovementDirection Direction, string? Description, string? Counterparty,
        string? MerchantKey, TransactionType SuggestedType, Guid? SuggestedCategoryId, string? SuggestedCounterAccount,
        SuggestionSource SuggestionSource, string Candidates, BankMovementState State, string? Transaction,
        bool LinkedAutomatically, DateTimeOffset? DecidedAtUtc);

    private sealed record RuleView(string MerchantKey, TransactionType Type, Guid? CategoryId, ExpenseNature? Nature,
        string? CounterAccount, int Hits, DateTimeOffset LastUsedUtc);

    [Fact]
    public async Task A_restored_archive_keeps_every_movement_state_rule_and_setting()
    {
        var api = await factory.OwnerAsync();
        await SeedInboxAsync();
        await ApiClient.EnsureAsync(await api.PutAsync("/api/inbox/settings",
            new { aiSuggestionsEnabled = true, amountTolerancePercent = 12.5m, matchWindowDays = 3 }));
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var freshApi = await fresh.OwnerAsync();
        try
        {
            var export = await api.Http.GetByteArrayAsync("/api/exports/json");

            await ApiClient.EnsureAsync(await UploadAsync(freshApi, export));

            var original = await MovementsAsync(factory);
            original.Select(m => m.State).Distinct().Count().ShouldBe(4);
            original.ShouldContain(m => m.Candidates == "Archive candidate one|Archive candidate two");
            (await MovementsAsync(fresh)).ShouldBe(original);
            var rules = await RulesAsync(factory);
            rules.Count.ShouldBe(2);
            (await RulesAsync(fresh)).ShouldBe(rules);
            var settings = await freshApi.GetJsonAsync("/api/inbox/settings");
            settings.GetProperty("aiSuggestionsEnabled").GetBoolean().ShouldBeTrue();
            settings.GetProperty("amountTolerancePercent").GetDecimal().ShouldBe(12.5m);
            settings.GetProperty("matchWindowDays").GetInt32().ShouldBe(3);

            (await AddAgainAsync(fresh, original)).ShouldBe(
                new InboxAddResult(Added: 0, Known: original.Count, Pending: 0, Invalid: 0));

            var restored = await CountsAsync(fresh);
            await ApiClient.EnsureAsync(await UploadAsync(freshApi, export));
            (await CountsAsync(fresh)).ShouldBe(restored);
        }
        finally
        {
            await api.PutAsync("/api/inbox/settings",
                new { aiSuggestionsEnabled = false, amountTolerancePercent = 10m, matchWindowDays = 5 });
        }
    }

    [Fact]
    public async Task The_archive_holds_no_provider_key_and_no_bank_session()
    {
        var api = await factory.OwnerAsync();
        using var rsa = RSA.Create(2048);
        await ApiClient.EnsureAsync(await api.PutAsync("/api/banks/provider",
            new { applicationId = ApplicationId, privateKeyPem = rsa.ExportPkcs8PrivateKeyPem() }));
        string protectedKey;
        string protectedSession;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
            var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Archive");
            connection.Activate(scope.ServiceProvider.GetRequiredService<ICredentialProtector>(), Session,
                DateOnly.FromDateTime(DateTime.UtcNow).AddDays(180));
            db.BankConnections.Add(connection);
            await db.SaveChangesAsync(CancellationToken.None);
            protectedSession = connection.ProtectedSession!;
            protectedKey = (await db.BankProviderSettings.AsNoTracking()
                .SingleAsync(s => s.ApplicationId == ApplicationId)).ProtectedPrivateKey;
        }

        var archive = Encoding.UTF8.GetString(await api.Http.GetByteArrayAsync("/api/exports/json"));

        archive.ShouldContain("\"bankMovements\"");
        archive.ShouldNotContain(Session);
        archive.ShouldNotContain(protectedSession);
        archive.ShouldNotContain(protectedKey);
        archive.ShouldNotContain(ApplicationId);
        archive.ShouldNotContain("PRIVATE KEY");
        archive.ShouldNotContain("privateKey", Case.Insensitive);
        archive.ShouldNotContain("\"protected", Case.Insensitive);
    }

    [Fact]
    public async Task One_off_people_come_back_one_off_and_settled_ones_stay_archived()
    {
        var api = await factory.OwnerAsync();
        await SeedOneOffAsync(api, "Pessoa Arquivo Em Aberto", paidBack: 6m);
        await SeedOneOffAsync(api, "Pessoa Arquivo Saldada", paidBack: 10m);
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var freshApi = await fresh.OwnerAsync();

        await ApiClient.EnsureAsync(await UploadAsync(freshApi, await api.Http.GetByteArrayAsync("/api/exports/json")));

        var listed = (await freshApi.GetJsonAsync("/api/sharing")).GetProperty("people").EnumerateArray().ToList();
        var open = listed.Single(p => p.GetProperty("name").GetString() == "Pessoa Arquivo Em Aberto");
        open.GetProperty("balance").GetDecimal().ShouldBe(4m);
        open.GetProperty("isTemporary").GetBoolean().ShouldBeTrue();
        listed.ShouldNotContain(p => p.GetProperty("name").GetString() == "Pessoa Arquivo Saldada");
        var settled = await AccountAsync(fresh, "Pessoa Arquivo Saldada");
        settled.IsTemporary.ShouldBeTrue();
        settled.ArchivedAtUtc.ShouldNotBeNull();
        settled.ArchivedAtUtc.ShouldBe((await AccountAsync(factory, "Pessoa Arquivo Saldada")).ArchivedAtUtc);
    }

    [Fact]
    public async Task An_archive_from_before_one_off_people_restores_them_as_permanent()
    {
        var api = await factory.OwnerAsync();
        await SeedOneOffAsync(api, "Pessoa Arquivo Antigo", paidBack: 6m);
        await SeedOneOffAsync(api, "Pessoa Arquivo Antigo Saldada", paidBack: 10m);
        var archive = JsonNode.Parse(await api.Http.GetByteArrayAsync("/api/exports/json"))!;
        foreach (var account in archive["finance"]!["accounts"]!.AsArray())
        {
            account!.AsObject().Remove("isTemporary");
            account.AsObject().Remove("archivedAtUtc");
        }

        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();

        await ApiClient.EnsureAsync(await UploadAsync(await fresh.OwnerAsync(),
            Encoding.UTF8.GetBytes(archive.ToJsonString())));

        var open = await AccountAsync(fresh, "Pessoa Arquivo Antigo");
        open.IsTemporary.ShouldBeFalse();
        open.ArchivedAtUtc.ShouldBeNull();
        var settled = await AccountAsync(fresh, "Pessoa Arquivo Antigo Saldada");
        settled.IsTemporary.ShouldBeFalse();
        settled.ArchivedAtUtc.ShouldNotBeNull();
    }

    private static async Task SeedOneOffAsync(ApiClient api, string name, decimal paidBack)
    {
        var bank = await api.CreateAsync("/api/accounts",
            new { name = $"{name} bank", kind = "Bank", currency = "EUR", openingBalance = 0m });
        await api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = "2061-05-05",
            amount = 30m,
            accountId = bank,
            categoryId = SystemCatalog.CategoryId("subscriptions"),
            description = "Jantar",
            shares = new[] { new { newPersonName = name, amount = 10m } },
        });
        var person = (await api.GetAsync<JsonElement[]>("/api/accounts?includePeople=true"))
            .Single(a => a.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/sharing/{person}/settle",
            new { direction = "received", accountId = bank, amount = paidBack, on = "2061-05-06" }));
    }

    private static async Task<Account> AccountAsync(ApiFactory server, string name)
    {
        using var scope = server.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IFinanceDb>().Accounts.AsNoTracking()
            .SingleAsync(a => a.Name == name);
    }

    private async Task SeedInboxAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var bank = Account.Create(BankName, AccountKind.Bank, "EUR", 0m, new DateOnly(2036, 1, 1));
        var savings = Account.Create(SavingsName, AccountKind.Savings, "EUR", 0m, new DateOnly(2036, 1, 1));
        db.Accounts.AddRange(bank, savings);
        var groceries = SystemCatalog.CategoryId("groceries");

        Transaction Typed(string description)
        {
            var typed = Transaction.Create(new TransactionDraft(TransactionType.Expense, Day, 20m, "EUR", bank.Id,
                groceries, Description: description), DataSource.Manual).Value;
            db.Transactions.Add(typed);
            return typed;
        }

        BankMovement Movement(string identity, DataSource source = DataSource.Bank)
        {
            var movement = BankMovement.Create(bank.Id, source, new BankMovementDraft(identity, Day, Day.AddDays(1),
                20m, "EUR", MovementDirection.Out, $"COMPRA {ExpenseMerchant}", "Mercado Exemplo")).Value;
            db.BankMovements.Add(movement);
            return movement;
        }

        Movement("archive-1-new").Suggest(
            new InboxSuggestion(TransactionType.Transfer, null, savings.Id, SuggestionSource.Rule));
        Movement("archive-2-flagged", DataSource.BankFile).FlagDuplicates(
            [Typed("Archive candidate one").Id, Typed("Archive candidate two").Id]);
        var confirmed = Movement("archive-3-confirmed");
        confirmed.Suggest(new InboxSuggestion(TransactionType.Expense, groceries, null, SuggestionSource.Ai));
        confirmed.Confirm(Typed("Archive confirmed").Id, DecidedAt).IsSuccess.ShouldBeTrue();
        Movement("archive-4-linked").Link(Typed("Archive linked").Id, automatically: true, DecidedAt)
            .IsSuccess.ShouldBeTrue();
        Movement("archive-5-picked").Link(Typed("Archive picked").Id, automatically: false, DecidedAt)
            .IsSuccess.ShouldBeTrue();
        Movement("archive-6-ignored").Ignore(DecidedAt).IsSuccess.ShouldBeTrue();

        var expenseRule = CategoryRule.FromConfirmation(ExpenseMerchant,
            new RuleTarget(TransactionType.Expense, groceries, ExpenseNature.Variable, null), DecidedAt).Value;
        expenseRule.Learn(new RuleTarget(TransactionType.Expense, groceries, ExpenseNature.Fixed, null),
            DecidedAt.AddDays(1));
        db.CategoryRules.AddRange(expenseRule, CategoryRule.FromConfirmation(TransferMerchant,
            new RuleTarget(TransactionType.Transfer, null, null, savings.Id), DecidedAt).Value);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<List<MovementView>> MovementsAsync(ApiFactory server)
    {
        using var scope = server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name);
        var bank = accounts.Single(a => a.Value == BankName).Key;
        var transactions = await db.Transactions.AsNoTracking().Where(t => t.AccountId == bank)
            .ToDictionaryAsync(t => t.Id, t => t.Description);
        var movements = await db.BankMovements.AsNoTracking().Where(m => m.AccountId == bank)
            .OrderBy(m => m.Identity).ToListAsync();
        return movements.Select(m => new MovementView(m.Identity, m.Source, m.BookedOn, m.ValueOn, m.Amount, m.Currency,
            m.Direction, m.Description, m.Counterparty, m.MerchantKey, m.SuggestedType, m.SuggestedCategoryId,
            m.SuggestedCounterAccountId is { } counter ? accounts[counter] : null, m.SuggestionSource,
            string.Join('|', m.DuplicateCandidates.Select(c => transactions[c])), m.State,
            m.TransactionId is { } transaction ? transactions[transaction] : null, m.LinkedAutomatically,
            m.DecidedAtUtc)).ToList();
    }

    private static async Task<List<RuleView>> RulesAsync(ApiFactory server)
    {
        using var scope = server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name);
        var rules = await db.CategoryRules.AsNoTracking().Where(r => r.MerchantKey.StartsWith("ARQUIVO "))
            .OrderBy(r => r.MerchantKey).ToListAsync();
        return rules.Select(r => new RuleView(r.MerchantKey, r.Type, r.CategoryId, r.Nature,
            r.CounterAccountId is { } counter ? accounts[counter] : null, r.Hits, r.LastUsedUtc)).ToList();
    }

    private static async Task<(int Movements, int Rules, int Settings)> CountsAsync(ApiFactory server)
    {
        using var scope = server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        return (await db.BankMovements.CountAsync(), await db.CategoryRules.CountAsync(),
            await db.InboxSettings.CountAsync());
    }

    private static async Task<InboxAddResult> AddAgainAsync(ApiFactory server, IReadOnlyList<MovementView> movements)
    {
        using var scope = server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var bank = await db.Accounts.Where(a => a.Name == BankName).Select(a => a.Id).SingleAsync();
        var batch = movements.Select(m => new IncomingMovement(new BankMovementDraft(m.Identity, m.BookedOn, m.ValueOn,
            m.Amount, m.Currency, m.Direction, m.Description, m.Counterparty), IsBooked: true)).ToList();
        return (await scope.ServiceProvider.GetRequiredService<IBankInbox>().AddAsync(
            new InboxBatch(bank, DataSource.Bank, batch, new Dictionary<string, Guid>()), CancellationToken.None)).Value;
    }

    private static async Task<HttpResponseMessage> UploadAsync(ApiClient api, byte[] export)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(export);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Add(file, "file", "export.json");
        return await api.Http.PostAsync("/api/imports/json", content);
    }
}
