using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Finance.Domain;
using Integration.Tests.Infrastructure;
using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;
using Integrations.Infrastructure.Banks.Demo;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Tests;

/// <summary>
/// Synced bank movements wait in the inbox and count nowhere: reports, budgets, exports and the AI transaction tools
/// read exactly the same bytes before and after a sync, until the owner confirms an item. Only the shown balance of
/// the linked account changes with a sync: it follows the bank.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BankInboxIsolationTests(ApiFactory factory)
{
    private const string Session = "demo-session-isolation-0001";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Month(DateOnly day) => day.ToString("yyyy-MM");

    private static async Task<Guid> LinkDemoBankAsync(IServiceProvider services, Guid appAccount)
    {
        var db = services.GetRequiredService<IIntegrationsDb>();
        var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Demo");
        connection.Activate(services.GetRequiredService<ICredentialProtector>(), Session, Today.AddDays(180));
        db.BankConnections.Add(connection);
        var demo = new DemoBankProvider(TimeProvider.System);
        foreach (var info in await demo.GetAccountsAsync(Session, CancellationToken.None))
        {
            var link = BankAccountLink.Create(connection.Id, info, Today);
            if (info.Name == "Conta Demo")
            {
                link.MapTo(appAccount, link.SyncFrom);
            }

            db.BankAccounts.Add(link);
        }

        await db.SaveChangesAsync(CancellationToken.None);
        return connection.Id;
    }

    private static async Task<string> TokenAsync(ApiClient owner)
    {
        var response = await owner.PostAsync("/api/ai-admin/clients", new
        {
            name = "Inbox isolation reader",
            scopes = new[] { "transactions.read", "raw.transactions.read", "personal.notes.read" },
            rateLimitPerMinute = 600,
        });
        await ApiClient.EnsureAsync(response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
    }

    private async Task<byte[]> AiToolAsync(string token, object args)
    {
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/ai/tools/get_transactions")
        {
            Content = JsonContent.Create(args),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request);
        await ApiClient.EnsureAsync(response);
        return await response.Content.ReadAsByteArrayAsync();
    }

    private async Task<Dictionary<string, byte[]>> SnapshotAsync(ApiClient owner, string token, DateOnly from)
    {
        var to = Today;
        var months = new List<string>();
        for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            months.Add(Month(month));
        }

        var years = months.Select(m => m[..4]).Distinct().ToList();
        var range = $"from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        var urls = new List<string> { "/api/accounts", $"/api/reports/trends?to={Month(to)}&months=12" };
        foreach (var month in months)
        {
            urls.Add($"/api/reports/monthly/{month}");
            urls.Add($"/api/reports/categories/{month}");
            urls.Add($"/api/budgets/effective/{month}");
            urls.Add($"/api/exports/xlsx?kind=Month&period={month}");
        }

        foreach (var year in years)
        {
            urls.Add($"/api/reports/annual/{year}");
            urls.Add($"/api/reports/overview/{year}");
            urls.Add($"/api/exports/xlsx?kind=Year&year={year}");
        }

        foreach (var dataset in new[] { "Transactions", "Monthly", "NetWorth" })
        {
            urls.Add($"/api/exports/csv?dataset={dataset}&{range}");
        }

        var snapshot = new Dictionary<string, byte[]>();
        foreach (var url in urls)
        {
            using var response = await owner.Http.GetAsync(url);
            await ApiClient.EnsureAsync(response);
            var body = await response.Content.ReadAsByteArrayAsync();
            snapshot[url] = url.Contains("/xlsx", StringComparison.Ordinal) ? WorkbookCells(body) : body;
        }

        snapshot["ai get_transactions range"] = await AiToolAsync(token,
            new { from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), limit = 50 });
        foreach (var month in months)
        {
            snapshot[$"ai get_transactions {month}"] = await AiToolAsync(token, new { period = month, limit = 50 });
        }

        return snapshot;
    }

    private static byte[] WorkbookCells(byte[] xlsx)
    {
        using var workbook = new XLWorkbook(new MemoryStream(xlsx));
        var cells = new StringBuilder();
        foreach (var sheet in workbook.Worksheets)
        {
            cells.Append('[').Append(sheet.Name).AppendLine("]");
            foreach (var cell in sheet.CellsUsed())
            {
                cells.Append(cell.Address).Append('=').Append(cell.FormulaA1).Append('|')
                    .AppendLine(cell.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        return Encoding.UTF8.GetBytes(cells.ToString());
    }

    private static List<string> Changed(Dictionary<string, byte[]> before, Dictionary<string, byte[]> after) =>
        before.Keys.Where(k => !before[k].AsSpan().SequenceEqual(after[k])).ToList();

    [Fact]
    public async Task A_sync_changes_no_figure_until_an_item_is_confirmed()
    {
        var owner = await factory.OwnerAsync();
        var from = Today.AddDays(-BankAccountLink.DefaultHistoryDays);
        var opened = new DateOnly(from.Year, from.Month, 1).AddMonths(-1);
        var account = await owner.CreateAsync("/api/accounts", new
        {
            name = "Inbox isolation bank",
            kind = "Bank",
            currency = "EUR",
            openingBalance = 1000m,
            openingBalanceOn = opened.ToString("yyyy-MM-dd"),
        });
        await owner.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = from.AddDays(2).ToString("yyyy-MM-dd"),
            amount = 31.20m,
            accountId = account,
            categoryId = SystemCatalog.CategoryId("groceries"),
            description = "Hand-entered groceries",
        });
        var budgetPeriod = Month(from);
        await ApiClient.EnsureAsync(await owner.PutAsync($"/api/budgets/{budgetPeriod}", new
        {
            note = "Inbox isolation budget",
            items = new[]
            {
                new { target = "Category", mode = "FixedAmount", value = 400m, bucketId = (Guid?)null, categoryId = (Guid?)SystemCatalog.CategoryId("groceries") },
            },
        }));
        try
        {
            var token = await TokenAsync(owner);
            var before = await SnapshotAsync(owner, token, from);

            using (var scope = factory.Services.CreateScope())
            {
                var connection = await LinkDemoBankAsync(scope.ServiceProvider, account);
                var result = await scope.ServiceProvider.GetRequiredService<BankSyncPipeline>()
                    .RunAsync(connection, SyncTrigger.Manual, CancellationToken.None);
                result.Outcome.ShouldBe(SyncOutcome.Succeeded);
                result.Imported.ShouldBeGreaterThan(0);
            }

            var afterSync = await SnapshotAsync(owner, token, from);
            Changed(before, afterSync).ShouldBe(["/api/accounts"]);

            var items = (await owner.GetJsonAsync($"/api/inbox?accountId={account}")).EnumerateArray().ToList();
            items.ShouldNotBeEmpty();
            var salary = items.First(i => i.GetProperty("direction").GetString() == "In"
                && i.GetProperty("amount").GetDecimal() == 1850m);
            await ApiClient.EnsureAsync(await owner.PostAsync($"/api/inbox/{salary.GetProperty("id").GetGuid()}/confirm",
                new { type = "Income", categoryId = SystemCatalog.CategoryId("salary") }));

            var afterConfirm = await SnapshotAsync(owner, token, from);
            var salaryMonth = salary.GetProperty("bookedOn").GetString()![..7];
            var changed = Changed(before, afterConfirm);
            changed.ShouldContain($"/api/reports/monthly/{salaryMonth}");
            changed.ShouldContain($"/api/reports/annual/{salaryMonth[..4]}");
            changed.ShouldContain("/api/accounts");
            changed.ShouldContain(c => c.StartsWith("/api/exports/csv?dataset=Transactions", StringComparison.Ordinal));
            changed.ShouldContain($"/api/exports/xlsx?kind=Month&period={salaryMonth}");
            changed.ShouldContain($"ai get_transactions {salaryMonth}");
            Encoding.UTF8.GetString(afterConfirm[$"ai get_transactions {salaryMonth}"]).ShouldContain("1850");
        }
        finally
        {
            await owner.Http.DeleteAsync($"/api/budgets/{budgetPeriod}");
        }
    }
}
