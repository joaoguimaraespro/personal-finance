using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;

namespace Integration.Tests;

[Collection(ApiCollection.Name)]
public sealed class TemporaryPeopleTests(ApiFactory factory)
{
    private static readonly Guid Subscriptions = SystemCatalog.CategoryId("subscriptions");

    private static object Expense(Guid bank, params object[] shares) => new
    {
        type = "Expense", occurredOn = "2058-04-05", amount = 30m, accountId = bank, categoryId = Subscriptions,
        description = "Jantar", shares,
    };

    private static Task<Guid> BankAsync(ApiClient api, string name) => api.CreateAsync("/api/accounts",
        new { name, kind = "Bank", currency = "EUR", openingBalance = 0m });

    private static async Task<JsonElement> PersonAsync(ApiClient api, string name) =>
        (await api.GetAsync<JsonElement[]>("/api/accounts?includePeople=true&includeArchived=true"))
        .Single(a => a.GetProperty("name").GetString() == name);

    private static async Task<bool> ArchivedAsync(ApiClient api, string name) =>
        (await PersonAsync(api, name)).GetProperty("archived").GetBoolean();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Paying_everything_back_archives_a_one_off_person(bool intoAnAccount)
    {
        var api = await factory.OwnerAsync();
        var name = $"Pessoa Saldada {intoAnAccount}";
        var bank = await BankAsync(api, $"Settle bank {intoAnAccount}");
        await api.CreateAsync("/api/transactions", Expense(bank, new { newPersonName = name, amount = 10m }));
        var person = (await PersonAsync(api, name)).GetProperty("id").GetGuid();
        async Task SettleAsync(decimal amount) => await ApiClient.EnsureAsync(await api.PostAsync(
            $"/api/sharing/{person}/settle",
            new { direction = "received", accountId = intoAnAccount ? bank : (Guid?)null, amount, on = "2058-04-06" }));

        await SettleAsync(4m);
        (await ArchivedAsync(api, name)).ShouldBeFalse();

        await SettleAsync(6m);
        (await ArchivedAsync(api, name)).ShouldBeTrue();
    }

    [Fact]
    public async Task Deleting_the_only_shared_expense_archives_them_and_restoring_it_brings_them_back()
    {
        var api = await factory.OwnerAsync();
        var bank = await BankAsync(api, "Deleted share bank");
        var expense = await api.CreateAsync("/api/transactions",
            Expense(bank, new { newPersonName = "Pessoa Apagada", amount = 10m }));

        (await api.Http.DeleteAsync($"/api/transactions/{expense}")).EnsureSuccessStatusCode();
        (await ArchivedAsync(api, "Pessoa Apagada")).ShouldBeTrue();

        await ApiClient.EnsureAsync(await api.PostAsync($"/api/transactions/{expense}/restore", new { }));
        (await ArchivedAsync(api, "Pessoa Apagada")).ShouldBeFalse();
    }

    [Fact]
    public async Task Editing_the_share_away_archives_them_and_editing_it_back_restores_them()
    {
        var api = await factory.OwnerAsync();
        var bank = await BankAsync(api, "Edited away bank");
        var expense = await api.CreateAsync("/api/transactions",
            Expense(bank, new { newPersonName = "Pessoa Retirada", amount = 10m }));

        await ApiClient.EnsureAsync(await api.PutAsync($"/api/transactions/{expense}", Expense(bank)));
        (await ArchivedAsync(api, "Pessoa Retirada")).ShouldBeTrue();

        await ApiClient.EnsureAsync(await api.PutAsync($"/api/transactions/{expense}",
            Expense(bank, new { newPersonName = "Pessoa Retirada", amount = 10m })));
        var person = await PersonAsync(api, "Pessoa Retirada");
        person.GetProperty("archived").GetBoolean().ShouldBeFalse();
        person.GetProperty("balance").GetDecimal().ShouldBe(10m);
    }

    [Fact]
    public async Task Deleting_the_payment_brings_an_archived_person_back()
    {
        var api = await factory.OwnerAsync();
        var bank = await BankAsync(api, "Undone payment bank");
        await api.CreateAsync("/api/transactions", Expense(bank, new { newPersonName = "Pessoa Reposta", amount = 10m }));
        var person = (await PersonAsync(api, "Pessoa Reposta")).GetProperty("id").GetGuid();
        var payment = await api.CreateAsync($"/api/sharing/{person}/settle",
            new { direction = "received", accountId = bank, amount = 10m, on = "2058-04-06" });
        (await ArchivedAsync(api, "Pessoa Reposta")).ShouldBeTrue();

        (await api.Http.DeleteAsync($"/api/transactions/{payment}")).EnsureSuccessStatusCode();

        (await ArchivedAsync(api, "Pessoa Reposta")).ShouldBeFalse();
    }

    [Fact]
    public async Task Deleting_the_account_that_paid_archives_them()
    {
        var api = await factory.OwnerAsync();
        var bank = await BankAsync(api, "Throwaway bank");
        await api.CreateAsync("/api/transactions", Expense(bank, new { newPersonName = "Pessoa Sem Conta", amount = 10m }));
        (await ArchivedAsync(api, "Pessoa Sem Conta")).ShouldBeFalse();

        (await api.Http.DeleteAsync($"/api/accounts/{bank}")).EnsureSuccessStatusCode();

        var person = await PersonAsync(api, "Pessoa Sem Conta");
        person.GetProperty("balance").GetDecimal().ShouldBe(0m);
        person.GetProperty("archived").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Deleting_the_account_that_received_the_payment_brings_them_back()
    {
        var api = await factory.OwnerAsync();
        var paying = await BankAsync(api, "Paying bank");
        var receiving = await BankAsync(api, "Receiving bank");
        await api.CreateAsync("/api/transactions", Expense(paying, new { newPersonName = "Pessoa Devolvida", amount = 10m }));
        var person = (await PersonAsync(api, "Pessoa Devolvida")).GetProperty("id").GetGuid();
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/sharing/{person}/settle",
            new { direction = "received", accountId = receiving, amount = 10m, on = "2058-04-06" }));
        (await ArchivedAsync(api, "Pessoa Devolvida")).ShouldBeTrue();

        (await api.Http.DeleteAsync($"/api/accounts/{receiving}")).EnsureSuccessStatusCode();

        var after = await PersonAsync(api, "Pessoa Devolvida");
        after.GetProperty("balance").GetDecimal().ShouldBe(10m);
        after.GetProperty("archived").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task A_permanent_person_at_zero_stays_active()
    {
        var api = await factory.OwnerAsync();
        var bank = await BankAsync(api, "Permanent person bank");
        var person = await api.CreateAsync("/api/accounts", new { name = "Pessoa Permanente", kind = "Person", currency = "EUR", openingBalance = 0m });
        await api.CreateAsync("/api/transactions", Expense(bank, new { personId = person, amount = 10m }));

        await ApiClient.EnsureAsync(await api.PostAsync($"/api/sharing/{person}/settle",
            new { direction = "received", accountId = bank, amount = 10m, on = "2058-04-06" }));

        (await ArchivedAsync(api, "Pessoa Permanente")).ShouldBeFalse();
    }
}
