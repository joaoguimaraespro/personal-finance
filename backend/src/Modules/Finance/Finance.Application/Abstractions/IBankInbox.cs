using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
using SharedKernel;

namespace Finance.Application.Abstractions;

/// <summary>
/// One movement as the bank or a statement file reported it; pending ones never enter the inbox.
/// <see cref="CounterpartyAccountSuffix"/> is the last four characters of the other side's IBAN, when given.
/// </summary>
public sealed record IncomingMovement(BankMovementDraft Draft, bool IsBooked, string? CounterpartyAccountSuffix = null);

/// <summary>
/// Movements for one app account. <see cref="OwnAccountsBySuffix"/> maps the IBAN suffix of each of the owner's linked
/// bank accounts to its app account, so a movement between two of them is suggested as a transfer.
/// </summary>
public sealed record InboxBatch(
    Guid AccountId,
    DataSource Source,
    IReadOnlyList<IncomingMovement> Movements,
    IReadOnlyDictionary<string, Guid> OwnAccountsBySuffix);

/// <summary>
/// What happened to a batch: new inbox items, identities already seen, pending and invalid entries left out, and
/// movements linked automatically to the one hand-typed transaction they match (stored, but not in the inbox).
/// </summary>
public sealed record InboxAddResult(int Added, int Known, int Pending, int Invalid, int Linked = 0);

/// <summary>What the inbox does, or would do, with one movement of a batch.</summary>
public enum InboxAdmission
{
    New = 0,
    Known = 1,
    Pending = 2,
    Invalid = 3,
}

/// <summary>
/// The only way bank movements reach Finance. Movements land in the inbox, never in the ledger: nothing counts until
/// the owner confirms it. A movement whose identity the account already has, in any state, is not added again, and
/// neither is a statement-file row for a movement the bank link already brought, or the reverse.
/// </summary>
public interface IBankInbox
{
    Task<Result<InboxAddResult>> AddAsync(InboxBatch batch, CancellationToken ct);

    /// <summary>What <see cref="AddAsync"/> would do with each movement, in batch order. Stores nothing.</summary>
    Task<Result<IReadOnlyList<InboxAdmission>>> PreviewAsync(InboxBatch batch, CancellationToken ct);

    /// <summary>
    /// The bank account behind <paramref name="fromAccountId"/> now belongs to <paramref name="toAccountId"/>: its
    /// movements follow, in whatever state, so waiting items can be confirmed there and decided ones never return.
    /// Transactions stay where they were booked.
    /// </summary>
    Task MoveAsync(Guid fromAccountId, Guid toAccountId, CancellationToken ct);

    /// <summary>
    /// Stores the balance the bank reported for an app account, in place of an earlier reading of the same day.
    /// Refused when it is in another currency than the account's.
    /// </summary>
    Task<Result> RecordBalanceAsync(Guid accountId, BankBalanceDraft balance, CancellationToken ct);
}
