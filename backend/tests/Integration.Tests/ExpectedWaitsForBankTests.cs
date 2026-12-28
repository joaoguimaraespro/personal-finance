using System.Net;
using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;

namespace Integration.Tests;

/// <summary>Recurring entries on an account a bank feeds wait for their movement instead of asking the owner.</summary>
[Collection(ApiCollection.Name)]
public sealed class ExpectedWaitsForBankTests(ApiFactory factory)
{
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static Task<Guid> AccountAsync(ApiClient api, string name, string kind = "Bank") =>
        api.CreateAsync("/api/accounts", new { name, kind, currency = "EUR", openingBalance = 0m });

    private static async Task<JsonElement> EntryAsync(ApiClient api, Guid account, string name, DateOnly due)
    {
        var id = await api.CreateAsync("/api/recurring", new
        {
            name,
            type = "Expense",
            amount = 42m,
            accountId = account,
            frequency = "Yearly",
            dayOfMonth = due.Day,
            startOn = due.ToString("yyyy-MM-dd"),
            categoryId = SystemCatalog.CategoryId("subscriptions"),
        });
        return await OfAsync(api, id);
    }

    private static async Task<JsonElement> OfAsync(ApiClient api, Guid recurring) =>
        (await api.GetAsync<JsonElement[]>("/api/expected"))
        .Single(e => e.GetProperty("recurringTransactionId").GetGuid() == recurring);

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();

    private static string State(JsonElement e) => e.GetProperty("state").GetString()!;

    private static async Task<bool> IsNotifiedAsync(ApiClient api, Guid expected) =>
        (await api.GetJsonAsync("/api/notifications")).GetProperty("items").EnumerateArray()
        .Any(i => i.GetProperty("id").GetString() == $"recurring:{expected}");

    [Fact]
    public async Task Due_today_it_waits_quietly_and_cannot_be_confirmed_by_hand()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Waits bank");
        await BankFeedSeed.FeedAsync(factory, account);
        var entry = await EntryAsync(api, account, "Waits today", Today);

        State(entry).ShouldBe("WaitingForBank");
        (await IsNotifiedAsync(api, Id(entry))).ShouldBeFalse();
        var refused = await api.PostAsync($"/api/expected/{Id(entry)}/confirm", new { });

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("Expected.WaitsForBank");
        (await api.GetJsonAsync($"/api/transactions?accountId={account}")).GetProperty("total").GetInt32().ShouldBe(0);
        (await api.PostAsync($"/api/expected/{Id(entry)}/skip", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task After_the_window_it_is_not_seen_and_can_be_recorded_by_hand()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Not seen bank");
        await BankFeedSeed.FeedAsync(factory, account, DateTimeOffset.UtcNow);
        var lastDay = await EntryAsync(api, account, "Last day of the window", Today.AddDays(-5));
        var late = await EntryAsync(api, account, "Not seen", Today.AddDays(-6));

        State(lastDay).ShouldBe("WaitingForBank");
        State(late).ShouldBe("NotSeen");
        late.GetProperty("bankLastReadOn").GetString().ShouldBe(Today.ToString("yyyy-MM-dd"));
        (await IsNotifiedAsync(api, Id(late))).ShouldBeTrue();
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/expected/{Id(late)}/confirm", new { }));
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/expected/{Id(lastDay)}/skip", new { }));
        (await api.GetJsonAsync($"/api/transactions?accountId={account}")).GetProperty("total").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Late_but_with_its_movement_in_the_inbox_it_is_confirmed_there()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Arrived bank");
        await BankFeedSeed.FeedAsync(factory, account);
        var entry = await EntryAsync(api, account, "Arrived late look", Today.AddDays(-9));
        State(entry).ShouldBe("NotSeen");

        await BankFeedSeed.BringAsync(factory, account, "arrived-1", -42m, Today.AddDays(-9), "ARRIVED LOJA");

        State(await OfAsync(api, entry.GetProperty("recurringTransactionId").GetGuid())).ShouldBe("WaitingForBank");
        (await IsNotifiedAsync(api, Id(entry))).ShouldBeFalse();
        (await api.PostAsync($"/api/expected/{Id(entry)}/confirm", new { })).StatusCode
            .ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Cash_keeps_its_flow_and_pausing_the_bank_brings_it_back()
    {
        var api = await factory.OwnerAsync();
        var cash = await AccountAsync(api, "Waits cash", "Cash");
        var bank = await AccountAsync(api, "Waits paused bank");
        var connection = await BankFeedSeed.FeedAsync(factory, bank);
        var fromCash = await EntryAsync(api, cash, "Cash entry", Today);
        var fromBank = await EntryAsync(api, bank, "Paused entry", Today);

        State(fromCash).ShouldBe("ToConfirm");
        (await IsNotifiedAsync(api, Id(fromCash))).ShouldBeTrue();
        State(fromBank).ShouldBe("WaitingForBank");

        await BankFeedSeed.PauseAsync(factory, connection);

        State(await OfAsync(api, fromBank.GetProperty("recurringTransactionId").GetGuid())).ShouldBe("ToConfirm");
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/expected/{Id(fromBank)}/confirm", new { }));
    }

    [Fact]
    public async Task Paid_from_another_account_it_can_be_confirmed()
    {
        var api = await factory.OwnerAsync();
        var bank = await AccountAsync(api, "Waits elsewhere bank");
        var cash = await AccountAsync(api, "Waits elsewhere cash", "Cash");
        await BankFeedSeed.FeedAsync(factory, bank);
        var entry = await EntryAsync(api, bank, "Paid in cash", Today);

        (await api.PostAsync($"/api/expected/{Id(entry)}/confirm", new { accountId = cash })).StatusCode
            .ShouldBe(HttpStatusCode.OK);
    }
}
