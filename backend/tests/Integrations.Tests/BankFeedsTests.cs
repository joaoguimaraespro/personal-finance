using Integrations.Application;
using Integrations.Application.Banks;

namespace Integrations.Tests;

public sealed class BankFeedsTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Account = Guid.NewGuid();

    private sealed class PlainProtector : ICredentialProtector
    {
        public string Protect(IReadOnlyDictionary<string, string> credentials) => string.Join(',', credentials.Values);

        public IReadOnlyDictionary<string, string> Unprotect(string protectedCredentials) =>
            new Dictionary<string, string>();
    }

    private static BankConnection Connection(DateOnly? consentUntil = null, DateTimeOffset? syncedAt = null)
    {
        var connection = BankConnection.Create(BankProviderKind.Demo, "Banco Demo", "PT", "Demo");
        connection.Activate(new PlainProtector(), "session", consentUntil ?? Today.AddDays(90));
        if (syncedAt is { } at)
        {
            connection.Succeeded(at);
        }

        return connection;
    }

    private static BankAccountLink Link(BankConnection connection, Guid? account)
    {
        var link = BankAccountLink.Create(connection.Id, new BankAccountInfo("acc", "Conta", "EUR", "0101"), Today);
        if (account is { } id)
        {
            link.MapTo(id, Today.AddDays(-90));
        }

        return link;
    }

    [Fact]
    public void A_mapped_account_of_an_active_connection_is_fed_with_the_day_it_was_last_read()
    {
        var connection = Connection(syncedAt: Now.AddDays(-1));

        var feeds = BankFeeds.From([connection], [Link(connection, Account)], Today);

        feeds.ShouldHaveSingleItem().Key.ShouldBe(Account);
        feeds[Account].LastReadOn.ShouldBe(Today.AddDays(-1));
    }

    [Fact]
    public void An_account_that_was_never_read_is_fed_without_a_day()
    {
        var connection = Connection();

        BankFeeds.From([connection], [Link(connection, Account)], Today)[Account].LastReadOn.ShouldBeNull();
    }

    [Fact]
    public void An_unmapped_account_is_not_fed()
    {
        var connection = Connection();

        BankFeeds.From([connection], [Link(connection, null)], Today).ShouldBeEmpty();
    }

    [Fact]
    public void The_last_day_of_the_consent_still_counts_and_the_next_does_not()
    {
        var connection = Connection(consentUntil: Today);

        BankFeeds.From([connection], [Link(connection, Account)], Today).ShouldHaveSingleItem();
        BankFeeds.From([connection], [Link(connection, Account)], Today.AddDays(1)).ShouldBeEmpty();
    }

    [Fact]
    public void Paused_pending_and_needs_attention_connections_feed_nothing()
    {
        var paused = Connection();
        paused.Pause();
        var broken = Connection();
        broken.NeedsAttention("Renew it.");
        var pending = BankConnection.Create(BankProviderKind.Demo, "Banco Demo", "PT", "Demo");

        BankFeeds.From([paused, broken, pending],
            [Link(paused, Account), Link(broken, Guid.NewGuid()), Link(pending, Guid.NewGuid())], Today).ShouldBeEmpty();
    }

    [Fact]
    public void Two_links_to_one_account_give_the_latest_read_day()
    {
        var older = Connection(syncedAt: Now.AddDays(-4));
        var newer = Connection(syncedAt: Now);

        BankFeeds.From([newer, older], [Link(newer, Account), Link(older, Account)], Today)[Account].LastReadOn
            .ShouldBe(Today);
    }
}
