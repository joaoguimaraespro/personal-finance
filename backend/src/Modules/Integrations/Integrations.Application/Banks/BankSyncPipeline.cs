using System.Text.Json;
using Integrations.Application.Connections;
using Integrations.Application.Contracts;
using Investments.Application.NetWorth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Integrations.Application.Banks;

public sealed record BankSyncResult(Guid JobId, SyncOutcome Outcome, int Imported, int Linked, int Ignored,
    IReadOnlyList<string> Errors);

/// <summary>What a failed sync stores: a fixed message for anything the provider sent, never its payload.</summary>
public sealed record BankSyncFailure(string Message, bool NeedsAttention, bool IsUnexpected);

/// <summary>Resolves the provider a connection reads through.</summary>
public interface IBankProviderFactory
{
    /// <summary>
    /// The provider of <paramref name="kind"/>, configured with the owner's keys. Throws
    /// <see cref="Contracts.ProviderConfigurationException"/> when it is not enabled or not configured.
    /// </summary>
    Task<IBankProvider> CreateAsync(BankProviderKind kind, CancellationToken ct);
}

/// <summary>
/// Reads the booked movements of every mapped account of one connection and hands them to the Finance inbox. Each run
/// is recorded as a <see cref="BankSyncJob"/>. Nothing reaches the ledger here: the owner confirms inbox items.
/// </summary>
public sealed class BankSyncPipeline(
    IIntegrationsDb db,
    ICredentialProtector credentials,
    IBankProviderFactory providers,
    BankAccountSync accounts,
    NetWorthService netWorth,
    TimeProvider clock,
    ILogger<BankSyncPipeline> logger)
{
    public const int OverlapDays = 5;
    private const int MaxStoredErrors = 50;
    private const string UnreachableMessage = "The bank could not be reached; the next sync tries again.";
    private const string UnexpectedMessage = "Unexpected error while synchronising; see server logs.";

    public async Task<BankSyncResult> RunAsync(Guid connectionId, SyncTrigger trigger, CancellationToken ct)
    {
        var connection = await db.BankConnections.FirstAsync(c => c.Id == connectionId, ct);
        var links = await db.BankAccounts.Where(a => a.ConnectionId == connectionId).ToListAsync(ct);
        var job = BankSyncJob.Start(connection.Id, trigger, clock.GetUtcNow());
        db.BankSyncJobs.Add(job);
        await db.SaveChangesAsync(ct);

        var errors = new List<string>();
        int imported = 0, linked = 0, ignored = 0;
        var succeeded = false;
        try
        {
            var provider = await providers.CreateAsync(connection.Provider, ct);
            var sessionId = connection.SessionId(credentials);
            var elsewhere = await db.BankAccounts.AsNoTracking().Where(a => a.ConnectionId != connectionId)
                .ToListAsync(ct);
            var own = OwnAccounts(links, elsewhere);
            foreach (var link in ToSync(links))
            {
                var from = ReadFrom(link.SyncFrom, link.LastBookedOn, connection.LastSuccessfulSyncUtc);
                var added = await accounts.SyncAsync(provider, sessionId, link, own, from, ct);
                if (added.IsFailure)
                {
                    errors.Add($"{link.Name ?? "Bank account"}: {added.Error.Description}");
                    continue;
                }

                imported += added.Value.Added;
                linked += added.Value.Linked;
                ignored += added.Value.Known + added.Value.Pending + added.Value.Invalid;
            }

            connection.Succeeded(clock.GetUtcNow());
            succeeded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var failure = Describe(ex);
            if (failure.IsUnexpected)
            {
                logger.LogError(ex, "Bank sync failed for connection {ConnectionId}", connection.Id);
            }

            errors.Add(failure.Message);
            if (failure.NeedsAttention)
            {
                connection.NeedsAttention(failure.Message);
            }
            else
            {
                connection.TemporaryFailure(failure.Message);
            }
        }

        var outcome = !succeeded ? SyncOutcome.Failed
            : errors.Count == 0 ? SyncOutcome.Succeeded
            : SyncOutcome.PartiallySucceeded;
        job.Finish(outcome, imported, linked, ignored, JsonSerializer.Serialize(errors.Take(MaxStoredErrors)),
            clock.GetUtcNow());
        await db.SaveChangesAsync(CancellationToken.None);
        await RefreshNetWorthAsync(job.StartedAtUtc, ct);
        logger.LogInformation("Bank sync {Outcome}: {Imported} added, {Linked} linked, {Ignored} ignored",
            outcome, imported, linked, ignored);
        return new BankSyncResult(job.Id, outcome, imported, linked, ignored, errors);
    }

    private async Task RefreshNetWorthAsync(DateTimeOffset readSince, CancellationToken ct)
    {
        try
        {
            await netWorth.RefreshAfterReadingsAsync(readSince, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Recorded net worth was not refreshed after a bank sync");
        }
    }

    public static IReadOnlyList<BankAccountLink> ToSync(IEnumerable<BankAccountLink> links) =>
        links.Where(l => l.IsMapped).ToList();

    /// <summary>
    /// The owner's mapped accounts by IBAN suffix across all banks; the connection's own <paramref name="links"/> win
    /// when an account <paramref name="elsewhere"/> ends in the same characters.
    /// </summary>
    public static IReadOnlyDictionary<string, Guid> OwnAccounts(IEnumerable<BankAccountLink> links,
        IEnumerable<BankAccountLink> elsewhere)
    {
        var own = new Dictionary<string, Guid>(OwnAccounts(elsewhere), StringComparer.Ordinal);
        foreach (var (suffix, account) in OwnAccounts(links))
        {
            own[suffix] = account;
        }

        return own;
    }

    public static IReadOnlyDictionary<string, Guid> OwnAccounts(IEnumerable<BankAccountLink> links)
    {
        var bySuffix = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in links)
        {
            if (link is not { MaskedIban: { } suffix, AppAccountId: { } account })
            {
                continue;
            }

            if (bySuffix.TryGetValue(suffix, out var known) && known != account)
            {
                ambiguous.Add(suffix);
            }

            bySuffix[suffix] = account;
        }

        foreach (var suffix in ambiguous)
        {
            bySuffix.Remove(suffix);
        }

        return bySuffix;
    }

    public static DateOnly ReadFrom(DateOnly syncFrom, DateOnly? lastBookedOn, DateTimeOffset? lastSuccessUtc)
    {
        if (lastBookedOn is null || lastSuccessUtc is not { } success)
        {
            return syncFrom;
        }

        var overlap = DateOnly.FromDateTime(success.UtcDateTime).AddDays(-OverlapDays);
        return overlap > syncFrom ? overlap : syncFrom;
    }

    public static BankSyncFailure Describe(Exception ex) => ex switch
    {
        ProviderConfigurationException => new BankSyncFailure(ex.Message, NeedsAttention: true, IsUnexpected: false),
        ProviderUnavailableException or HttpRequestException or TaskCanceledException =>
            new BankSyncFailure(UnreachableMessage, NeedsAttention: false, IsUnexpected: false),
        _ => new BankSyncFailure(UnexpectedMessage, NeedsAttention: false, IsUnexpected: true),
    };
}
