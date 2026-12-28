using System.Net;
using System.Text.Json;
using Finance.Domain;
using Integration.Tests.Infrastructure;
using static Integration.Tests.Infrastructure.InboxScenario;

namespace Integration.Tests;

/// <summary>Confirming a movement as a recurring entry: one transaction, and the entry is done.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxRecurringConfirmTests(ApiFactory factory)
{
    [Fact]
    public async Task It_books_the_entry_with_the_banks_day_and_amount()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Fulfil bank");
        var entry = await s.EntryAsync(bank, "Fulfil gym", 40m, Today);
        var item = await s.BringAsync(bank, "fulfil-1", -42m, "FULFIL GINASIO", Today.AddDays(-2));

        (await s.ConfirmAsync(item, new { expectedId = entry })).StatusCode.ShouldBe(HttpStatusCode.Created);

        var booked = (await s.TransactionsAsync(bank)).ShouldHaveSingleItem();
        booked.GetProperty("type").GetString().ShouldBe("Expense");
        booked.GetProperty("source").GetString().ShouldBe("Bank");
        booked.GetProperty("occurredOn").GetString().ShouldBe(Iso(Today.AddDays(-2)));
        booked.GetProperty("description").GetString().ShouldBe("Fulfil gym");
        booked.GetProperty("nature").GetString().ShouldBe("Fixed");
        booked.GetProperty("categoryId").GetGuid().ShouldBe(SystemCatalog.CategoryId("subscriptions"));
        booked.GetRawText().ShouldContain("42");
        (await s.IsPendingAsync(entry)).ShouldBeFalse();
        (await s.WaitingAsync(bank)).ShouldBe(0);

        var next = await s.BringAsync(bank, "fulfil-2", -42m, "FULFIL GINASIO");
        next.GetProperty("match").ValueKind.ShouldBe(JsonValueKind.Null);
        next.GetProperty("suggestedCategoryId").GetGuid().ShouldBe(SystemCatalog.CategoryId("subscriptions"));
        (await s.ConfirmAsync(next, new { expectedId = entry })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await s.ConfirmAsync(item, new { expectedId = entry })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await s.TransactionsAsync(bank)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task An_entry_of_another_account_or_direction_is_refused_and_nothing_changes()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Refuse bank");
        var income = await s.EntryAsync(bank, "Refuse income", 40m, Today, "Income", "salary");
        var elsewhere = await s.EntryAsync(await s.BankAsync("Refuse other bank"), "Refuse elsewhere", 40m, Today);
        var item = await s.BringAsync(bank, "refuse-1", -40m, "REFUSE LOJA");

        (await s.ConfirmAsync(item, new { expectedId = income })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.ConfirmAsync(item, new { expectedId = elsewhere })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.ConfirmAsync(item, new { expectedId = Guid.NewGuid() })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await s.TransactionsAsync(bank)).ShouldBeEmpty();
        (await s.WaitingAsync(bank)).ShouldBe(1);
        (await s.IsPendingAsync(income)).ShouldBeTrue();
    }

    [Fact]
    public async Task An_entry_far_from_the_amount_can_be_chosen_by_hand()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Chosen bank");
        var entry = await s.EntryAsync(bank, "Chosen energy", 40m, Today.AddDays(-12));
        var item = await s.BringAsync(bank, "chosen-1", -95m, "CHOSEN ENERGIA");
        item.GetProperty("match").ValueKind.ShouldBe(JsonValueKind.Null);

        await ApiClient.EnsureAsync(await s.ConfirmAsync(item, new { expectedId = entry }));

        (await s.IsPendingAsync(entry)).ShouldBeFalse();
    }

    [Fact]
    public async Task Shares_and_split_lines_follow_what_was_paid()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Shared fulfil bank");
        var person = await s.PersonAsync("Shared Fulfil Pessoa", 0m);
        var shared = await s.EntryAsync(bank, "Fulfil shared rent", 600m, Today,
            shares: new[] { new { personId = person, percent = 50m } });
        var split = await s.EntryAsync(bank, "Fulfil split", 100m, Today, category: null, splits: new[]
        {
            new { categoryId = SystemCatalog.CategoryId("subscriptions"), amount = 25m },
            new { categoryId = SystemCatalog.CategoryId("groceries"), amount = 75m },
        });

        var rent = await s.BringAsync(bank, "shared-1", -620m, "FULFIL SENHORIO");
        await ApiClient.EnsureAsync(await s.ConfirmAsync(rent, new { expectedId = shared }));
        var bill = await s.BringAsync(bank, "split-1", -104m, "FULFIL DUAS LINHAS");
        await ApiClient.EnsureAsync(await s.ConfirmAsync(bill, new { expectedId = split }));

        (await s.OwedByAsync(person)).ShouldBe(310m);
        var booked = (await s.TransactionsAsync(bank))
            .Single(t => t.GetProperty("description").GetString() == "Fulfil split");
        booked.GetProperty("splits").EnumerateArray().Select(l => l.GetProperty("amount").GetDecimal())
            .ShouldBe([26m, 78m]);
    }

    [Fact]
    public async Task Both_sides_of_a_transfer_are_one_transaction()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Leg bank");
        var savings = await s.BankAsync("Leg savings");
        var entry = await s.EntryAsync(bank, "Leg put aside", 200m, Today, "Transfer", null, savings);
        var sent = await s.BringAsync(bank, "leg-out", -200m, "LEG SAIDA");
        var received = await s.BringAsync(savings, "leg-in", 200m, "LEG ENTRADA");
        IdOf(sent.GetProperty("match")).ShouldBe(entry);
        IdOf(received.GetProperty("match")).ShouldBe(entry);

        await ApiClient.EnsureAsync(await s.ConfirmAsync(received, new { expectedId = entry }));

        (await s.WaitingAsync(bank)).ShouldBe(0);
        (await s.WaitingAsync(savings)).ShouldBe(0);
        (await s.TransactionsAsync(bank)).ShouldHaveSingleItem();
        (await s.TransactionsAsync(savings)).ShouldHaveSingleItem();
        (await s.IsPendingAsync(entry)).ShouldBeFalse();
    }
}
