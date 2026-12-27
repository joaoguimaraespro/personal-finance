using Finance.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Integrations.Application.Banks;

/// <summary>Tells the ledger which app accounts a bank feeds right now, from the bank connections.</summary>
public sealed class BankFeeds(IIntegrationsDb db, TimeProvider clock) : IBankFeeds
{
    public async Task<IReadOnlyDictionary<Guid, BankFeed>> GetAsync(CancellationToken ct)
    {
        var links = await db.BankAccounts.AsNoTracking().Where(l => l.AppAccountId != null).ToListAsync(ct);
        if (links.Count == 0)
        {
            return new Dictionary<Guid, BankFeed>();
        }

        var connections = await db.BankConnections.AsNoTracking()
            .Where(c => c.Status == BankConnectionStatus.Active).ToListAsync(ct);
        return From(connections, links, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
    }

    public static IReadOnlyDictionary<Guid, BankFeed> From(IEnumerable<BankConnection> connections,
        IEnumerable<BankAccountLink> links, DateOnly today)
    {
        var active = connections
            .Where(c => c.Status == BankConnectionStatus.Active &&
                        !BankSyncSchedule.HasExpired(c.ConsentExpiresOn, today))
            .ToDictionary(c => c.Id);
        return links
            .Where(l => l.IsMapped && active.ContainsKey(l.ConnectionId))
            .GroupBy(l => l.AppAccountId!.Value)
            .ToDictionary(g => g.Key, g => new BankFeed(g.Max(l => LastReadOn(active[l.ConnectionId]))));
    }

    private static DateOnly? LastReadOn(BankConnection connection) =>
        connection.LastSuccessfulSyncUtc is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null;
}
