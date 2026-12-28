using Integration.Tests.Infrastructure;
using static Integration.Tests.Infrastructure.InboxScenario;

namespace Integration.Tests;

/// <summary>A month on accounts a bank feeds: everything is recorded from the inbox, nothing is typed or counted twice.</summary>
[Collection(ApiCollection.Name)]
public sealed class DigitalMonthTests(ApiFactory factory)
{
    private const string Income = "income";
    private const string Expenses = "totalExpenses";

    [Fact]
    public async Task Salary_rent_a_subscription_and_two_repayments_are_each_recorded_once()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Digital month bank");
        var salary = await s.EntryAsync(bank, "Digital salary", 1850m, Today, "Income", "salary");
        var rent = await s.EntryAsync(bank, "Digital rent", 612.40m, Today);
        var subscription = await s.EntryAsync(bank, "Digital streaming", 11.99m, Today);
        var owes = await s.PersonAsync("Devedora Digital", 47.35m);
        var owed = await s.PersonAsync("Credor Digital", -23.15m);
        async Task<decimal> FigureAsync(string name) =>
            (await s.Api.GetJsonAsync($"/api/reports/monthly/{Today:yyyy-MM}")).GetProperty("current")
            .GetProperty(name).GetDecimal();
        var (income, expenses) = (await FigureAsync(Income), await FigureAsync(Expenses));
        (string Identity, decimal Signed, string From)[] month =
        [
            ("digital-salary", 1850m, "DIGITAL EMPRESA EXEMPLO"),
            ("digital-rent", -620m, "DIGITAL SENHORIO EXEMPLO"),
            ("digital-streaming", -11.99m, "DIGITAL STREAMING EXEMPLO"),
            ("digital-in", 47.35m, "DEVEDORA DIGITAL"),
            ("digital-out", -23.15m, "CREDOR DIGITAL"),
        ];
        foreach (var (identity, signed, from) in month)
        {
            await s.BringAsync(bank, identity, signed, from, Today);
        }

        foreach (var (_, _, from) in month)
        {
            var item = await s.ItemAsync(bank, from);
            var match = item.GetProperty("match");
            var isPerson = match.GetProperty("kind").GetString() == "Person";
            await ApiClient.EnsureAsync(await s.ConfirmAsync(item, isPerson
                ? new { type = "Transfer", counterAccountId = IdOf(match) }
                : new { expectedId = IdOf(match) }));
        }

        foreach (var entry in new[] { salary, rent, subscription })
        {
            (await s.IsPendingAsync(entry)).ShouldBeFalse();
        }

        (await s.OwedByAsync(owes)).ShouldBe(0m);
        (await s.OwedByAsync(owed)).ShouldBe(0m);
        (await FigureAsync(Income) - income).ShouldBe(1850m);
        (await FigureAsync(Expenses) - expenses).ShouldBe(631.99m);

        foreach (var (identity, signed, from) in month)
        {
            var again = await BankFeedSeed.BringAsync(factory, bank, identity, signed, Today, from);
            again.Added.ShouldBe(0);
            again.Known.ShouldBe(1);
        }

        (await s.WaitingAsync(bank)).ShouldBe(0);
        (await s.TransactionsAsync(bank)).Length.ShouldBe(month.Length);
    }
}
