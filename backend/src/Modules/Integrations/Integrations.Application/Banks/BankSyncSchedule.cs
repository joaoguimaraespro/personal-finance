using Integrations.Application.Connections;
using Microsoft.EntityFrameworkCore;

namespace Integrations.Application.Banks;

/// <summary>One earlier sync of a bank connection, as far as the schedule cares.</summary>
public sealed record BankAttempt(DateTimeOffset StartedAtUtc, SyncTrigger Trigger, bool Failed);

/// <summary>
/// When a bank connection is due for a scheduled sync. Banks allow only a few reads a day without the owner present,
/// so a connection syncs at most every <see cref="Interval"/> and never more than
/// <see cref="MaxScheduledReadsPerDay"/> times in 24 hours; failures wait longer each time. Only active connections
/// with a consent that has not expired are synced.
/// </summary>
public static class BankSyncSchedule
{
    public const int MaxScheduledReadsPerDay = 4;
    public static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(24);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>How far back earlier attempts can still delay a sync.</summary>
    public static readonly TimeSpan History = TimeSpan.FromDays(2);

    public static bool HasExpired(DateOnly? consentExpiresOn, DateOnly today) =>
        consentExpiresOn is { } on && on < today;

    public static TimeSpan AfterFailures(int consecutiveFailures)
    {
        var wait = Interval * Math.Pow(2, Math.Min(consecutiveFailures, 8));
        return wait > MaxBackoff ? MaxBackoff : wait;
    }

    public static bool IsDue(BankConnectionStatus status, DateOnly? consentExpiresOn,
        IReadOnlyCollection<BankAttempt> recent, DateTimeOffset now)
    {
        if (status != BankConnectionStatus.Active ||
            HasExpired(consentExpiresOn, DateOnly.FromDateTime(now.UtcDateTime)))
        {
            return false;
        }

        var scheduledToday = recent.Count(a => a.Trigger == SyncTrigger.Scheduled && now - a.StartedAtUtc < Day);
        if (scheduledToday >= MaxScheduledReadsPerDay)
        {
            return false;
        }

        var newestFirst = recent.OrderByDescending(a => a.StartedAtUtc).ToList();
        if (newestFirst.Count == 0)
        {
            return true;
        }

        var failures = newestFirst.TakeWhile(a => a.Failed).Count();
        var wait = failures == 0 ? Interval : AfterFailures(failures);
        return now - newestFirst[0].StartedAtUtc >= wait;
    }

    /// <summary>
    /// Marks lapsed consents as needing attention, then returns the connections due for a scheduled sync.
    /// </summary>
    public static async Task<IReadOnlyList<Guid>> DueConnectionsAsync(IIntegrationsDb db, DateTimeOffset now,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var active = await db.BankConnections.Where(c => c.Status == BankConnectionStatus.Active).ToListAsync(ct);
        var lapsed = active.Where(c => c.ExpireIfLapsed(today)).ToList();
        if (lapsed.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        var ids = active.Where(c => c.Status == BankConnectionStatus.Active).Select(c => c.Id).ToList();
        var since = now - History;
        var attempts = (await db.BankSyncJobs.AsNoTracking()
                .Where(j => ids.Contains(j.ConnectionId) && j.StartedAtUtc >= since)
                .Select(j => new { j.ConnectionId, j.StartedAtUtc, j.Trigger, j.Outcome })
                .ToListAsync(ct))
            .ToLookup(j => j.ConnectionId,
                j => new BankAttempt(j.StartedAtUtc, j.Trigger, j.Outcome == SyncOutcome.Failed));

        return active
            .Where(c => IsDue(c.Status, c.ConsentExpiresOn, attempts[c.Id].ToList(), now))
            .Select(c => c.Id)
            .ToList();
    }
}
