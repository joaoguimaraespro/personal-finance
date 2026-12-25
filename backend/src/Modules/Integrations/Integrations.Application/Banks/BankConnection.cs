using Integrations.Application.Connections;
using Integrations.Application.Contracts;
using SharedKernel;

namespace Integrations.Application.Banks;

public enum BankConnectionStatus
{
    Pending = 0,
    Active = 1,
    NeedsAttention = 2,
    Paused = 3,
}

/// <summary>
/// The owner's read-only consent at one bank. The provider session is encrypted with Data Protection and is never
/// returned by the API, logged or exposed to AI clients.
/// </summary>
public sealed class BankConnection : Entity
{
    public const int MaxErrorLength = 500;
    private const string SessionKey = "session";
    private const string ExpiredMessage = "The bank consent has expired. Renew it to keep syncing.";

    private BankConnection() { }

    public BankProviderKind Provider { get; private set; }
    public string BankName { get; private set; } = null!;
    public string BankCountry { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public string? ProtectedSession { get; private set; }
    public BankConnectionStatus Status { get; private set; }
    public DateOnly? ConsentExpiresOn { get; private set; }
    public DateTimeOffset? LastSuccessfulSyncUtc { get; private set; }
    public string? LastError { get; private set; }
    public string? ConsentStateHash { get; private set; }
    public DateTimeOffset? ConsentStateExpiresAtUtc { get; private set; }

    public static readonly Error InvalidState = Error.Validation("BankConsent.State",
        "This bank sign-in link is wrong, was already used or has expired. Start linking the bank again.");

    public static readonly Error NotActive = Error.Conflict("BankConnection.Status",
        "Only an active connection can be paused, and only a paused one resumed.");

    public static BankConnection Create(BankProviderKind provider, string bankName, string bankCountry,
        string displayName)
    {
        return new BankConnection
        {
            Provider = provider,
            BankName = bankName.Trim(),
            BankCountry = bankCountry.Trim().ToUpperInvariant(),
            DisplayName = displayName.Trim(),
            Status = BankConnectionStatus.Pending,
        };
    }

    public void Activate(ICredentialProtector protector, string sessionId, DateOnly consentExpiresOn)
    {
        ProtectedSession = protector.Protect(new Dictionary<string, string> { [SessionKey] = sessionId });
        ConsentExpiresOn = consentExpiresOn;
        Status = BankConnectionStatus.Active;
        LastError = null;
    }

    public string SessionId(ICredentialProtector protector) =>
        ProtectedSession is { } stored && protector.Unprotect(stored).TryGetValue(SessionKey, out var session)
            ? session
            : throw new ProviderConfigurationException("The bank has not granted access yet.");

    public void Rename(string name) => DisplayName = name.Trim();

    /// <summary>Waits for the owner to come back from the bank with the state whose hash is given.</summary>
    public void AwaitConsent(string stateHash, DateTimeOffset now)
    {
        ConsentStateHash = stateHash;
        ConsentStateExpiresAtUtc = now.Add(ConsentState.Lifetime);
    }

    /// <summary>Spends the pending state: it works once, and only before it expires.</summary>
    public Result UseConsentState(DateTimeOffset now)
    {
        var valid = ConsentStateHash is not null && ConsentStateExpiresAtUtc is { } expires && now <= expires;
        ConsentStateHash = null;
        ConsentStateExpiresAtUtc = null;
        return valid ? Result.Success() : Result.Failure(InvalidState);
    }

    public Result Pause()
    {
        if (Status != BankConnectionStatus.Active)
        {
            return Result.Failure(NotActive);
        }

        Status = BankConnectionStatus.Paused;
        return Result.Success();
    }

    public Result Resume()
    {
        if (Status != BankConnectionStatus.Paused)
        {
            return Result.Failure(NotActive);
        }

        Status = BankConnectionStatus.Active;
        return Result.Success();
    }

    public void Succeeded(DateTimeOffset at)
    {
        LastSuccessfulSyncUtc = at;
        Status = BankConnectionStatus.Active;
        LastError = null;
    }

    public void NeedsAttention(string reason)
    {
        Status = BankConnectionStatus.NeedsAttention;
        LastError = Capped(reason);
    }

    public void TemporaryFailure(string reason) => LastError = Capped(reason);

    /// <summary>An active connection whose consent ended before <paramref name="today"/> needs to be renewed.</summary>
    public bool ExpireIfLapsed(DateOnly today)
    {
        if (Status != BankConnectionStatus.Active || !BankSyncSchedule.HasExpired(ConsentExpiresOn, today))
        {
            return false;
        }

        NeedsAttention(ExpiredMessage);
        return true;
    }

    private static string Capped(string reason) => reason.Length > MaxErrorLength ? reason[..MaxErrorLength] : reason;
}

/// <summary>
/// One bank account shared through a <see cref="BankConnection"/>. Only the last four characters of its IBAN are kept.
/// It syncs once mapped to an app account, from <see cref="SyncFrom"/> on.
/// </summary>
public sealed class BankAccountLink : Entity
{
    public const int DefaultHistoryDays = 90;
    private const int SuffixLength = 4;

