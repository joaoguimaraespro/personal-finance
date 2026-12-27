using System.Text.Json;
using Finance.Domain;

namespace Integration.Tests.Infrastructure;

/// <summary>Accounts, recurring entries and people as the owner sets them up, and what the inbox says about them.</summary>
public sealed class InboxScenario(ApiFactory factory, ApiClient api)
{
    public static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    public ApiClient Api { get; } = api;

    public static async Task<InboxScenario> StartAsync(ApiFactory factory) => new(factory, await factory.OwnerAsync());

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd");

    public async Task<Guid> BankAsync(string name, bool fed = true)
    {
        var id = await Api.CreateAsync("/api/accounts",
            new { name, kind = "Bank", currency = "EUR", openingBalance = 0m });
        if (fed)
        {
            await BankFeedSeed.FeedAsync(factory, id);
        }

        return id;
    }

    /// <summary>A recurring item due once a year on <paramref name="due"/>. Returns its pending entry.</summary>
    public async Task<Guid> EntryAsync(Guid account, string name, decimal amount, DateOnly due, string type = "Expense",
        string? category = "subscriptions", Guid? counter = null, object? splits = null, object? shares = null,
        string frequency = "Yearly")
    {
        var recurring = await Api.CreateAsync("/api/recurring", new
        {
            name,
            type,
            amount,
            accountId = account,
            counterAccountId = counter,
            frequency,
            startOn = Iso(due),
            categoryId = category is null ? (Guid?)null : SystemCatalog.CategoryId(category),
            splits,
            shares,
        });
        return (await Api.GetAsync<JsonElement[]>("/api/expected"))
            .First(e => e.GetProperty("recurringTransactionId").GetGuid() == recurring).GetProperty("id").GetGuid();
    }

    /// <summary>A person who owes <paramref name="balance"/> (negative: the owner owes them).</summary>
    public Task<Guid> PersonAsync(string name, decimal balance) => Api.CreateAsync("/api/accounts",
        new { name, kind = "Person", currency = "EUR", openingBalance = balance });

    /// <summary>A movement reaches the inbox. Returns its item.</summary>
    public async Task<JsonElement> BringAsync(Guid account, string identity, decimal signed, string counterparty,
        DateOnly? on = null)
    {
        await BankFeedSeed.BringAsync(factory, account, identity, signed, on ?? Today, counterparty);
        return await ItemAsync(account, counterparty);
    }

    public async Task<JsonElement> ItemAsync(Guid account, string counterparty) =>
        (await Api.GetAsync<JsonElement[]>($"/api/inbox?accountId={account}"))
        .Single(i => i.GetProperty("counterparty").GetString() == counterparty);

    public async Task<int> WaitingAsync(Guid account) =>
        (await Api.GetAsync<JsonElement[]>($"/api/inbox?accountId={account}")).Length;

    public Task<HttpResponseMessage> ConfirmAsync(JsonElement item, object request) =>
        Api.PostAsync($"/api/inbox/{IdOf(item)}/confirm", request);

    public Task<HttpResponseMessage> ConfirmAllAsync(params JsonElement[] items) =>
        Api.PostAsync("/api/inbox/confirm-all", new { ids = items.Select(IdOf).ToList() });

    public async Task<JsonElement[]> TransactionsAsync(Guid account) =>
        [.. (await Api.GetJsonAsync($"/api/transactions?accountId={account}")).GetProperty("items").EnumerateArray()];

    public async Task<bool> IsPendingAsync(Guid entry) =>
        (await Api.GetAsync<JsonElement[]>("/api/expected")).Any(e => IdOf(e) == entry);

    public async Task<decimal?> OwedByAsync(Guid person) =>
        (await Api.GetJsonAsync("/api/sharing")).GetProperty("people").EnumerateArray()
        .Where(p => IdOf(p) == person).Select(p => (decimal?)p.GetProperty("balance").GetDecimal()).FirstOrDefault();

    public static Guid IdOf(JsonElement element) => element.GetProperty("id").GetGuid();
}
