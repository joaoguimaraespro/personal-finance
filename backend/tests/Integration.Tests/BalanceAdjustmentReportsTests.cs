using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Finance.Application.Abstractions;
using Finance.Domain;
using Finance.Domain.Transactions;
using Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>A balance adjustment changes the account's balance and no income, expense, budget, report or export.</summary>
[Collection(ApiCollection.Name)]
public sealed class BalanceAdjustmentReportsTests(ApiFactory factory)
{
    private const int Year = 2038;
    private const string Month = "2038-05";
    private static readonly DateOnly Day = new(Year, 5, 20);

    private static readonly string[] Reports =
    [
        $"/api/reports/monthly/{Month}",
        $"/api/reports/categories/{Month}",
        $"/api/reports/annual/{Year}",
        $"/api/reports/overview/{Year}",
        $"/api/reports/trends?to={Month}&months=12",
        $"/api/budgets/effective/{Month}",
        $"/api/exports/xlsx?kind=Month&period={Month}",
        $"/api/exports/xlsx?kind=Year&year={Year}",
        $"/api/exports/csv?dataset=Transactions&from={Year}-01-01&to={Year}-12-31",
        $"/api/exports/csv?dataset=Monthly&from={Year}-01-01&to={Year}-12-31",
    ];

    [Fact]
    public async Task An_adjustment_changes_the_balance_and_no_report()
    {
        var api = await factory.OwnerAsync();
        var account = await SeedAsync(api, "Adjustment reports bank");
        await ApiClient.EnsureAsync(await api.PutAsync($"/api/budgets/{Month}", new
        {
            note = "Adjustment budget",
            items = new[]
            {
                new
                {
                    target = "Category", mode = "FixedAmount", value = 400m, bucketId = (Guid?)null,
                    categoryId = (Guid?)SystemCatalog.CategoryId("groceries"),
                },
            },
        }));
        try
        {
            await AssertOnlyTheBalanceChangesAsync(api, account);
        }
        finally
        {
            await api.Http.DeleteAsync($"/api/budgets/{Month}");
        }
    }

    private async Task AssertOnlyTheBalanceChangesAsync(ApiClient api, Guid account)
    {
        var token = await TokenAsync(api);
        var before = await SnapshotAsync(api, token);
        (await BalanceAsync(api, account)).ShouldBe(1060m);

        var raised = await AdjustAsync(account, 30m, Day);
        (await BalanceAsync(api, account)).ShouldBe(1090m);
        await AdjustAsync(account, -50m, Day.AddDays(1));
        (await BalanceAsync(api, account)).ShouldBe(1040m);

        var after = await SnapshotAsync(api, token);
        before.Keys.Where(k => before[k] != after[k]).ShouldBeEmpty();

        var listed = (await api.GetJsonAsync($"/api/transactions?accountId={account}&type=BalanceAdjustment"))
            .GetProperty("items").EnumerateArray().ToList();
        listed.Select(t => (t.GetProperty("amount").GetDecimal(), t.GetProperty("raisesBalance").GetBoolean(),
            t.GetProperty("editable").GetBoolean())).ShouldBe([(50m, false, false), (30m, true, false)]);

        (await api.Http.DeleteAsync($"/api/transactions/{raised}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await BalanceAsync(api, account)).ShouldBe(1010m);
    }

    [Fact]
    public async Task An_adjustment_cannot_be_typed_in()
    {
        var api = await factory.OwnerAsync();
        var account = await SeedAsync(api, "Adjustment typed bank");

        var typed = await api.PostAsync("/api/transactions",
            new { type = "BalanceAdjustment", occurredOn = "2038-05-20", amount = 5m, accountId = account });

        typed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await BalanceAsync(api, account)).ShouldBe(1060m);
    }

    [Fact]
    public async Task A_restored_archive_keeps_the_direction_of_an_adjustment()
    {
        var api = await factory.OwnerAsync();
        const string name = "Adjustment archive bank";
        await AdjustAsync(await SeedAsync(api, name), -30m, Day);
        await using var fresh = new ApiFactory();
        await fresh.InitializeAsync();
        var freshApi = await fresh.OwnerAsync();
        var export = await api.Http.GetByteArrayAsync("/api/exports/json");

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(export);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "export.json");
        await ApiClient.EnsureAsync(await freshApi.Http.PostAsync("/api/imports/json", form));

        (await freshApi.GetAsync<JsonElement[]>("/api/accounts"))
            .Single(a => a.GetProperty("name").GetString() == name)
            .GetProperty("balance").GetDecimal().ShouldBe(1030m);
    }

    private static async Task<Guid> SeedAsync(ApiClient api, string name)
    {
        var account = await api.CreateAsync("/api/accounts", new
        {
            name,
            kind = "Bank",
            currency = "EUR",
            openingBalance = 1000m,
            openingBalanceOn = "2038-05-01",
        });
        await api.CreateAsync("/api/transactions", new
        {
            type = "Income",
            occurredOn = "2038-05-02",
            amount = 100m,
            accountId = account,
            categoryId = SystemCatalog.CategoryId("salary"),
        });
        await api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = "2038-05-03",
            amount = 40m,
            accountId = account,
            categoryId = SystemCatalog.CategoryId("groceries"),
        });
        return account;
    }

    private async Task<Guid> AdjustAsync(Guid account, decimal difference, DateOnly on)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var adjustment = Transaction.CreateBalanceAdjustment(
            new BalanceAdjustmentDraft(account, on, difference, "EUR"), DataSource.Manual).Value;
        db.Transactions.Add(adjustment);
        await db.SaveChangesAsync(CancellationToken.None);
        return adjustment.Id;
    }

    private static async Task<decimal> BalanceAsync(ApiClient api, Guid account) =>
        (await api.GetAsync<JsonElement[]>("/api/accounts")).Single(a => a.GetProperty("id").GetGuid() == account)
        .GetProperty("balance").GetDecimal();

    private async Task<Dictionary<string, string>> SnapshotAsync(ApiClient api, string token)
    {
        var snapshot = new Dictionary<string, string>();
        foreach (var url in Reports)
        {
            using var response = await api.Http.GetAsync(url);
            await ApiClient.EnsureAsync(response);
            var body = await response.Content.ReadAsByteArrayAsync();
            snapshot[url] = url.Contains("/xlsx", StringComparison.Ordinal) ? Cells(body) : Encoding.UTF8.GetString(body);
        }

        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ai/tools/get_transactions")
        {
            Content = JsonContent.Create(new { period = Month, limit = 50 }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var tool = await http.SendAsync(request);
        await ApiClient.EnsureAsync(tool);
        snapshot["ai get_transactions"] = await tool.Content.ReadAsStringAsync();
        return snapshot;
    }

    private static async Task<string> TokenAsync(ApiClient owner)
    {
        var response = await owner.PostAsync("/api/ai-admin/clients",
            new { name = "Adjustment reader", scopes = new[] { "transactions.read" }, rateLimitPerMinute = 600 });
        await ApiClient.EnsureAsync(response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private static string Cells(byte[] xlsx)
    {
        using var workbook = new XLWorkbook(new MemoryStream(xlsx));
        return string.Join('\n', workbook.Worksheets.SelectMany(s => s.CellsUsed()
            .Select(c => $"{s.Name}!{c.Address}={c.FormulaA1}|{c.Value.ToString(CultureInfo.InvariantCulture)}")));
    }
}
