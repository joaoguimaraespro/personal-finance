using Finance.Application.Abstractions;
using Finance.Domain.Inbox;
using Microsoft.EntityFrameworkCore;
using SharedKernel.Notifications;

namespace Finance.Application.Inbox;

/// <summary>
/// One notification while bank movements wait in the inbox. Its id changes when a new movement arrives, so the client
/// shows it as new again. Read-only: deciding the items resolves it.
/// </summary>
public sealed class InboxNotificationSource(IFinanceDb db) : INotificationSource
{
    public async Task<IReadOnlyList<NotificationItem>> GetAsync(DateOnly today, CancellationToken ct)
    {
        var waiting = db.BankMovements.AsNoTracking().Where(m => m.State == BankMovementState.New);
        var count = await waiting.CountAsync(ct);
        if (count == 0)
        {
            return [];
        }

        var newest = await waiting.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id)
            .Select(m => m.Id).FirstAsync(ct);
        return
        [
            new NotificationItem(
                $"inbox:{NotificationIds.Fingerprint(newest.ToString())}",
                NotificationKind.InboxItems,
                NotificationSeverity.Info,
                today,
                "/inbox",
                null,
                new Dictionary<string, object?> { ["count"] = count },
                []),
        ];
    }
}
