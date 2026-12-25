using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;

namespace Host.Api.Jobs;

/// <summary>
/// Runs bank syncs one at a time: the ones the owner asked for (a new account mapping, "sync now") and the schedule
/// of <see cref="BankSyncSchedule"/>, which also marks lapsed consents as needing attention.
/// </summary>
internal sealed class BankSyncService(IServiceScopeFactory scopes, BankSyncQueue queue, TimeProvider clock,
    ILogger<BankSyncService> logger) : BackgroundService
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <summary>First scheduled check after start-up: a host that was off for days catches up within a minute.</summary>
    internal static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);

    /// <summary>How often "due" is re-evaluated from the times stored in the database.</summary>
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ProcessQueueAsync(stoppingToken), ScheduleAsync(stoppingToken));

    private async Task ProcessQueueAsync(CancellationToken ct)
    {
        await foreach (var (connectionId, trigger) in queue.ReadAllAsync(ct))
        {
            await RunAsync(connectionId, trigger, ct);
        }
    }

    private async Task ScheduleAsync(CancellationToken ct)
    {
        await Task.Delay(StartupDelay, clock, ct);
        while (true)
        {
            IReadOnlyList<Guid> due = [];
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<IIntegrationsDb>();
                due = await BankSyncSchedule.DueConnectionsAsync(db, clock.GetUtcNow(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Could not check which bank syncs are due");
            }

            foreach (var connectionId in due)
            {
                await RunAsync(connectionId, SyncTrigger.Scheduled, ct);
            }

            await Task.Delay(PollInterval, clock, ct);
        }
    }

    private async Task RunAsync(Guid connectionId, SyncTrigger trigger, CancellationToken ct)
    {
        await _oneAtATime.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BankSyncPipeline>().RunAsync(connectionId, trigger, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Bank sync crashed for {ConnectionId}", connectionId);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }
}
