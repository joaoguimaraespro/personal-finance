using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;
using static Integration.Tests.Infrastructure.InboxScenario;

namespace Integration.Tests;

/// <summary>Money from someone who owes the owner, or to someone the owner owes, settles that balance.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxPersonPaymentTests(ApiFactory factory)
{
    private static Task<HttpResponseMessage> SettleAsync(InboxScenario s, JsonElement item, Guid person) =>
        s.ConfirmAsync(item, new { type = "Transfer", counterAccountId = person });

    private static async Task<(Guid Expense, Guid Person)> ShareWithSomeoneNewAsync(InboxScenario s, Guid bank,
        string name, decimal owes)
    {
        var expense = await s.Api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = Iso(Today.AddDays(-20)),
            amount = owes * 2,
            accountId = bank,
            categoryId = SystemCatalog.CategoryId("groceries"),
            description = "Shared dinner",
            shares = new[] { new { newPersonName = name, amount = owes } },
        });
        var person = (await s.Api.GetJsonAsync("/api/sharing")).GetProperty("people").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == name);
        return (expense, IdOf(person));
    }

    [Theory]
    [InlineData("Pagatudo Unico", 30, 0, false)]
    [InlineData("Pagaparte Unico", 20, 10, true)]
    [InlineData("Pagamais Unico", 50, -20, true)]
    public async Task A_one_off_person_pays_all_part_or_more(string name, int paid, int after, bool stays)
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync($"{name} bank");
        var (_, person) = await ShareWithSomeoneNewAsync(s, bank, name, 30m);
        var item = await s.BringAsync(bank, $"pay-{name}", paid, $"{name} APELIDO");
        var match = item.GetProperty("match");
        match.GetProperty("kind").GetString().ShouldBe("Person");
        IdOf(match).ShouldBe(person);
        match.GetProperty("balance").GetDecimal().ShouldBe(30m);
        match.GetProperty("balanceAfter").GetDecimal().ShouldBe(after);

        await ApiClient.EnsureAsync(await SettleAsync(s, item, person));

        (await s.OwedByAsync(person)).ShouldBe(stays ? after : null);
        (await s.WaitingAsync(bank)).ShouldBe(0);
        if (!stays)
        {
            var again = await s.BringAsync(bank, $"again-{name}", 5.37m, $"{name} APELIDO");
            again.GetProperty("match").ValueKind.ShouldBe(JsonValueKind.Null);
            again.GetProperty("suggestedType").GetString().ShouldBe("Income");
        }
    }

    [Fact]
    public async Task Paying_someone_the_owner_owes_settles_it_and_a_permanent_person_stays()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Pay back bank");
        var person = await s.PersonAsync("Credora Permanente", -12.37m);
        var item = await s.BringAsync(bank, "pay-back", -12.37m, "CREDORA PERMANENTE");
        item.GetProperty("match").GetProperty("balanceAfter").GetDecimal().ShouldBe(0m);

        await ApiClient.EnsureAsync(await SettleAsync(s, item, person));

        (await s.OwedByAsync(person)).ShouldBe(0m);
    }

    [Fact]
    public async Task A_repayment_is_neither_income_nor_an_expense()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Neutral bank");
        var person = await s.PersonAsync("Neutra Pessoa", 64.29m);
        async Task<string[]> FiguresAsync()
        {
            var month = (await s.Api.GetJsonAsync($"/api/reports/monthly/{Today:yyyy-MM}")).GetProperty("current");
            return [.. new[] { "income", "totalExpenses", "savingsRate" }.Select(p => month.GetProperty(p).GetRawText())];
        }

        var before = await FiguresAsync();
        await ApiClient.EnsureAsync(await SettleAsync(s, await s.BringAsync(bank, "neutral", 64.29m, "NEUTRA PESSOA"),
            person));

        (await FiguresAsync()).ShouldBe(before);
        (await s.OwedByAsync(person)).ShouldBe(0m);
    }
}
