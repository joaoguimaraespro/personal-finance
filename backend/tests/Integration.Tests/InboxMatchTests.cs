using System.Data.Common;
using System.Net;
using System.Text.Json;
using Finance.Application.Inbox;
using Finance.Infrastructure.Persistence;
using Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Integration.Tests.Infrastructure.InboxScenario;

namespace Integration.Tests;

/// <summary>What the inbox says a waiting movement is, before anything is confirmed.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxMatchTests(ApiFactory factory)
{
    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private async Task<int> QueriesToListAsync(Guid account)
    {
        using var scope = factory.Services.CreateScope();
        var counter = new QueryCounter();
        var configured = scope.ServiceProvider.GetRequiredService<DbContextOptions<FinanceDbContext>>();
        var options = new DbContextOptionsBuilder<FinanceDbContext>(configured).AddInterceptors(counter).Options;
        await using var db = ActivatorUtilities.CreateInstance<FinanceDbContext>(scope.ServiceProvider, options);
        await InboxEndpoints.ListAsync(db, InboxList.New, account, CancellationToken.None);
        return counter.Count;
    }

    [Fact]
    public async Task An_item_says_which_entry_it_is_and_the_difference()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Match bank");
        await s.BringAsync(bank, "match-salary", 1900m, "MATCH EMPRESA EXEMPLO", Today.AddDays(-1));
        (await s.ItemAsync(bank, "MATCH EMPRESA EXEMPLO")).GetProperty("match").ValueKind.ShouldBe(JsonValueKind.Null);
        var entry = await s.EntryAsync(bank, "Match salary", 1850m, Today, "Income", "salary");

        var match = (await s.ItemAsync(bank, "MATCH EMPRESA EXEMPLO")).GetProperty("match");

        match.GetProperty("kind").GetString().ShouldBe("Recurring");
        IdOf(match).ShouldBe(entry);
        match.GetProperty("name").GetString().ShouldBe("Match salary");
        match.GetProperty("dueOn").GetString().ShouldBe(Iso(Today));
        match.GetProperty("showsMonth").GetBoolean().ShouldBeTrue();
        match.GetProperty("expectedAmount").GetDecimal().ShouldBe(1850m);
        match.GetProperty("difference").GetDecimal().ShouldBe(50m);
        match.GetProperty("tolerancePercent").GetDecimal().ShouldBe(10m);
        (await s.IsPendingAsync(entry)).ShouldBeTrue();
        (await s.TransactionsAsync(bank)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Reading_more_items_takes_no_more_queries()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Match queries bank");
        await s.EntryAsync(bank, "Queries one", 11m, Today);
        await s.PersonAsync("Queries Pessoa", 5.41m);
        await s.BringAsync(bank, "queries-1", -11m, "QUERIES LOJA UM");
        var one = await QueriesToListAsync(bank);
        await s.EntryAsync(bank, "Queries two", 22m, Today);
        await s.PersonAsync("Queries Outra", 6.43m);
        await s.BringAsync(bank, "queries-2", -22m, "QUERIES LOJA DOIS");
        await s.BringAsync(bank, "queries-3", 5.41m, "QUERIES PESSOA");

        (await QueriesToListAsync(bank)).ShouldBe(one);
        one.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task An_entry_recorded_by_hand_is_linked_and_books_nothing()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Match recorded bank", fed: false);
        var entry = await s.EntryAsync(bank, "Match recorded", 100m, Today.AddDays(-4));
        await ApiClient.EnsureAsync(await s.Api.PostAsync($"/api/expected/{entry}/confirm", new { }));

        var item = await s.BringAsync(bank, "match-recorded", -103m, "MATCH RECORDED LOJA");
        var match = item.GetProperty("match");

        match.GetProperty("kind").GetString().ShouldBe("AlreadyRecorded");
        match.GetProperty("difference").GetDecimal().ShouldBe(3m);
        await ApiClient.EnsureAsync(await s.Api.PostAsync($"/api/inbox/{IdOf(item)}/link",
            new { transactionId = IdOf(match) }));
        (await s.WaitingAsync(bank)).ShouldBe(0);
        (await s.TransactionsAsync(bank)).Length.ShouldBe(1);
    }

    [Fact]
    public async Task The_options_list_entries_outside_the_tolerance_and_people_with_their_balance()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Options bank");
        var far = await s.EntryAsync(bank, "Options far", 300m, Today.AddDays(-20));
        var income = await s.EntryAsync(bank, "Options income", 50m, Today, "Income", "salary");
        var elsewhere = await s.EntryAsync(await s.BankAsync("Options other bank"), "Options elsewhere", 50m, Today);
        var person = await s.PersonAsync("Options Pessoa", -20m);
        var item = await s.BringAsync(bank, "options-1", -50m, "OPTIONS LOJA");

        var options = await s.Api.GetJsonAsync($"/api/inbox/{IdOf(item)}/options");

        var entries = options.GetProperty("entries").EnumerateArray().ToList();
        entries.Single(e => IdOf(e) == far).GetProperty("difference").GetDecimal().ShouldBe(-250m);
        entries.ShouldNotContain(e => IdOf(e) == income || IdOf(e) == elsewhere);
        var owed = options.GetProperty("people").EnumerateArray().Single(p => IdOf(p) == person);
        owed.GetProperty("balance").GetDecimal().ShouldBe(-20m);
        owed.GetProperty("balanceAfter").GetDecimal().ShouldBe(30m);
    }

    [Fact]
    public async Task There_are_no_options_for_an_unknown_or_decided_item()
    {
        var s = await StartAsync(factory);
        var bank = await s.BankAsync("Options decided bank");
        var item = await s.BringAsync(bank, "options-2", -7m, "OPTIONS DECIDED");
        await ApiClient.EnsureAsync(await s.Api.PostAsync($"/api/inbox/{IdOf(item)}/ignore", new { }));

        (await s.Api.Http.GetAsync($"/api/inbox/{IdOf(item)}/options")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await s.Api.Http.GetAsync($"/api/inbox/{Guid.NewGuid()}/options")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
