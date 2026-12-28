using System.Text.Json;
using Integration.Tests.Infrastructure;

namespace Integration.Tests;

[Collection(ApiCollection.Name)]
public sealed class BankFeedTests(ApiFactory factory)
{
    [Fact]
    public async Task Accounts_say_which_ones_a_bank_feeds()
    {
        var api = await factory.OwnerAsync();
        Task<Guid> Account(string name) =>
            api.CreateAsync("/api/accounts", new { name, kind = "Bank", currency = "EUR", openingBalance = 0m });
        var linked = await Account("Feed linked");
        var paused = await Account("Feed paused");
        var typed = await Account("Feed typed");
        await BankFeedSeed.FeedAsync(factory, linked);
        await BankFeedSeed.PauseAsync(factory, await BankFeedSeed.FeedAsync(factory, paused));

        var fed = (await api.GetAsync<JsonElement[]>("/api/accounts"))
            .ToDictionary(a => a.GetProperty("id").GetGuid(), a => a.GetProperty("fedByBank").GetBoolean());

        fed[linked].ShouldBeTrue();
        fed[paused].ShouldBeFalse();
        fed[typed].ShouldBeFalse();
    }
}