    private BankAccountLink() { }

    public Guid ConnectionId { get; private set; }
    public string ProviderAccountId { get; private set; } = null!;
    public string? Name { get; private set; }
    public string? MaskedIban { get; private set; }
    public string Currency { get; private set; } = null!;
    public Guid? AppAccountId { get; private set; }
    public DateOnly SyncFrom { get; private set; }
    public DateOnly? LastBookedOn { get; private set; }

    public bool IsMapped => AppAccountId is not null;

    public static BankAccountLink Create(Guid connectionId, BankAccountInfo info, DateOnly today) => new()
    {
        ConnectionId = connectionId,
        ProviderAccountId = info.ProviderAccountId,
        Name = info.Name?.Trim(),
        MaskedIban = info.IbanSuffix is { Length: > 0 } iban
            ? iban.Length > SuffixLength ? iban[^SuffixLength..] : iban
            : null,
        Currency = info.Currency.ToUpperInvariant(),
        SyncFrom = today.AddDays(-DefaultHistoryDays),
    };

    public void MapTo(Guid appAccountId, DateOnly syncFrom)
    {
        AppAccountId = appAccountId;
        SyncFrom = syncFrom;
        LastBookedOn = null;
    }

    public void Unmap()
    {
        AppAccountId = null;
        LastBookedOn = null;
    }

    public void ReadUntil(DateOnly lastBookedOn)
    {
        if (LastBookedOn is null || lastBookedOn > LastBookedOn)
        {
            LastBookedOn = lastBookedOn;
        }
    }
}

/// <summary>One run of a bank sync. <see cref="Errors"/> is a JSON array of messages, never payloads or secrets.</summary>
public sealed class BankSyncJob : Entity
{
    private BankSyncJob() { }

    public Guid ConnectionId { get; private set; }
    public SyncTrigger Trigger { get; private set; }
    public SyncOutcome Outcome { get; private set; }
    public DateTimeOffset StartedAtUtc { get; private set; }
    public DateTimeOffset? FinishedAtUtc { get; private set; }
    public int Imported { get; private set; }
    public int Linked { get; private set; }
    public int Ignored { get; private set; }
    public string Errors { get; private set; } = "[]";

    public static BankSyncJob Start(Guid connectionId, SyncTrigger trigger, DateTimeOffset now) =>
        new() { ConnectionId = connectionId, Trigger = trigger, StartedAtUtc = now, Outcome = SyncOutcome.Running };

    public void Finish(SyncOutcome outcome, int imported, int linked, int ignored, string errorsJson,
        DateTimeOffset now)
    {
        Outcome = outcome;
        Imported = imported;
        Linked = linked;
        Ignored = ignored;
        Errors = errorsJson;
        FinishedAtUtc = now;
    }
}
