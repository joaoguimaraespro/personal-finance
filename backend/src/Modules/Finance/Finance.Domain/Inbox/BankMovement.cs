using System.Text;
using Finance.Domain.Transactions;
using SharedKernel;

namespace Finance.Domain.Inbox;

public enum BankMovementState
{
    New = 0,
    Confirmed = 1,
    Linked = 2,
    Ignored = 3,
}

public enum MovementDirection
{
    Out = 0,
    In = 1,
}

/// <summary>Where an inbox item's suggestion came from, shown next to it.</summary>
public enum SuggestionSource
{
    None = 0,
    Rule = 1,
    Ai = 2,
}

/// <summary>
/// How the inbox proposes to file a movement: a category for expenses and income, the other own account for a
/// transfer. <see cref="Source"/> says where the category or transfer target came from.
/// </summary>
public sealed record InboxSuggestion(
    TransactionType Type,
    Guid? CategoryId,
    Guid? CounterAccountId,
    SuggestionSource Source);

/// <summary>What the bank (or a statement file) reported for one booked movement.</summary>
public sealed record BankMovementDraft(
    string Identity,
    DateOnly BookedOn,
    DateOnly? ValueOn,
    decimal Amount,
    string Currency,
    MovementDirection Direction,
    string? Description,
    string? Counterparty);

/// <summary>
/// A booked bank movement waiting in the inbox, or already decided. It is never a ledger transaction: only
/// <see cref="Confirm"/> (with a transaction the caller created) or <see cref="Link"/> (to an existing one) connects it
/// to the ledger. The movement is kept after the decision, so the same bank entry is never proposed again.
/// </summary>
public sealed class BankMovement : Entity, IAuditable
{
    public const int MaxTextLength = 300;
    public const int MaxIdentityLength = 200;

    private BankMovement() { }

    public Guid AccountId { get; private set; }
    public DataSource Source { get; private set; }

    /// <summary>The bank's entry reference, or a fallback hash; unique per app account.</summary>
    public string Identity { get; private set; } = string.Empty;
    public DateOnly BookedOn { get; private set; }
    public DateOnly? ValueOn { get; private set; }

    /// <summary>Always positive; <see cref="Direction"/> says whether money left or came in.</summary>
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = SharedKernel.Currency.Base;
    public MovementDirection Direction { get; private set; }
    public string? Description { get; private set; }
    public string? Counterparty { get; private set; }
    public string? MerchantKey { get; private set; }

    public TransactionType SuggestedType { get; private set; }
    public Guid? SuggestedCategoryId { get; private set; }
    public Guid? SuggestedCounterAccountId { get; private set; }
    public SuggestionSource SuggestionSource { get; private set; }

    /// <summary>The suggestion is complete enough to confirm as it is: a category, or a transfer target.</summary>
    public bool HasSuggestion => SuggestedType == TransactionType.Transfer
        ? SuggestedCounterAccountId is not null
        : SuggestedCategoryId is not null;

    /// <summary>Hand-typed transactions this movement may already be, closest first, while two or more could match.</summary>
    public IReadOnlyList<Guid> DuplicateCandidates { get; private set; } = [];

    /// <summary>"Likely already registered": the owner picks the matching transaction or confirms it as new.</summary>
    public bool IsFlagged => State == BankMovementState.New && DuplicateCandidates.Count >= 2;

    public BankMovementState State { get; private set; }

    /// <summary>"Confirm all" takes it: still in the inbox, not flagged as a likely duplicate, and fully suggested.</summary>
    public bool IsReadyToConfirm() => State == BankMovementState.New && !IsFlagged && HasSuggestion;
    public Guid? TransactionId { get; private set; }

