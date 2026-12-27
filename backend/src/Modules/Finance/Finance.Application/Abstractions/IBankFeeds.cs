namespace Finance.Application.Abstractions;

/// <summary>A bank brings an account's movements; <see cref="LastReadOn"/> is the day it was last read, if ever.</summary>
public sealed record BankFeed(DateOnly? LastReadOn);

/// <summary>
/// The app accounts whose movements arrive from a bank: mapped to a shared bank account, over an active connection with
/// a valid consent. Defined here so the ledger can wait for those movements; implemented by the integrations module,
/// which owns the connections.
/// </summary>
public interface IBankFeeds
{
    /// <summary>The fed accounts by app account id. An account that is not in the answer is not fed.</summary>
    Task<IReadOnlyDictionary<Guid, BankFeed>> GetAsync(CancellationToken ct);
}
