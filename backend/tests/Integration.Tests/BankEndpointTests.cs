using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;
using Finance.Application.Abstractions;
using Integration.Tests.Infrastructure;
using Integrations.Application;
using Integrations.Infrastructure.Banks.Demo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Tests;

/// <summary>
/// Linking a bank: provider keys that never come back, a single-use consent state, account mapping that syncs at once,
/// and connection upkeep (rename, pause, renew, remove).
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BankEndpointTests(ApiFactory factory)
{
    private const string DemoSessionPrefix = "demo-session-";
    private static readonly Guid AnyId = Guid.NewGuid();
    private static readonly TimeSpan SyncWait = TimeSpan.FromSeconds(20);

    private static readonly (string Method, string Url)[] AllRoutes =
    [
        ("GET", "/api/banks/provider"),
        ("PUT", "/api/banks/provider"),
        ("GET", "/api/banks/institutions?country=PT"),
        ("POST", "/api/banks/connections"),
        ("POST", "/api/banks/callback"),
        ("GET", "/api/banks/connections"),
        ("PUT", $"/api/banks/accounts/{AnyId}"),
        ("POST", $"/api/banks/connections/{AnyId}/sync"),
        ("POST", $"/api/banks/connections/{AnyId}/renew"),
        ("PATCH", $"/api/banks/connections/{AnyId}"),
        ("DELETE", $"/api/banks/connections/{AnyId}"),
    ];

    public static TheoryData<string, string> Routes() => [.. AllRoutes];

    private sealed record Consent(Guid Id, string Code, string State, Uri RedirectUrl);

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Every_route_needs_the_owner_session(string method, string url)
    {
        var anonymous = factory.NewClient();
        await anonymous.RefreshCsrfAsync();

        var response = await anonymous.Http.SendAsync(new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = method == "GET" ? null : JsonContent.Create(new { }),
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Provider_keys_are_stored_but_never_returned()
    {
        var api = await factory.OwnerAsync();
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();

        var saved = await api.PutAsync("/api/banks/provider",
            new { applicationId = "00000000-test-app-0001", privateKeyPem = pem });
        var read = await api.Http.GetStringAsync("/api/banks/provider");

        saved.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var body = JsonDocument.Parse(read).RootElement;
        body.GetProperty("configured").GetBoolean().ShouldBeTrue();
        body.GetProperty("applicationId").GetString().ShouldBe("00000000-test-app-0001");
        read.ShouldNotContain("PRIVATE KEY");
        read.ShouldNotContain("privateKey", Case.Insensitive);
        factory.Logs.Lines.ShouldNotContain(l => l.Contains("PRIVATE KEY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_key_that_is_not_an_rsa_private_key_is_refused()
    {
        var api = await factory.OwnerAsync();

        var response = await api.PutAsync("/api/banks/provider",
            new { applicationId = "00000000-test-app-0002", privateKeyPem = "not a key" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Institutions_list_the_demo_bank()
    {
        var api = await factory.OwnerAsync();

        var banks = await api.GetJsonAsync("/api/banks/institutions?country=PT");

        banks.EnumerateArray().ShouldContain(b => b.GetProperty("name").GetString() == DemoBankProvider.BankName &&
                                                  b.GetProperty("maxConsentDays").GetInt32() > 0);
    }

    [Fact]
    public async Task Linking_the_demo_bank_returns_to_the_spa_callback_and_lists_its_accounts()
    {
        var api = await factory.OwnerAsync();

        var consent = await StartAsync(api, "Demo link");
        var completed = await api.PostAsync("/api/banks/callback", new { code = consent.Code, state = consent.State });
        var listed = await api.Http.GetStringAsync("/api/banks/connections");

        consent.RedirectUrl.AbsolutePath.ShouldBe("/connections/bank-callback");
        completed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await completed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().ShouldBe(consent.Id);
        var connection = Connection(listed, consent.Id);
        connection.GetProperty("status").GetString().ShouldBe("Active");
        connection.GetProperty("consentExpiresOn").GetString().ShouldNotBeNullOrEmpty();
        connection.GetProperty("accounts").GetArrayLength().ShouldBe(2);
        connection.GetProperty("accounts").EnumerateArray()
            .ShouldAllBe(a => a.GetProperty("maskedIban").GetString()!.Length == 4);
        listed.ShouldNotContain(DemoSessionPrefix);
        factory.Logs.Lines.ShouldNotContain(l => l.Contains(DemoSessionPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reused_state_is_refused()
    {
        var api = await factory.OwnerAsync();
        var consent = await StartAsync(api, "Demo reused state");
        (await api.PostAsync("/api/banks/callback", new { code = consent.Code, state = consent.State }))
            .EnsureSuccessStatusCode();

        var again = await api.PostAsync("/api/banks/callback", new { code = consent.Code, state = consent.State });

        again.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_wrong_state_is_refused()
    {
        var api = await factory.OwnerAsync();
        var consent = await StartAsync(api, "Demo wrong state");

        var response = await api.PostAsync("/api/banks/callback",
            new { code = consent.Code, state = consent.State + "x" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_expired_state_is_refused()
    {
        var api = await factory.OwnerAsync();
        var consent = await StartAsync(api, "Demo expired state");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
            await db.BankConnections.Where(c => c.Id == consent.Id).ExecuteUpdateAsync(s =>
                s.SetProperty(c => c.ConsentStateExpiresAtUtc, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        var response = await api.PostAsync("/api/banks/callback", new { code = consent.Code, state = consent.State });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var listed = await api.Http.GetStringAsync("/api/banks/connections");
        listed.ShouldNotContain(consent.Id.ToString());
    }

    [Fact]
    public async Task Mapping_an_account_to_a_new_app_account_syncs_it_into_the_inbox_at_once()
    {
        var api = await factory.OwnerAsync();
        var connectionId = await LinkAsync(api, "Demo map new");
        var current = Account(await api.Http.GetStringAsync("/api/banks/connections"), connectionId, "Conta Demo");
        var syncFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30);

        var mapped = await api.PutAsync($"/api/banks/accounts/{current.GetProperty("id").GetGuid()}",
            new { createAccount = new { name = "Demo current (new)", type = "Bank" }, syncFrom });

        mapped.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var after = Account(await api.Http.GetStringAsync("/api/banks/connections"), connectionId, "Conta Demo");
        var appAccount = after.GetProperty("appAccountId").GetGuid();
        after.GetProperty("syncFrom").GetString().ShouldBe(syncFrom.ToString("yyyy-MM-dd"));
        var account = (await api.GetJsonAsync("/api/accounts")).EnumerateArray()
            .Single(a => a.GetProperty("id").GetGuid() == appAccount);
        account.GetProperty("name").GetString().ShouldBe("Demo current (new)");
        account.GetProperty("currency").GetString().ShouldBe("EUR");
        (await WaitForMovementsAsync(appAccount)).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Mapping_an_account_to_an_existing_app_account_keeps_it()
    {
        var api = await factory.OwnerAsync();
        var existing = await api.CreateAsync("/api/accounts",
            new { name = "Demo existing account", kind = "Bank", currency = "EUR", openingBalance = 100m });
        var connectionId = await LinkAsync(api, "Demo map existing");
        var savings = Account(await api.Http.GetStringAsync("/api/banks/connections"), connectionId, "Poupança Demo");

        var mapped = await api.PutAsync($"/api/banks/accounts/{savings.GetProperty("id").GetGuid()}",
            new { appAccountId = existing });

        mapped.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Account(await api.Http.GetStringAsync("/api/banks/connections"), connectionId, "Poupança Demo")
            .GetProperty("appAccountId").GetGuid().ShouldBe(existing);
        (await WaitForMovementsAsync(existing)).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_mapping_needs_exactly_one_target_and_a_known_account()
    {
        var api = await factory.OwnerAsync();
        var connectionId = await LinkAsync(api, "Demo map invalid");
        var link = Account(await api.Http.GetStringAsync("/api/banks/connections"), connectionId, "Conta Demo")
            .GetProperty("id").GetGuid();

        var neither = await api.PutAsync($"/api/banks/accounts/{link}", new { });
        var unknown = await api.PutAsync($"/api/banks/accounts/{link}", new { appAccountId = Guid.NewGuid() });
        var future = await api.PutAsync($"/api/banks/accounts/{link}", new
        {
            createAccount = new { name = "Too late", type = "Bank" },
            syncFrom = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2),
        });

        neither.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        future.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_connection_can_be_renamed_paused_and_resumed_and_a_paused_one_does_not_sync()
    {
        var api = await factory.OwnerAsync();
        var id = await LinkAsync(api, "Demo upkeep");

        var renamed = await api.Http.PatchAsJsonAsync($"/api/banks/connections/{id}",
            new { displayName = "Demo renamed", paused = true }, ApiClient.Json);
        var pausedSync = await api.PostAsync($"/api/banks/connections/{id}/sync", new { });
        var paused = Connection(await api.Http.GetStringAsync("/api/banks/connections"), id);
        var resumed = await api.Http.PatchAsJsonAsync($"/api/banks/connections/{id}", new { paused = false },
            ApiClient.Json);
        var sync = await api.PostAsync($"/api/banks/connections/{id}/sync", new { });

        renamed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        paused.GetProperty("displayName").GetString().ShouldBe("Demo renamed");
        paused.GetProperty("status").GetString().ShouldBe("Paused");
        pausedSync.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        resumed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        sync.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Renewing_sends_the_owner_back_to_the_bank_and_keeps_the_same_connection()
    {
        var api = await factory.OwnerAsync();
        var id = await LinkAsync(api, "Demo renew");

        var renew = await api.PostAsync($"/api/banks/connections/{id}/renew", new { });
        await ApiClient.EnsureAsync(renew);
        var redirect = new Uri((await renew.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("redirectUrl")
            .GetString()!);
        var query = HttpUtility.ParseQueryString(redirect.Query);
        var completed = await api.PostAsync("/api/banks/callback", new { code = query["code"], state = query["state"] });

        completed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await completed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().ShouldBe(id);
        Connection(await api.Http.GetStringAsync("/api/banks/connections"), id)
            .GetProperty("accounts").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task A_lapsed_consent_refuses_a_manual_sync_and_needs_attention_at_once()
    {
        var api = await factory.OwnerAsync();
        var id = await LinkAsync(api, "Demo lapsed");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
            var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
            await db.BankConnections.Where(c => c.Id == id).ExecuteUpdateAsync(s =>
                s.SetProperty(c => c.ConsentExpiresOn, yesterday));
        }

        var sync = await api.PostAsync($"/api/banks/connections/{id}/sync", new { });

        sync.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var after = Connection(await api.Http.GetStringAsync("/api/banks/connections"), id);
        after.GetProperty("status").GetString().ShouldBe("NeedsAttention");
        after.GetProperty("lastSync").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_paused_connection_still_reminds_of_its_expiring_consent()
    {
        var api = await factory.OwnerAsync();
        var id = await LinkAsync(api, "Demo paused expiring");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
            var inTenDays = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);
            await db.BankConnections.Where(c => c.Id == id).ExecuteUpdateAsync(s =>
                s.SetProperty(c => c.ConsentExpiresOn, inTenDays));
        }

        await ApiClient.EnsureAsync(await api.Http.PatchAsJsonAsync($"/api/banks/connections/{id}",
            new { paused = true }, ApiClient.Json));

        var notifications = await api.GetJsonAsync("/api/notifications");
        var reasons = notifications.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("id").GetString()!.StartsWith($"bank:{id}:", StringComparison.Ordinal))
            .Select(i => i.GetProperty("args").GetProperty("reason").GetString());
        reasons.ShouldBe(["expiring"]);
    }

    [Fact]
    public async Task Mapping_an_account_again_takes_its_inbox_items_along()
    {
        var api = await factory.OwnerAsync();
        var id = await LinkAsync(api, "Demo map again");
        var link = Account(await api.Http.GetStringAsync("/api/banks/connections"), id, "Poupança Demo")
            .GetProperty("id").GetGuid();
        var old = await api.CreateAsync("/api/accounts",
            new { name = "Demo map again old", kind = "Bank", currency = "EUR", openingBalance = 0m });
        var target = await api.CreateAsync("/api/accounts",
            new { name = "Demo map again new", kind = "Bank", currency = "EUR", openingBalance = 0m });
        await ApiClient.EnsureAsync(await api.PutAsync($"/api/banks/accounts/{link}", new { appAccountId = old }));
        var before = await WaitForMovementsAsync(old);
        before.ShouldBeGreaterThan(0);
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/accounts/{old}/archive", new { }));

        await ApiClient.EnsureAsync(await api.PutAsync($"/api/banks/accounts/{link}", new { appAccountId = target }));

        (await api.GetJsonAsync($"/api/inbox?accountId={old}")).GetArrayLength().ShouldBe(0);
        (await WaitForMovementsAsync(target)).ShouldBe(before);
    }

    [Fact]
    public async Task Removing_a_connection_keeps_confirmed_transactions()
    {
        var api = await factory.OwnerAsync();
        var id = await LinkAsync(api, "Demo remove");
        var link = Account(await api.Http.GetStringAsync("/api/banks/connections"), id, "Conta Demo")
            .GetProperty("id").GetGuid();
        await ApiClient.EnsureAsync(await api.PutAsync($"/api/banks/accounts/{link}",
            new { createAccount = new { name = "Demo removed bank", type = "Bank" } }));
        var appAccount = Account(await api.Http.GetStringAsync("/api/banks/connections"), id, "Conta Demo")
            .GetProperty("appAccountId").GetGuid();
        await WaitForMovementsAsync(appAccount);
        var item = (await api.GetJsonAsync($"/api/inbox?accountId={appAccount}")).EnumerateArray()
            .First(i => i.GetProperty("direction").GetString() == "Out");
        var category = (await api.GetAsync<JsonElement[]>("/api/categories"))
            .First(c => c.GetProperty("type").GetString() == "Expense").GetProperty("id").GetGuid();
        var confirmed = await api.PostAsync($"/api/inbox/{item.GetProperty("id").GetGuid()}/confirm",
            new { categoryId = category });
        await ApiClient.EnsureAsync(confirmed);
        var transactionId = (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId")
            .GetGuid();

        var removed = await api.Http.DeleteAsync($"/api/banks/connections/{id}");

        removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await api.Http.GetStringAsync("/api/banks/connections")).ShouldNotContain(id.ToString());
        using var scope = factory.Services.CreateScope();
        var finance = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        (await finance.Transactions.AnyAsync(t => t.Id == transactionId)).ShouldBeTrue();
        var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
        (await db.BankAccounts.AnyAsync(a => a.ConnectionId == id)).ShouldBeFalse();
    }

    private static async Task<Consent> StartAsync(ApiClient api, string displayName)
    {
        var response = await api.PostAsync("/api/banks/connections",
            new { bank = DemoBankProvider.BankName, country = "PT", displayName });
        await ApiClient.EnsureAsync(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var redirect = new Uri(body.GetProperty("redirectUrl").GetString()!);
        var query = HttpUtility.ParseQueryString(redirect.Query);
        return new Consent(body.GetProperty("id").GetGuid(), query["code"]!, query["state"]!, redirect);
    }

    private static async Task<Guid> LinkAsync(ApiClient api, string displayName)
    {
        var consent = await StartAsync(api, displayName);
        await ApiClient.EnsureAsync(await api.PostAsync("/api/banks/callback",
            new { code = consent.Code, state = consent.State }));
        return consent.Id;
    }

    private static JsonElement Connection(string listed, Guid id) =>
        JsonDocument.Parse(listed).RootElement.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id);

    private static JsonElement Account(string listed, Guid connectionId, string name) =>
        Connection(listed, connectionId).GetProperty("accounts").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == name);

    private async Task<int> WaitForMovementsAsync(Guid appAccount)
    {
        var deadline = DateTime.UtcNow + SyncWait;
        while (true)
        {
            using var scope = factory.Services.CreateScope();
            var finance = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
            var count = await finance.BankMovements.CountAsync(m => m.AccountId == appAccount);
            if (count > 0 || DateTime.UtcNow > deadline)
            {
                return count;
            }

            await Task.Delay(250);
        }
    }
}
