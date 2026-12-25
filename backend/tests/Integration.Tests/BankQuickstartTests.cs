using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Finance.Domain;
using Integration.Tests.Infrastructure;
using Integrations.Infrastructure.Banks.Demo;

namespace Integration.Tests;

/// <summary>The documented try-out of the bank inbox works from start to end against the demo bank.</summary>
[Collection(ApiCollection.Name)]
public sealed class BankQuickstartTests(ApiFactory factory)
{
    private static readonly TimeSpan SyncWait = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task The_demo_bank_walkthrough_links_syncs_decides_and_never_doubles()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Quickstart current");

        var connection = await LinkDemoBankAsync(api);
        var bankAccount = (await ConnectionAsync(api, connection)).GetProperty("accounts").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == "Conta Demo");
        await ApiClient.EnsureAsync(await api.PutAsync($"/api/banks/accounts/{bankAccount.GetProperty("id").GetGuid()}",
            new { appAccountId = account, syncFrom = bankAccount.GetProperty("syncFrom").GetString() }));
        var waiting = await WaitForInboxAsync(api, account);
        (await TransactionsAsync(api, account)).ShouldBe(0);

        var groceries = waiting.Where(i => i.GetProperty("description").GetString() ==
                                           DemoBankProvider.GroceriesDescription).ToList();
        await ConfirmAsync(api, groceries[0], "groceries");
        await ConfirmAsync(api, groceries[1], "restaurants");
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/inbox/{Id(groceries[2])}/ignore", new { }));
        (await TransactionsAsync(api, account)).ShouldBe(2);

        var before = await LastSyncAsync(api, connection);
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/banks/connections/{connection}/sync", new { }));
        await WaitUntilAsync(async () => await LastSyncAsync(api, connection) != before);
        (await InboxAsync(api, account)).Count.ShouldBe(waiting.Count - 3);

        (await api.GetJsonAsync("/api/inbox/rules")).EnumerateArray()
            .Single(r => r.GetProperty("merchantKey").GetString() == "SUPERMERCADO EXEMPLO")
            .GetProperty("categoryId").GetGuid().ShouldBe(SystemCatalog.CategoryId("restaurants"));
    }

    [Fact]
    public async Task The_demo_statement_links_flags_and_is_fully_known_the_second_time()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Quickstart Revolut");
        await ExpenseAsync(api, account, "2026-03-02", 23.45m);
        var typed = await ExpenseAsync(api, account, "2026-03-05", 41.25m);
        await ExpenseAsync(api, account, "2026-03-05", 41.25m);

        var imported = await UploadAsync(api, "import", account);

        imported.GetProperty("linked").GetInt32().ShouldBe(1);
        var flagged = (await InboxAsync(api, account)).Single(i => i.GetProperty("isFlagged").GetBoolean());
        flagged.GetProperty("duplicateCandidates").GetArrayLength().ShouldBe(2);
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/inbox/{Id(flagged)}/link", new { transactionId = typed }));
        (await TransactionsAsync(api, account)).ShouldBe(3);
        (await UploadAsync(api, "preview", account)).GetProperty("new").GetInt32().ShouldBe(0);
    }

    private static Guid Id(JsonElement item) => item.GetProperty("id").GetGuid();

    private static Task<Guid> AccountAsync(ApiClient api, string name) => api.CreateAsync("/api/accounts",
        new { name, kind = "Bank", currency = "EUR", openingBalance = 0, openingBalanceOn = "2025-01-01" });

    private static Task<Guid> ExpenseAsync(ApiClient api, Guid account, string day, decimal amount) =>
        api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = day,
            amount,
            accountId = account,
            categoryId = SystemCatalog.CategoryId("groceries"),
        });

    private static async Task ConfirmAsync(ApiClient api, JsonElement item, string category) =>
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/inbox/{Id(item)}/confirm",
            new { type = "Expense", categoryId = SystemCatalog.CategoryId(category) }));

    private static async Task<Guid> LinkDemoBankAsync(ApiClient api)
    {
        var started = await api.PostAsync("/api/banks/connections",
            new { bank = DemoBankProvider.BankName, country = "PT", displayName = "Quickstart demo" });
        await ApiClient.EnsureAsync(started);
        var body = await started.Content.ReadFromJsonAsync<JsonElement>();
        var query = HttpUtility.ParseQueryString(new Uri(body.GetProperty("redirectUrl").GetString()!).Query);
        await ApiClient.EnsureAsync(await api.PostAsync("/api/banks/callback",
            new { code = query["code"], state = query["state"] }));
        return Id(body);
    }

    private static async Task<JsonElement> ConnectionAsync(ApiClient api, Guid id) =>
        (await api.GetJsonAsync("/api/banks/connections")).EnumerateArray().Single(c => Id(c) == id);

    private static async Task<string?> LastSyncAsync(ApiClient api, Guid id) =>
        (await ConnectionAsync(api, id)).GetProperty("lastSync").GetString();

    private static async Task<List<JsonElement>> InboxAsync(ApiClient api, Guid account) =>
        (await api.GetJsonAsync($"/api/inbox?accountId={account}")).EnumerateArray().ToList();

    private static async Task<int> TransactionsAsync(ApiClient api, Guid account) =>
        (await api.GetJsonAsync($"/api/transactions?accountId={account}")).GetProperty("items").GetArrayLength();

    private static async Task<List<JsonElement>> WaitForInboxAsync(ApiClient api, Guid account)
    {
        var items = new List<JsonElement>();
        await WaitUntilAsync(async () => (items = await InboxAsync(api, account)).Count > 0);
        return items;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + SyncWait;
        while (!await condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "The sync did not finish in time.");
            await Task.Delay(250);
        }
    }

    private static async Task<JsonElement> UploadAsync(ApiClient api, string action, Guid account)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../Integrations.Tests/Fixtures/statements",
            "demo-revolut.csv");
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(await File.ReadAllBytesAsync(path));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        content.Add(file, "file", "demo-revolut.csv");
        content.Add(new StringContent(account.ToString()), "appAccountId");
        var response = await api.Http.PostAsync($"/api/banks/statements/{action}", content);
        await ApiClient.EnsureAsync(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
