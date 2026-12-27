using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Domain;
using Finance.Domain.Accounts;
using Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Tests;

/// <summary>Every place that shows an account's balance shows the bank's figure once there is a reading.</summary>
[Collection(NetWorthHistoryCollection.Name)]
public sealed class BankBalanceSurfacesTests(ApiFactory factory)
{
    private const decimal Opening = 1000m;
    private const decimal ReadLastMonth = 1100m;
    private const decimal ReadYesterday = 1250m;
    private const decimal SpentToday = 20m;
    private const decimal ShownToday = 1230m;

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateOnly LastMonthEnd = new DateOnly(Today.Year, Today.Month, 1).AddDays(-1);

    [Fact]
    public async Task Net_worth_its_history_goals_and_the_AI_tool_use_the_bank_figure()
    {
        var api = await factory.OwnerAsync();
        var account = await api.CreateAsync("/api/accounts", new
        {
            name = "Surfaces bank",
            kind = "Bank",
            currency = "EUR",
            openingBalance = Opening,
            openingBalanceOn = LastMonthEnd.AddDays(-5).ToString("yyyy-MM-dd"),
        });
        await api.CreateAsync("/api/goals", new
        {
            name = "Surfaces goal",
            targetAmount = 2460m,
            startingAmount = 0m,
            accountId = account,
        });
        await api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = Today.ToString("yyyy-MM-dd"),
            amount = SpentToday,
            currency = "EUR",
            accountId = account,
            categoryId = SystemCatalog.CategoryId("groceries"),
            description = "After the reading",
        });
        var token = await TokenAsync(api);
        var before = await SurfacesAsync(api, token, account);
        before.Account.ShouldBe(Opening - SpentToday);

        await RecordAsync(account, ReadLastMonth, LastMonthEnd);
        await RecordAsync(account, ReadYesterday, Today.AddDays(-1));

        var after = await SurfacesAsync(api, token, account);
        after.Account.ShouldBe(ShownToday);
        after.NetWorthLine.ShouldBe(ShownToday);
        (after.NetWorth - before.NetWorth).ShouldBe(ShownToday - before.Account);
        (after.LastMonthEnd - before.LastMonthEnd).ShouldBe(LastMonthEndReading() - Opening);
        after.GoalAmount.ShouldBe(ShownToday);
        after.GoalProgress.ShouldBe(0.5m);
        after.AiBalance.ShouldBe(ShownToday);
    }

    private static decimal LastMonthEndReading() =>
        Today.AddDays(-1) == LastMonthEnd ? ReadYesterday : ReadLastMonth;

    private sealed record Surfaces(decimal Account, decimal NetWorthLine, decimal NetWorth, decimal LastMonthEnd,
        decimal GoalAmount, decimal GoalProgress, decimal AiBalance);

    private async Task<Surfaces> SurfacesAsync(ApiClient api, string token, Guid account)
    {
        var shown = (await api.GetAsync<JsonElement[]>("/api/accounts"))
            .Single(a => a.GetProperty("id").GetGuid() == account).GetProperty("balance").GetDecimal();
        var history = await api.GetJsonAsync("/api/net-worth");
        var current = history.GetProperty("current");
        var line = current.GetProperty("lines").EnumerateArray()
            .Single(l => l.GetProperty("name").GetString() == "Surfaces bank").GetProperty("value").GetDecimal();
        var lastMonthEnd = history.GetProperty("series").EnumerateArray()
            .Single(p => p.GetProperty("date").GetString() == LastMonthEnd.ToString("yyyy-MM-dd"))
            .GetProperty("netWorth").GetDecimal();
        var goal = (await api.GetAsync<JsonElement[]>("/api/goals"))
            .Single(g => g.GetProperty("name").GetString() == "Surfaces goal");
        return new Surfaces(shown, line, current.GetProperty("netWorth").GetDecimal(), lastMonthEnd,
            goal.GetProperty("currentAmount").GetDecimal(), goal.GetProperty("progress").GetDecimal(),
            await AiBalanceAsync(token));
    }

    private async Task RecordAsync(Guid account, decimal amount, DateOnly on)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var recorded = await scope.ServiceProvider.GetRequiredService<IBankInbox>()
            .RecordBalanceAsync(account, new BankBalanceDraft(amount, "EUR", on, "CLBD"), CancellationToken.None);
        recorded.IsSuccess.ShouldBeTrue();
    }

    private static async Task<string> TokenAsync(ApiClient owner)
    {
        var response = await owner.PostAsync("/api/ai-admin/clients", new
        {
            name = "Balance surfaces reader",
            scopes = new[] { "accounts.balances.read", "accounts.names.read" },
            rateLimitPerMinute = 600,
        });
        await ApiClient.EnsureAsync(response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private async Task<decimal> AiBalanceAsync(string token)
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ai/tools/get_accounts")
        {
            Content = JsonContent.Create(new { kind = "Bank" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);
        await ApiClient.EnsureAsync(response);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("data").GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("name").GetRawText().Contains("Surfaces bank", StringComparison.Ordinal))
            .GetProperty("balance").GetDecimal();
    }
}
