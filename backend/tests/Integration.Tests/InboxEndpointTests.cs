using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Domain.Inbox;
using Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>The inbox and rules API: behind the MFA session and anti-forgery, 409 on decided items, live counts.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxEndpointTests(ApiFactory factory)
{
    private static readonly Guid AnyId = Guid.NewGuid();

    private static readonly (string Method, string Url)[] AllRoutes =
    [
        ("GET", "/api/inbox"),
        ("GET", "/api/inbox/count"),
        ("GET", $"/api/inbox/{AnyId}/options"),
        ("POST", $"/api/inbox/{AnyId}/confirm"),
        ("POST", "/api/inbox/confirm-all"),
        ("POST", $"/api/inbox/{AnyId}/link"),
        ("POST", $"/api/inbox/{AnyId}/ignore"),
        ("POST", $"/api/inbox/{AnyId}/restore"),
        ("POST", $"/api/inbox/{AnyId}/unlink"),
        ("GET", "/api/inbox/settings"),
        ("PUT", "/api/inbox/settings"),
        ("GET", "/api/inbox/rules"),
        ("PUT", $"/api/inbox/rules/{AnyId}"),
        ("DELETE", $"/api/inbox/rules/{AnyId}"),
    ];

    public static TheoryData<string, string> Routes() => [.. AllRoutes];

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

    public static TheoryData<string, string> Mutations() => [.. AllRoutes.Where(r => r.Method != "GET")];

    [Theory]
    [MemberData(nameof(Mutations))]
    public async Task Mutations_need_the_csrf_header(string method, string url)
    {
        var handler = new CookieAndCsrfHandler();
        var owner = await factory.OwnerAsync(handler);
        handler.SendCsrfHeader = false;

        var response = await owner.Http.SendAsync(new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = JsonContent.Create(new { }),
        });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<(ApiClient Api, Guid Account)> InboxWithAsync(string name, params (string Id, decimal Amount,
        string Description)[] movements)
    {
        var api = await factory.OwnerAsync();
        var account = await api.CreateAsync("/api/accounts",
            new { name, kind = "Bank", currency = "EUR", openingBalance = 0m });
        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var batch = movements.Select(m => new IncomingMovement(new BankMovementDraft(m.Id, new DateOnly(2026, 12, 10),
            null, m.Amount, "EUR", MovementDirection.Out, m.Description, null), IsBooked: true)).ToList();
        (await inbox.AddAsync(new InboxBatch(account, DataSource.Bank, batch, new Dictionary<string, Guid>()),
            CancellationToken.None)).IsSuccess.ShouldBeTrue();
        return (api, account);
    }

    private static async Task<JsonElement[]> ItemsAsync(ApiClient api, Guid account, string state = "New") =>
        await api.GetAsync<JsonElement[]>($"/api/inbox?state={state}&accountId={account}");

    private static async Task<Guid> ExpenseCategoryAsync(ApiClient api) =>
        (await api.GetAsync<JsonElement[]>("/api/categories"))
        .First(c => c.GetProperty("type").GetString() == "Expense").GetProperty("id").GetGuid();

    [Fact]
    public async Task Count_and_notification_reflect_new_items()
    {
        var api = await factory.OwnerAsync();
        var before = (await api.GetJsonAsync("/api/inbox/count")).GetProperty("new").GetInt32();

        await InboxWithAsync("Inbox count bank", ("count-1", 3m, "LOJA CONTAR"), ("count-2", 4m, "LOJA CONTAR"));

        (await api.GetJsonAsync("/api/inbox/count")).GetProperty("new").GetInt32().ShouldBe(before + 2);
        var notifications = (await api.GetJsonAsync("/api/notifications")).GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("kind").GetString() == "InboxItems").ToList();
        var item = notifications.ShouldHaveSingleItem();
        item.GetProperty("args").GetProperty("count").GetInt32().ShouldBe(before + 2);
        item.GetProperty("link").GetString().ShouldBe("/inbox");
    }

    [Fact]
    public async Task Listing_shows_the_item_with_its_suggestion()
    {
        var (api, account) = await InboxWithAsync("Inbox list bank", ("list-1", 12.34m, "COMPRA 1234 LOJA LISTA"));

        var item = (await ItemsAsync(api, account)).ShouldHaveSingleItem();

        item.GetProperty("accountId").GetGuid().ShouldBe(account);
        item.GetProperty("bookedOn").GetString().ShouldBe("2026-12-10");
        item.GetProperty("amount").GetDecimal().ShouldBe(12.34m);
        item.GetProperty("direction").GetString().ShouldBe("Out");
        item.GetProperty("suggestedType").GetString().ShouldBe("Expense");
        item.GetProperty("suggestionSource").GetString().ShouldBe("None");
        item.GetProperty("duplicateCandidates").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Confirm_creates_the_transaction_and_a_second_confirm_is_a_conflict()
    {
        var (api, account) = await InboxWithAsync("Inbox confirm api bank", ("api-confirm", 8m, "LOJA API CONFIRMA"));
        var id = (await ItemsAsync(api, account)).Single().GetProperty("id").GetGuid();
        var category = await ExpenseCategoryAsync(api);

        var confirmed = await api.PostAsync($"/api/inbox/{id}/confirm", new { categoryId = category });

        confirmed.StatusCode.ShouldBe(HttpStatusCode.Created);
        var transactionId = (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId")
            .GetGuid();
        (await api.GetJsonAsync($"/api/transactions/{transactionId}")).GetProperty("source").GetString()
            .ShouldBe("Bank");
        (await ItemsAsync(api, account)).ShouldBeEmpty();
        (await api.PostAsync($"/api/inbox/{id}/confirm", new { categoryId = category })).StatusCode
            .ShouldBe(HttpStatusCode.Conflict);
        (await api.PostAsync($"/api/inbox/{id}/ignore", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Ignore_moves_the_item_to_the_ignored_list_and_restore_brings_it_back()
    {
        var (api, account) = await InboxWithAsync("Inbox ignore api bank", ("api-ignore", 1m, "LOJA API IGNORA"));
        var id = (await ItemsAsync(api, account)).Single().GetProperty("id").GetGuid();

        (await api.PostAsync($"/api/inbox/{id}/ignore", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ItemsAsync(api, account)).ShouldBeEmpty();
        (await ItemsAsync(api, account, "Ignored")).ShouldHaveSingleItem();

        (await api.PostAsync($"/api/inbox/{id}/restore", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ItemsAsync(api, account)).ShouldHaveSingleItem();
        (await api.PostAsync($"/api/inbox/{id}/restore", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_unknown_item_is_not_found() =>
        (await (await factory.OwnerAsync()).PostAsync($"/api/inbox/{Guid.NewGuid()}/ignore", new { })).StatusCode
        .ShouldBe(HttpStatusCode.NotFound);

    [Fact]
    public async Task Settings_start_off_and_can_be_turned_on()
    {
        var api = await factory.OwnerAsync();

        (await api.PutAsync("/api/inbox/settings", new { aiSuggestionsEnabled = true })).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        (await api.GetJsonAsync("/api/inbox/settings")).GetProperty("aiSuggestionsEnabled").GetBoolean()
            .ShouldBeTrue();

        (await api.PutAsync("/api/inbox/settings", new { aiSuggestionsEnabled = false })).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        (await api.GetJsonAsync("/api/inbox/settings")).GetProperty("aiSuggestionsEnabled").GetBoolean()
            .ShouldBeFalse();
    }

    [Fact]
    public async Task Matching_settings_are_saved_within_limits_and_kept_when_left_out()
    {
        var api = await factory.OwnerAsync();
        async Task<(decimal, int)> Stored()
        {
            var settings = await api.GetJsonAsync("/api/inbox/settings");
            return (settings.GetProperty("amountTolerancePercent").GetDecimal(),
                settings.GetProperty("matchWindowDays").GetInt32());
        }

        try
        {
            await ApiClient.EnsureAsync(await api.PutAsync("/api/inbox/settings",
                new { amountTolerancePercent = 12.5m, matchWindowDays = 3 }));
            (await Stored()).ShouldBe((12.5m, 3));

            await ApiClient.EnsureAsync(await api.PutAsync("/api/inbox/settings", new { aiSuggestionsEnabled = false }));
            (await Stored()).ShouldBe((12.5m, 3));

            (await api.PutAsync("/api/inbox/settings", new { matchWindowDays = 8 })).StatusCode
                .ShouldBe(HttpStatusCode.BadRequest);
            (await Stored()).ShouldBe((12.5m, 3));
        }
        finally
        {
            await api.PutAsync("/api/inbox/settings", new { amountTolerancePercent = 10m, matchWindowDays = 5 });
        }
    }

    [Fact]
    public async Task A_confirmation_creates_a_rule_the_owner_can_edit_and_delete()
    {
        var (api, account) = await InboxWithAsync("Inbox rules api bank", ("api-rule", 6m, "LOJA API REGRA"));
        var id = (await ItemsAsync(api, account)).Single().GetProperty("id").GetGuid();
        var categories = (await api.GetAsync<JsonElement[]>("/api/categories"))
            .Where(c => c.GetProperty("type").GetString() == "Expense").Select(c => c.GetProperty("id").GetGuid())
            .Take(2).ToList();
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/inbox/{id}/confirm", new { categoryId = categories[0] }));

        var rule = (await api.GetAsync<JsonElement[]>("/api/inbox/rules"))
            .Single(r => r.GetProperty("merchantKey").GetString() == "LOJA API REGRA");
        rule.GetProperty("hits").GetInt32().ShouldBe(1);
        var ruleId = rule.GetProperty("id").GetGuid();

        (await api.PutAsync($"/api/inbox/rules/{ruleId}", new { type = "Expense", categoryId = categories[1] }))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await api.GetAsync<JsonElement[]>("/api/inbox/rules"))
            .Single(r => r.GetProperty("id").GetGuid() == ruleId).GetProperty("categoryId").GetGuid()
            .ShouldBe(categories[1]);
        (await api.PutAsync($"/api/inbox/rules/{ruleId}", new { type = "Income", categoryId = categories[1] }))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await api.Http.DeleteAsync($"/api/inbox/rules/{ruleId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await api.GetAsync<JsonElement[]>("/api/inbox/rules"))
            .ShouldNotContain(r => r.GetProperty("id").GetGuid() == ruleId);
        (await api.Http.DeleteAsync($"/api/inbox/rules/{ruleId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_edited_rule_changes_the_suggestion_of_items_already_waiting()
    {
        var (api, account) = await InboxWithAsync("Inbox rule edit api bank",
            ("api-edit-1", 6m, "LOJA API EDITA"), ("api-edit-2", 7m, "LOJA API EDITA"));
        var categories = (await api.GetAsync<JsonElement[]>("/api/categories"))
            .Where(c => c.GetProperty("type").GetString() == "Expense").Select(c => c.GetProperty("id").GetGuid())
            .Take(2).ToList();
        var first = (await ItemsAsync(api, account))[0].GetProperty("id").GetGuid();
        await ApiClient.EnsureAsync(
            await api.PostAsync($"/api/inbox/{first}/confirm", new { categoryId = categories[0] }));
        var ruleId = (await api.GetAsync<JsonElement[]>("/api/inbox/rules"))
            .Single(r => r.GetProperty("merchantKey").GetString() == "LOJA API EDITA").GetProperty("id").GetGuid();

        await ApiClient.EnsureAsync(
            await api.PutAsync($"/api/inbox/rules/{ruleId}", new { type = "Expense", categoryId = categories[1] }));

        var waiting = (await ItemsAsync(api, account)).Single();
        waiting.GetProperty("suggestedCategoryId").GetGuid().ShouldBe(categories[1]);
        waiting.GetProperty("suggestionSource").GetString().ShouldBe("Rule");
    }

    [Fact]
    public async Task Link_answers_409_when_the_transaction_is_already_linked()
    {
        var (api, account) = await InboxWithAsync("Inbox link api bank",
            ("api-link-1", 5m, "LOJA API LIGA"), ("api-link-2", 5.5m, "LOJA API LIGA"));
        var category = await ExpenseCategoryAsync(api);
        var transaction = await api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = "2026-11-01",
            amount = 99m,
            currency = "EUR",
            accountId = account,
            categoryId = category,
        });
        var ids = (await ItemsAsync(api, account)).Select(i => i.GetProperty("id").GetGuid()).ToList();

        (await api.PostAsync($"/api/inbox/{ids[0]}/link", new { transactionId = transaction })).StatusCode
            .ShouldBe(HttpStatusCode.NoContent);
        (await api.PostAsync($"/api/inbox/{ids[1]}/link", new { transactionId = transaction })).StatusCode
            .ShouldBe(HttpStatusCode.Conflict);
    }
}
