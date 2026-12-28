using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;
using static Integration.Tests.Infrastructure.InboxScenario;

namespace Integration.Tests;

/// <summary>"Confirm all" takes what needs no decision and leaves the rest for the owner.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxConfirmAllTests(ApiFactory factory)
{
    [Fact]
    public async Task Exact_entries_are_fulfilled_and_what_needs_a_look_stays()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("All bank");
        var category = SystemCatalog.CategoryId("groceries");
        async Task TeachAsync(string merchant)
        {
            var known = await s.BringAsync(bank, $"teach-{merchant}", -1.11m, merchant, Today.AddDays(-60));
            await ApiClient.EnsureAsync(await s.ConfirmAsync(known, new { categoryId = category }));
        }

        await TeachAsync("ALL PADARIA");
        await TeachAsync("ALL MERCADO");
        await TeachAsync("ALL GEMEOS");
        var exact = await s.EntryAsync(bank, "All exact", 31.01m, Today);
        var different = await s.EntryAsync(bank, "All different", 52m, Today, category: "groceries");
        var twinA = await s.EntryAsync(bank, "All twin A", 77m, Today, category: "groceries");
        var twinB = await s.EntryAsync(bank, "All twin B", 77m, Today, category: "groceries");
        var person = await s.PersonAsync("Confirmartudo Pessoa", 15.53m);
        await s.BringAsync(bank, "all-plain", -3.33m, "ALL PADARIA", Today.AddDays(-30));
        var items = new[]
        {
            await s.ItemAsync(bank, "ALL PADARIA"),
            await s.BringAsync(bank, "all-exact", -31.01m, "ALL EXATO"),
            await s.BringAsync(bank, "all-different", -50m, "ALL MERCADO"),
            await s.BringAsync(bank, "all-twins", -77m, "ALL GEMEOS"),
            await s.BringAsync(bank, "all-person", 15.53m, "CONFIRMARTUDO PESSOA"),
        };

        await ApiClient.EnsureAsync(await s.ConfirmAllAsync(items));

        (await s.IsPendingAsync(exact)).ShouldBeFalse();
        (await s.IsPendingAsync(different)).ShouldBeTrue();
        (await s.IsPendingAsync(twinA)).ShouldBeTrue();
        (await s.IsPendingAsync(twinB)).ShouldBeTrue();
        (await s.OwedByAsync(person)).ShouldBe(15.53m);
        var left = (await s.Api.GetAsync<JsonElement[]>($"/api/inbox?accountId={bank}")).ToList();
        left.Select(i => i.GetProperty("amount").GetDecimal()).ShouldBe([50m, 77m, 15.53m], ignoreOrder: true);
        left.Single(i => i.GetProperty("amount").GetDecimal() == 77m).GetProperty("matchCandidates").GetArrayLength()
            .ShouldBe(2);
    }
}
