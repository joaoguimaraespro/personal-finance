using System.Net;
using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;

namespace Integration.Tests;

[Collection(ApiCollection.Name)]
public sealed class NewPersonShareTests(ApiFactory factory)
{
    private static readonly Guid Subscriptions = SystemCatalog.CategoryId("subscriptions");

    private static object Expense(Guid bank, decimal amount, params object[] shares) => new
    {
        type = "Expense", occurredOn = "2054-01-05", amount, accountId = bank, categoryId = Subscriptions,
        description = "Jantar", shares,
    };

    private static async Task<JsonElement[]> PeopleNamedAsync(ApiClient api, string name) =>
        (await api.GetAsync<JsonElement[]>("/api/accounts?includePeople=true&includeArchived=true"))
        .Where(a => string.Equals(a.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase)).ToArray();

    [Fact]
    public async Task One_save_creates_the_expense_the_share_and_the_person_and_the_name_is_reused_after()
    {
        var api = await factory.OwnerAsync();
        var bank = await api.CreateAsync("/api/accounts", new { name = "New person bank", kind = "Bank", currency = "EUR", openingBalance = 0m });

        var first = await api.CreateAsync("/api/transactions",
            Expense(bank, 30m, new { newPersonName = "Pessoa Partilha", amount = 10m }));

        var person = (await PeopleNamedAsync(api, "Pessoa Partilha")).ShouldHaveSingleItem();
        person.GetProperty("kind").GetString().ShouldBe("Person");
        person.GetProperty("balance").GetDecimal().ShouldBe(10m);
        var share = (await api.GetJsonAsync($"/api/transactions/{first}")).GetProperty("shares").EnumerateArray().ShouldHaveSingleItem();
        share.GetProperty("personId").GetGuid().ShouldBe(person.GetProperty("id").GetGuid());

        await api.CreateAsync("/api/transactions",
            Expense(bank, 30m, new { newPersonName = "  pessoa partilha ", amount = 5m }));

        (await PeopleNamedAsync(api, "Pessoa Partilha")).ShouldHaveSingleItem()
            .GetProperty("balance").GetDecimal().ShouldBe(15m);
    }

    [Fact]
    public async Task A_name_of_an_archived_person_restores_them()
    {
        var api = await factory.OwnerAsync();
        var bank = await api.CreateAsync("/api/accounts", new { name = "Archived name bank", kind = "Bank", currency = "EUR", openingBalance = 0m });
        var person = await api.CreateAsync("/api/accounts", new { name = "Pessoa Arquivada", kind = "Person", currency = "EUR", openingBalance = 0m });
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/accounts/{person}/archive", new { }));

        await api.CreateAsync("/api/transactions",
            Expense(bank, 30m, new { newPersonName = "pessoa arquivada", amount = 10m }));

        (await api.GetJsonAsync("/api/sharing")).GetProperty("people").EnumerateArray()
            .Count(p => p.GetProperty("id").GetGuid() == person).ShouldBe(1);
    }

    [Fact]
    public async Task An_expense_that_fails_leaves_no_person()
    {
        var api = await factory.OwnerAsync();
        var bank = await api.CreateAsync("/api/accounts", new { name = "Failing share bank", kind = "Bank", currency = "EUR", openingBalance = 0m });

        (await api.PostAsync("/api/transactions",
                Expense(bank, 10m, new { newPersonName = "Pessoa Falhada", amount = 11m })))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await PeopleNamedAsync(api, "Pessoa Falhada")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Editing_an_expense_can_add_someone_new()
    {
        var api = await factory.OwnerAsync();
        var bank = await api.CreateAsync("/api/accounts", new { name = "Edited share bank", kind = "Bank", currency = "EUR", openingBalance = 0m });
        var expense = await api.CreateAsync("/api/transactions", Expense(bank, 30m));

        await ApiClient.EnsureAsync(await api.PutAsync($"/api/transactions/{expense}",
            Expense(bank, 30m, new { newPersonName = "Pessoa Editada", amount = 10m })));

        (await PeopleNamedAsync(api, "Pessoa Editada")).ShouldHaveSingleItem()
            .GetProperty("balance").GetDecimal().ShouldBe(10m);
    }
}
