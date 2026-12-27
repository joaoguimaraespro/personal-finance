using System.Net;
using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Domain;
using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
using Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>An account says how far the records are from the bank, and one request books the difference.</summary>
[Collection(ApiCollection.Name)]
public sealed class AdjustToBankEndpointTests(ApiFactory factory)
{
    private static readonly DateOnly ReadOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);

    [Fact]
    public async Task The_difference_counts_waiting_items_and_adjusting_brings_it_to_zero()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Adjust bank", 1000m);
        await SpendAsync(api, account, 20m, ReadOn);
        await SpendAsync(api, account, 7m, ReadOn.AddDays(1));
        await WaitingAsync(account, ("in", 50m, MovementDirection.In, ReadOn), ("out", 10m, MovementDirection.Out, ReadOn),
            ("later", 99m, MovementDirection.In, ReadOn.AddDays(1)));
        (await ViewAsync(api, account)).ShouldBe((973m, null, null));

        await ReadAsync(account, 1050m, ReadOn);
        (await ViewAsync(api, account)).ShouldBe((1043m, ReadOn, 30m));

        var response = await AdjustAsync(api, account);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var booked = (await api.GetJsonAsync($"/api/transactions?accountId={account}&type=BalanceAdjustment"))
            .GetProperty("items").EnumerateArray().Single();
        booked.GetProperty("occurredOn").GetString().ShouldBe(ReadOn.ToString("yyyy-MM-dd"));
        booked.GetProperty("amount").GetDecimal().ShouldBe(30m);
        booked.GetProperty("raisesBalance").GetBoolean().ShouldBeTrue();
        (await ViewAsync(api, account)).ShouldBe((1043m, ReadOn, null));

        await ApiClient.EnsureAsync(await api.Http.DeleteAsync($"/api/transactions/{booked.GetProperty("id").GetGuid()}"));
        (await ViewAsync(api, account)).ShouldBe((1043m, ReadOn, 30m));
    }

    [Fact]
    public async Task A_waiting_item_flagged_as_already_registered_is_not_counted_twice()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Adjust flagged bank", 1000m);
        await SpendAsync(api, account, 20m, ReadOn);
        await SpendAsync(api, account, 20m, ReadOn.AddDays(-1));
        await WaitingAsync(account, ("flagged", 20m, MovementDirection.Out, ReadOn));

        await ReadAsync(account, 960m, ReadOn);

        (await ViewAsync(api, account)).Difference.ShouldBeNull();
        await ShouldConflictAsync(await AdjustAsync(api, account), "Account.NoBankDifference");
    }

    [Fact]
    public async Task A_waiting_item_typed_by_hand_after_the_sync_is_not_counted_twice()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Adjust typed later bank", 1000m);
        await WaitingAsync(account, ("typed", 15m, MovementDirection.Out, ReadOn),
            ("typed-after-reading", 5m, MovementDirection.Out, ReadOn));
        await SpendAsync(api, account, 15m, ReadOn.AddDays(-1));
        await SpendAsync(api, account, 5m, ReadOn.AddDays(1));

        await ReadAsync(account, 980m, ReadOn);

        (await ViewAsync(api, account)).Difference.ShouldBeNull();
    }

    [Fact]
    public async Task Records_above_the_bank_are_lowered()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Adjust down bank", 1000m);
        await ReadAsync(account, 990.55m, ReadOn);
        (await ViewAsync(api, account)).ShouldBe((990.55m, ReadOn, -9.45m));

        (await AdjustAsync(api, account)).StatusCode.ShouldBe(HttpStatusCode.Created);

        (await ViewAsync(api, account)).ShouldBe((990.55m, ReadOn, null));
    }

    [Fact]
    public async Task Without_a_reading_or_a_difference_there_is_nothing_to_adjust()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Adjust nothing bank", 1000m);

        await ShouldConflictAsync(await AdjustAsync(api, account), "Account.NoBankBalance");

        await ReadAsync(account, 1000m, ReadOn);
        (await ViewAsync(api, account)).ShouldBe((1000m, ReadOn, null));
        await ShouldConflictAsync(await AdjustAsync(api, account), "Account.NoBankDifference");
    }

    [Fact]
    public async Task An_unknown_account_is_not_found()
    {
        var api = await factory.OwnerAsync();

        (await AdjustAsync(api, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Estimated_interest_is_not_part_of_the_records()
    {
        var api = await factory.OwnerAsync();
        var account = await AccountAsync(api, "Adjust interest bank", 1000m, ReadOn.AddDays(-70));
        await ApiClient.EnsureAsync(await api.PostAsync($"/api/accounts/{account}/interest-rates", new
        {
            annualRatePercent = 10m,
            effectiveFrom = ReadOn.AddDays(-70).ToString("yyyy-MM-dd"),
            withholdingPercent = 0m,
        }));
        (await ViewAsync(api, account)).Balance.ShouldBeGreaterThan(1000m);

        await ReadAsync(account, 1000m, ReadOn);
        (await ViewAsync(api, account)).Difference.ShouldBeNull();
    }

    [Fact]
    public async Task Adjusting_needs_a_signed_in_owner()
    {
        await factory.OwnerAsync();
        using var anonymous = factory.CreateClient();

        var response = await anonymous.PostAsync($"/api/accounts/{Guid.NewGuid()}/adjust-to-bank", null);

        ((int)response.StatusCode).ShouldBeInRange(400, 403);
    }

    private static Task<HttpResponseMessage> AdjustAsync(ApiClient api, Guid account) =>
        api.PostAsync($"/api/accounts/{account}/adjust-to-bank", new { });

    private static async Task ShouldConflictAsync(HttpResponseMessage response, string code)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).ShouldContain(code);
    }

    private static Task<Guid> AccountAsync(ApiClient api, string name, decimal opening, DateOnly? openedOn = null) =>
        api.CreateAsync("/api/accounts", new
        {
            name,
            kind = "Bank",
            currency = "EUR",
            openingBalance = opening,
            openingBalanceOn = (openedOn ?? ReadOn.AddDays(-5)).ToString("yyyy-MM-dd"),
        });

    private static Task<Guid> SpendAsync(ApiClient api, Guid account, decimal amount, DateOnly on) =>
        api.CreateAsync("/api/transactions", new
        {
            type = "Expense",
            occurredOn = on.ToString("yyyy-MM-dd"),
            amount,
            accountId = account,
            categoryId = SystemCatalog.CategoryId("groceries"),
        });

    private static async Task<(decimal Balance, DateOnly? On, decimal? Difference)> ViewAsync(ApiClient api, Guid account)
    {
        var a = (await api.GetAsync<JsonElement[]>("/api/accounts")).Single(x => x.GetProperty("id").GetGuid() == account);
        var on = a.GetProperty("bankBalanceOn");
        var difference = a.GetProperty("recordsDifference");
        return (a.GetProperty("balance").GetDecimal(),
            on.ValueKind == JsonValueKind.Null ? null : DateOnly.Parse(on.GetString()!),
            difference.ValueKind == JsonValueKind.Null ? null : difference.GetDecimal());
    }

    private async Task ReadAsync(Guid account, decimal amount, DateOnly on)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<IBankInbox>()
            .RecordBalanceAsync(account, new BankBalanceDraft(amount, "EUR", on, "CLBD"), CancellationToken.None))
            .IsSuccess.ShouldBeTrue();
    }

    private async Task WaitingAsync(Guid account,
        params (string Id, decimal Amount, MovementDirection Direction, DateOnly On)[] movements)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var batch = movements.Select(m => new IncomingMovement(new BankMovementDraft($"adjust-{m.Id}", m.On, null,
            m.Amount, "EUR", m.Direction, $"Synthetic {m.Id}", null), IsBooked: true)).ToList();
        (await scope.ServiceProvider.GetRequiredService<IBankInbox>().AddAsync(
            new InboxBatch(account, DataSource.Bank, batch, new Dictionary<string, Guid>()), CancellationToken.None))
            .Value.Added.ShouldBe(movements.Length);
    }
}
