using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Domain.Inbox;
using Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>Statement files feed the same inbox as the bank link, and never the same movement twice.</summary>
[Collection(ApiCollection.Name)]
public sealed class StatementImportTests(ApiFactory factory)
{
    private const string Preview = "/api/banks/statements/preview";
    private const string Import = "/api/banks/statements/import";

    private const string Statement = """
        Type,Product,Started Date,Completed Date,Description,Amount,Fee,Currency,State,Balance
        CARD_PAYMENT,Current,2026-03-01 18:22:10,2026-03-02 09:15:44,Supermercado Exemplo,-23.45,0.00,EUR,COMPLETED,976.55
        TOPUP,Current,2026-03-03 08:00:00,2026-03-03 08:00:05,Carregamento Exemplo,150.00,0.00,EUR,COMPLETED,1126.55
        CARD_PAYMENT,Current,2026-03-05 20:05:00,2026-03-05 20:05:00,Cafe Exemplo,-1.10,0.00,EUR,COMPLETED,1125.45
        CARD_PAYMENT,Current,2026-03-05 20:06:00,2026-03-05 20:06:00,Cafe Exemplo,-1.10,0.00,EUR,COMPLETED,1124.35
        CARD_PAYMENT,Current,2026-03-06 10:00:00,,Livraria Exemplo,-15.00,0.00,EUR,PENDING,
        """;

    [Theory]
    [InlineData(Preview)]
    [InlineData(Import)]
    public async Task Uploading_needs_the_owner_session(string url)
    {
        var anonymous = factory.NewClient();
        await anonymous.RefreshCsrfAsync();

        var response = await UploadAsync(anonymous, url, Statement, Guid.NewGuid());

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_preview_shows_the_movements_and_adds_nothing()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Statement preview");

        var preview = await ReadAsync(await UploadAsync(api, Preview, Statement, account));

        preview.GetProperty("bank").GetString().ShouldBe("Revolut");
        preview.GetProperty("new").GetInt32().ShouldBe(4);
        preview.GetProperty("alreadyKnown").GetInt32().ShouldBe(0);
        var row = preview.GetProperty("rows").EnumerateArray().First();
        row.GetProperty("bookedOn").GetString().ShouldBe("2026-03-02");
        row.GetProperty("description").GetString().ShouldBe("Supermercado Exemplo");
        row.GetProperty("amount").GetDecimal().ShouldBe(23.45m);
        row.GetProperty("currency").GetString().ShouldBe("EUR");
        row.GetProperty("direction").GetString().ShouldBe("Out");
        row.GetProperty("status").GetString().ShouldBe("New");
        (await MovementsAsync(account)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Uploading_the_same_file_twice_adds_nothing_the_second_time()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Statement twice");

        var first = await ReadAsync(await UploadAsync(api, Import, Statement, account));
        var preview = await ReadAsync(await UploadAsync(api, Preview, Statement, account));
        var second = await ReadAsync(await UploadAsync(api, Import, Statement, account));

        first.GetProperty("added").GetInt32().ShouldBe(4);
        first.GetProperty("skipped").GetInt32().ShouldBe(0);
        preview.GetProperty("new").GetInt32().ShouldBe(0);
        preview.GetProperty("alreadyKnown").GetInt32().ShouldBe(4);
        second.GetProperty("added").GetInt32().ShouldBe(0);
        second.GetProperty("skipped").GetInt32().ShouldBe(4);
        var stored = await MovementsAsync(account);
        stored.Count.ShouldBe(4);
        stored.ShouldAllBe(m => m.Source == DataSource.BankFile && m.State == BankMovementState.New);
    }

    [Fact]
    public async Task A_row_already_synced_from_the_bank_is_not_added_and_neither_is_the_reverse()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Statement after sync");
        await SyncAsync(account, "ref:groceries", new DateOnly(2026, 3, 2), 23.45m, "COMPRA 4521 SUPERMERCADO EXEMPLO");

        var imported = await ReadAsync(await UploadAsync(api, Import, Statement, account));
        var synced = await SyncAsync(account, "ref:coffee", new DateOnly(2026, 3, 5), 1.10m, "COMPRA 4521 CAFE");

        imported.GetProperty("added").GetInt32().ShouldBe(3);
        imported.GetProperty("skipped").GetInt32().ShouldBe(1);
        synced.ShouldBe(new InboxAddResult(Added: 0, Known: 1, Pending: 0, Invalid: 0));
        (await MovementsAsync(account)).Count.ShouldBe(4);
    }

    [Theory]
    [InlineData(Preview)]
    [InlineData(Import)]
    public async Task An_unrecognised_file_is_refused_with_nothing_added(string url)
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Statement unknown");

        var response = await UploadAsync(api, url, "Data mov.;Descrição;Valor\n02-03-2026;COMPRA;-1,00", account);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("BankStatement.UnsupportedFormat");
        (await MovementsAsync(account)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_empty_file_a_missing_file_and_an_unknown_account_are_refused()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Statement invalid");
        using var noFile = new MultipartFormDataContent { { new StringContent(account.ToString()), "appAccountId" } };

        var empty = await UploadAsync(api, Import, "", account);
        var missing = await api.Http.PostAsync(Import, noFile);
        var unknown = await UploadAsync(api, Import, Statement, Guid.NewGuid());

        empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static Task<Guid> AccountAsync(ApiClient api, string name) => api.CreateAsync("/api/accounts",
        new { name = $"{name} {Guid.NewGuid():N}", kind = "Bank", currency = "EUR", openingBalance = 0m });

    private static async Task<HttpResponseMessage> UploadAsync(ApiClient api, string url, string content, Guid account)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", "statement.csv" },
            { new StringContent(account.ToString()), "appAccountId" },
        };
        return await api.Http.PostAsync(url, form);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        await ApiClient.EnsureAsync(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<InboxAddResult> SyncAsync(Guid account, string identity, DateOnly on, decimal amount,
        string description)
    {
        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var movement = new IncomingMovement(new BankMovementDraft(identity, on, null, amount, "EUR",
            MovementDirection.Out, description, null), IsBooked: true);
        return (await inbox.AddAsync(new InboxBatch(account, DataSource.Bank, [movement],
            new Dictionary<string, Guid>()), CancellationToken.None)).Value;
    }

    private async Task<List<BankMovement>> MovementsAsync(Guid account)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        return await db.BankMovements.AsNoTracking().Where(m => m.AccountId == account).ToListAsync();
    }
}
