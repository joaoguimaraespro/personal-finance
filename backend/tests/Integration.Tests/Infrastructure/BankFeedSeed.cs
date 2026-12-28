using Finance.Application.Abstractions;
using Finance.Domain.Inbox;
using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Infrastructure.Banks.Demo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests.Infrastructure;

/// <summary>Links app accounts to a fictitious bank and brings movements, without running a sync.</summary>
public static class BankFeedSeed
{
    /// <summary>A bank feeds <paramref name="accountId"/> from now on. Returns the connection's id.</summary>
    public static async Task<Guid> FeedAsync(ApiFactory factory, Guid accountId, DateTimeOffset? syncedAt = null)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Feed");
        connection.Activate(scope.ServiceProvider.GetRequiredService<ICredentialProtector>(), "demo-session-feed",
            today.AddDays(90));
        if (syncedAt is { } at)
        {
            connection.Succeeded(at);
        }

        var link = BankAccountLink.Create(connection.Id, new BankAccountInfo($"feed-{accountId:N}", "Feed", "EUR", null),
            today);
        link.MapTo(accountId, today.AddDays(-90));
        db.BankConnections.Add(connection);
        db.BankAccounts.Add(link);
        await db.SaveChangesAsync(CancellationToken.None);
        return connection.Id;
    }

    public static async Task PauseAsync(ApiFactory factory, Guid connectionId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
        (await db.BankConnections.SingleAsync(c => c.Id == connectionId)).Pause().IsSuccess.ShouldBeTrue();
        await db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>A booked movement reaches the inbox: money in when <paramref name="signed"/> is positive.</summary>
    public static async Task<InboxAddResult> BringAsync(ApiFactory factory, Guid accountId, string identity,
        decimal signed, DateOnly on, string? counterparty, string? description = null)
    {
        using var scope = factory.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var added = await inbox.AddAsync(new InboxBatch(accountId, DataSource.Bank,
        [
            new IncomingMovement(new BankMovementDraft(identity, on, null, Math.Abs(signed), "EUR",
                signed > 0 ? MovementDirection.In : MovementDirection.Out, description, counterparty), IsBooked: true),
        ], new Dictionary<string, Guid>()), CancellationToken.None);
        return added.Value;
    }
}
