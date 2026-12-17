using Finance.Domain.Inbox;
using SharedKernel;

namespace Finance.Application.Abstractions;

/// <summary>One movement as the bank or a statement file reported it; pending ones never enter the inbox.</summary>
public sealed record IncomingMovement(BankMovementDraft Draft, bool IsBooked);

/// <summary>What happened to a batch: new inbox items, identities already seen, pending and invalid entries left out.</summary>
public sealed record InboxAddResult(int Added, int Known, int Pending, int Invalid);

/// <summary>
/// The only way bank movements reach Finance. Movements land in the inbox, never in the ledger: nothing counts until
/// the owner confirms it. A movement whose identity the account already has, in any state, is not added again.
/// </summary>
public interface IBankInbox
{
    Task<Result<InboxAddResult>> AddAsync(Guid accountId, DataSource source, IReadOnlyList<IncomingMovement> batch,
        CancellationToken ct);
}