    /// <summary>The sync linked it to the only matching hand-typed transaction; the owner can undo it.</summary>
    public bool LinkedAutomatically { get; private set; }
    public DateTimeOffset? DecidedAtUtc { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public static Result<BankMovement> Create(Guid accountId, DataSource source, BankMovementDraft draft) =>
        Restore(Guid.CreateVersion7(), accountId, source, draft);

    /// <summary>A movement read back from an archive under its own id, so restoring twice adds it once.</summary>
    public static Result<BankMovement> Restore(Guid id, Guid accountId, DataSource source, BankMovementDraft draft)
    {
        if (source is not (DataSource.Bank or DataSource.BankFile))
        {
            return BankMovementErrors.InvalidSource;
        }

        if (string.IsNullOrWhiteSpace(draft.Identity) || draft.Identity.Trim().Length > MaxIdentityLength)
        {
            return BankMovementErrors.IdentityRequired;
        }

        if (draft.Amount <= 0)
        {
            return BankMovementErrors.AmountMustBePositive;
        }

        if (!SharedKernel.Currency.IsValid(draft.Currency))
        {
            return BankMovementErrors.InvalidCurrency;
        }

        var description = Sanitise(draft.Description);
        var counterparty = Sanitise(draft.Counterparty);
        return new BankMovement
        {
            Id = id,
            AccountId = accountId,
            Source = source,
            Identity = draft.Identity.Trim(),
            BookedOn = draft.BookedOn,
            ValueOn = draft.ValueOn,
            Amount = draft.Amount,
            Currency = draft.Currency,
            Direction = draft.Direction,
            Description = description,
            Counterparty = counterparty,
            MerchantKey = Inbox.MerchantKey.From(counterparty, description),
            SuggestedType = draft.Direction == MovementDirection.In ? TransactionType.Income : TransactionType.Expense,
            State = BankMovementState.New,
        };
    }

    public void Suggest(InboxSuggestion suggestion)
    {
        SuggestedType = suggestion.Type;
        SuggestedCategoryId = suggestion.CategoryId;
        SuggestedCounterAccountId = suggestion.CounterAccountId;
        SuggestionSource = suggestion.Source;
    }

    /// <summary>Its bank account is now mapped to another app account; a decision already taken stays.</summary>
    public void MoveTo(Guid accountId) => AccountId = accountId;

    public void FlagDuplicates(IReadOnlyList<Guid> candidates) => DuplicateCandidates = [.. candidates];

    /// <summary>The owner accepted it: <paramref name="transactionId"/> is the ledger transaction created for it.</summary>
    public Result Confirm(Guid transactionId, DateTimeOffset now) =>
        Decide(BankMovementState.Confirmed, transactionId, automatically: false, now);

    /// <summary>It is already in the ledger as <paramref name="transactionId"/>: nothing new is created.</summary>
    public Result Link(Guid transactionId, bool automatically, DateTimeOffset now) =>
        Decide(BankMovementState.Linked, transactionId, automatically, now);

    public Result Ignore(DateTimeOffset now) => Decide(BankMovementState.Ignored, null, automatically: false, now);

    /// <summary>Undo an ignore: the movement is back in the inbox.</summary>
    public Result Restore()
    {
        if (State != BankMovementState.Ignored)
        {
            return BankMovementErrors.NotIgnored;
        }

        Reopen();
        return Result.Success();
    }

    /// <summary>Undo an automatic link: the movement is back in the inbox and the transaction is free again.</summary>
    public Result Unlink()
    {
        if (State != BankMovementState.Linked || !LinkedAutomatically)
        {
            return BankMovementErrors.NotLinkedAutomatically;
        }

        Reopen();
        return Result.Success();
    }

    private Result Decide(BankMovementState state, Guid? transactionId, bool automatically, DateTimeOffset now)
    {
        if (State != BankMovementState.New)
        {
            return BankMovementErrors.NotNew;
        }

        State = state;
        TransactionId = transactionId;
        LinkedAutomatically = automatically;
        DecidedAtUtc = now;
        return Result.Success();
    }

    private void Reopen()
    {
        State = BankMovementState.New;
        TransactionId = null;
        LinkedAutomatically = false;
        DecidedAtUtc = null;
    }

    private static string? Sanitise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var visible = char.IsControl(c) || char.IsWhiteSpace(c) ? ' ' : c;
            if (visible != ' ' || (clean.Length > 0 && clean[^1] != ' '))
            {
                clean.Append(visible);
            }
        }

        var result = clean.ToString().Trim();
        return result.Length == 0 ? null : result[..Math.Min(result.Length, MaxTextLength)].TrimEnd();
    }
}

public static class BankMovementErrors
{
    public static readonly Error NotFound = Error.NotFound("BankMovement.NotFound", "Bank movement not found.");

    public static readonly Error InvalidSource =
        Error.Validation("BankMovement.Source", "A bank movement comes from a bank link or a statement file.");

    public static readonly Error IdentityRequired =
        Error.Validation("BankMovement.Identity", "A bank movement needs an identity of at most 200 characters.");

    public static readonly Error AmountMustBePositive =
        Error.Validation("BankMovement.Amount", "The amount must be greater than zero.");

    public static readonly Error InvalidCurrency =
        Error.Validation("BankMovement.Currency", "The currency must be a three-letter ISO code.");

    public static readonly Error NotNew =
        Error.Conflict("BankMovement.Decided", "This movement was already confirmed, linked or ignored.");

    public static readonly Error NotIgnored =
        Error.Conflict("BankMovement.NotIgnored", "Only an ignored movement can be restored.");

    public static readonly Error NotLinkedAutomatically =
        Error.Conflict("BankMovement.NotLinkedAutomatically", "Only an automatic link can be undone.");
}
