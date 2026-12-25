using System.Globalization;
using Integrations.Application.Connections;
using Microsoft.EntityFrameworkCore;
using SharedKernel.Notifications;

namespace Integrations.Application.Banks;

/// <summary>
/// Bank connections that need the owner: a consent that expires within <see cref="ExpiryWarningDays"/> days, has
/// expired or was revoked, or a last sync that failed. A paused connection only gives the expiry reminder, before the
/// consent ends; a pending one stays quiet. Only the stored, credential-free error message is exposed.
/// </summary>
public sealed class BankConnectionNotificationSource(IIntegrationsDb db) : INotificationSource
{
    public const int ExpiryWarningDays = 14;
    private const string Link = "/connections";

    public async Task<IReadOnlyList<NotificationItem>> GetAsync(DateOnly today, CancellationToken ct)
    {
        var connections = await db.BankConnections.AsNoTracking()
            .Where(c => c.Status != BankConnectionStatus.Pending)
            .OrderBy(c => c.DisplayName)
            .ToListAsync(ct);
        var ids = connections.Select(c => c.Id).ToList();
        var lastJobs = await db.BankSyncJobs.AsNoTracking()
            .Where(j => ids.Contains(j.ConnectionId) && j.Outcome != SyncOutcome.Running)
            .GroupBy(j => j.ConnectionId)
            .Select(g => g.OrderByDescending(j => j.StartedAtUtc).First())
            .ToListAsync(ct);

        return connections
            .SelectMany(c => Describe(c, lastJobs.FirstOrDefault(j => j.ConnectionId == c.Id), today))
            .ToList();
    }

    public static IReadOnlyList<NotificationItem> Describe(BankConnection connection, BankSyncJob? lastJob,
        DateOnly today)
    {
        if (connection.Status == BankConnectionStatus.Pending)
        {
            return [];
        }

        var isPaused = connection.Status == BankConnectionStatus.Paused;
        var expiresOn = connection.ConsentExpiresOn;
        if (BankSyncSchedule.HasExpired(expiresOn, today))
        {
            return isPaused
                ? []
                : [Item(connection, "expired", NotificationSeverity.Error, expiresOn!.Value, ExpiryKey(expiresOn))];
        }

        var happenedOn = HappenedOn(lastJob, today);
        if (connection.Status == BankConnectionStatus.NeedsAttention)
        {
            return
            [
                Item(connection, "revoked", NotificationSeverity.Error, happenedOn,
                    NotificationIds.Fingerprint(connection.LastError)),
            ];
        }

        var items = new List<NotificationItem>();
        if (!isPaused && (connection.LastError is not null || lastJob?.Outcome == SyncOutcome.Failed))
        {
            items.Add(Item(connection, "syncFailed", NotificationSeverity.Warning, happenedOn,
                NotificationIds.Fingerprint(connection.LastError)));
        }

        if (expiresOn is { } on && on <= today.AddDays(ExpiryWarningDays))
        {
            items.Add(Item(connection, "expiring", NotificationSeverity.Warning, on, ExpiryKey(expiresOn)));
        }

        return items;
    }

    private static string ExpiryKey(DateOnly? on) =>
        on?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "0";

    private static DateOnly HappenedOn(BankSyncJob? lastJob, DateOnly today) =>
        lastJob?.FinishedAtUtc is { } finished ? DateOnly.FromDateTime(finished.UtcDateTime) : today;

    private static NotificationItem Item(BankConnection connection, string reason, NotificationSeverity severity,
        DateOnly date, string fingerprint) => new(
        $"bank:{connection.Id}:{reason}:{fingerprint}",
        NotificationKind.BankAttention,
        severity,
        date,
        Link,
        connection.Id,
        new Dictionary<string, object?>
        {
            ["name"] = connection.DisplayName,
            ["bank"] = connection.BankName,
            ["reason"] = reason,
            ["error"] = connection.LastError,
            ["expiresOn"] = connection.ConsentExpiresOn,
        },
        []);
}
