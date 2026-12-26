using System.Net;
using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;

namespace Integration.Tests;

[Collection(ApiCollection.Name)]
public sealed class TemporaryPeopleEndpointTests(ApiFactory factory)
{
    private static readonly Guid Subscriptions = SystemCatalog.CategoryId("subscriptions");

    private static Task<Guid> BankAsync(ApiClient api, string name) => api.CreateAsync("/api/accounts",
        new { name, kind = "Bank", currency = "EUR", openingBalance = 0m });

    private static Task<Guid> ShareWithAsync(ApiClient api, Guid bank, string name) => api.CreateAsync("/api/transactions", new
    {
        type = "Expense", occurredOn = "2054-03-05", amount = 30m, accountId = bank, categoryId = Subscriptions,
        shares = new[] { new { newPersonName = name, amount = 10m } },
    });

    private static async Task<JsonElement> InSharingAsync(ApiClient api, string name) =>
        (await api.GetJsonAsync("/api/sharing")).GetProperty("people").EnumerateArray()
        .Single(p => p.GetProperty("name").GetString() == name);

    private static async Task<JsonElement> InAccountsAsync(ApiClient api, string name) =>
        (await api.GetAsync<JsonElement[]>("/api/accounts?includePeople=true"))
        .Single(a => a.GetProperty("name").GetString() == name);

    [Fact]
    public async Task Sharing_and_the_accounts_list_say_who_is_temporary()
    {
        var api = await factory.OwnerAsync();
        await ShareWithAsync(api, await BankAsync(api, "Flagged bank"), "Pessoa Temporária");
        await api.CreateAsync("/api/accounts", new { name = "Pessoa Fixa", kind = "Person", currency = "EUR", openingBalance = 0m });

        (await InSharingAsync(api, "Pessoa Temporária")).GetProperty("isTemporary").GetBoolean().ShouldBeTrue();
        (await InSharingAsync(api, "Pessoa Fixa")).GetProperty("isTemporary").GetBoolean().ShouldBeFalse();
        (await InAccountsAsync(api, "Pessoa Temporária")).GetProperty("isTemporary").GetBoolean().ShouldBeTrue();
        (await InAccountsAsync(api, "Pessoa Fixa")).GetProperty("isTemporary").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Keeping_a_person_makes_them_permanent_even_after_settling()
    {
        var api = await factory.OwnerAsync();
        await ShareWithAsync(api, await BankAsync(api, "Keep bank"), "Pessoa Mantida");
        var person = (await InSharingAsync(api, "Pessoa Mantida")).GetProperty("id").GetGuid();

        (await api.PostAsync($"/api/sharing/{person}/keep", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await InSharingAsync(api, "Pessoa Mantida")).GetProperty("isTemporary").GetBoolean().ShouldBeFalse();
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/sharing/{person}/settle",
            new { direction = "received", accountId = (Guid?)null, amount = 10m, on = "2054-03-06" }));
        (await InSharingAsync(api, "Pessoa Mantida")).GetProperty("balance").GetDecimal().ShouldBe(0m);
    }

    [Fact]
    public async Task Keeping_something_that_is_not_a_person_is_not_found()
    {
        var api = await factory.OwnerAsync();
        var bank = await BankAsync(api, "Not a person bank");

        (await api.PostAsync($"/api/sharing/{bank}/keep", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await api.PostAsync($"/api/sharing/{Guid.NewGuid()}/keep", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
