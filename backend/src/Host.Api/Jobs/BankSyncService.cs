using Integrations.Application.Banks;

namespace Host.Api.Jobs;

/// <summary>Runs the bank syncs the owner asked for (a new account mapping, "sync now"), one at a time.</summary>
internal sealed class BankSyncService(IServiceScopeFactory scopes, BankSyncQueue queue,
    ILogger<BankSyncService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (connectionId, trigger) in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BankSyncPipeline>()
                    .RunAsync(connectionId, trigger, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Bank sync crashed for {ConnectionId}", connectionId);
            }
        }
    }
}
