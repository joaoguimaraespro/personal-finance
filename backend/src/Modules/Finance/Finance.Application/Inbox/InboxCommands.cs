using Finance.Application.Abstractions;
using Finance.Application.Interest;
using Finance.Application.Recurring;
using Finance.Application.Sharing;
using Finance.Application.Transactions;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Inbox;

/// <summary>
/// How the owner files an inbox item. Every field is optional: what is left out comes from the suggestion. A
/// <see cref="FxRate"/> is needed only for a movement in another currency than the euro. With an
/// <see cref="ExpectedId"/> the movement fulfils that recurring entry, which says the type, category and accounts.
/// </summary>
public sealed record ConfirmRequest(
    TransactionType? Type = null,
    Guid? CategoryId = null,
    ExpenseNature? Nature = null,
    Guid? CounterAccountId = null,
    string? Description = null,
    decimal? FxRate = null,
    Guid? ExpectedId = null);

public sealed record ConfirmAllResult(int Confirmed, int Skipped);

/// <summary>
/// The owner's decisions on inbox items. Confirming creates the ledger transaction through
/// <see cref="TransactionCommands.CreateAsync"/>, so it gets the same checks and audit trail as a manual entry, with
/// the movement's source and identity; it also teaches the merchant's rule, which then suggests the same for the
/// merchant's other waiting items. Linking creates nothing.
/// </summary>
public static class InboxCommands
{
    private sealed record Booking(Transaction Transaction, CategoryRule? Learned);

    public static string ExternalId(BankMovement movement) => $"bank:{movement.Id}";

    public static async Task<Result<Transaction>> ConfirmAsync(IFinanceDb db, InterestAccrualService interest,
        TimeProvider clock, Guid movementId, ConfirmRequest request, CancellationToken ct)
    {
        var booked = await BookAsync(db, interest, clock, movementId, request, ct);
        if (booked.IsFailure)
        {
            return booked.Error;
        }

        if (booked.Value.Learned is { } rule)
        {
            await Suggestions.RefreshWaitingAsync(db, [rule], ct);
        }

        return booked.Value.Transaction;
    }

    private static async Task<Result<Booking>> BookAsync(IFinanceDb db, InterestAccrualService interest,
        TimeProvider clock, Guid movementId, ConfirmRequest request, CancellationToken ct)
    {
        var movement = await db.BankMovements.FirstOrDefaultAsync(m => m.Id == movementId, ct);
        if (movement is null)
        {
            return BankMovementErrors.NotFound;
        }

        if (movement.State != BankMovementState.New)
        {
            return BankMovementErrors.NotNew;
        }

        if (request.ExpectedId is { } expectedId)
        {
            return await FulfilAsync(db, interest, clock, movement, expectedId, request, ct);
        }

        var draft = DraftFor(movement, request);
        if (draft.IsFailure)
        {
            return draft.Error;
        }

        var created = await TransactionCommands.CreateAsync(db, interest, draft.Value, movement.Source, ct,
            externalId: ExternalId(movement));
        if (created.IsFailure)
        {
            return created.Error;
        }

        var now = clock.GetUtcNow();
        movement.Confirm(created.Value.Id, now);
        await LinkOtherLegAsync(db, movement, created.Value, now, ct);
        var learned = await LearnAsync(db, movement, created.Value, now, ct);
        await db.SaveChangesAsync(ct);
        return new Booking(created.Value, learned);
    }

    private static async Task<Result<Booking>> FulfilAsync(IFinanceDb db, InterestAccrualService interest,
        TimeProvider clock, BankMovement movement, Guid expectedId, ConfirmRequest request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var fulfilled = await RecurringCommands.FulfilAsync(db, expectedId, movement, ExternalId(movement), request.FxRate,
            request.Description, now, ct);
        if (fulfilled.IsFailure)
        {
            return fulfilled.Error;
        }

        var transaction = fulfilled.Value;
        movement.Confirm(transaction.Id, now);
        await LinkOtherLegAsync(db, movement, transaction, now, ct);
        var learned = await LearnAsync(db, movement, transaction, now, ct);
        await db.SaveChangesAsync(ct);
        Guid?[] touched = [transaction.AccountId, transaction.CounterAccountId];
        await TemporaryPeople.SyncAsync(db, transaction.Id, touched, now, ct);
        await interest.TryRecalculateAsync(touched, ct);
        return new Booking(transaction, learned);
    }

    /// <summary>
    /// Confirms, as suggested, every item that is ready (<see cref="BankMovement.IsReadyToConfirm"/>), or only those
    /// of <paramref name="ids"/> when given. A recurring entry is confirmed when the amount is the expected one; another
    /// amount, several candidates, an entry already recorded and a payment with a person wait for the owner. What the confirmations teach reaches the other waiting items only at the
    /// end, so nothing is booked under a suggestion the owner has not seen.
    /// </summary>
    public static async Task<ConfirmAllResult> ConfirmAllAsync(IFinanceDb db, InterestAccrualService interest,
        TimeProvider clock, CancellationToken ct, IReadOnlyCollection<Guid>? ids = null)
    {
        var query = db.BankMovements.Where(m => m.State == BankMovementState.New);
        if (ids is not null)
        {
            query = query.Where(m => ids.Contains(m.Id));
        }

        var open = await query.OrderBy(m => m.BookedOn).ToListAsync(ct);
        var matches = open.Count == 0 ? new Dictionary<Guid, InboxMatches>() : await InboxMatching.ForWaitingAsync(db, ct);
        var people = await Suggestions.PeopleAsync(db, ct);
        var ready = open
            .Select(m => (Movement: m, Request: ReadyRequest(m, matches.GetValueOrDefault(m.Id, InboxMatches.None), people)))
            .Where(r => r.Request is not null)
            .OrderBy(r => r.Request!.ExpectedId is null)
            .ToList();
        var confirmed = 0;
        var learned = new HashSet<CategoryRule>();
        foreach (var (movement, request) in ready)
        {
            if (movement.State != BankMovementState.New)
            {
                continue;
            }

            var booked = await BookAsync(db, interest, clock, movement.Id, request!, ct);
            if (booked.IsFailure)
            {
                continue;
            }

            confirmed++;
            if (booked.Value.Learned is { } rule)
            {
                learned.Add(rule);
            }
        }

        await Suggestions.RefreshWaitingAsync(db, learned, ct);

        return new ConfirmAllResult(confirmed, open.Count(m => m.State == BankMovementState.New));
    }

    /// <summary>How "Confirm all" files a waiting movement; null when it is left for the owner.</summary>
    public static ConfirmRequest? ReadyRequest(BankMovement movement, InboxMatches found, IReadOnlySet<Guid> people)
    {
        if (found.Match is { Kind: InboxMatchKind.Recurring, Difference: 0m } entry)
        {
            return new ConfirmRequest(ExpectedId: entry.Id);
        }

        var isPayment = movement.SuggestedCounterAccountId is { } other && people.Contains(other);
        return found.IsEmpty && movement.IsReadyToConfirm() && !isPayment ? new ConfirmRequest() : null;
    }

    /// <summary>The movement is already in the ledger as <paramref name="transactionId"/>: record it, create nothing.</summary>
    public static async Task<Result> LinkAsync(IFinanceDb db, TimeProvider clock, Guid movementId, Guid transactionId,
        CancellationToken ct)
    {
        var movement = await db.BankMovements.FirstOrDefaultAsync(m => m.Id == movementId, ct);
        if (movement is null)
        {
            return BankMovementErrors.NotFound;
        }

        var transaction = await db.Transactions.AsNoTracking()
            .Where(t => t.Id == transactionId)
            .Select(t => new { t.AccountId, t.CounterAccountId })
            .FirstOrDefaultAsync(ct);
        if (transaction is null)
        {
            return TransactionErrors.NotFound;
        }

        if (transaction.AccountId != movement.AccountId && transaction.CounterAccountId != movement.AccountId)
        {
            return InboxErrors.TransactionOnAnotherAccount;
        }

        var other = OtherAccount(movement.AccountId, transaction.AccountId, transaction.CounterAccountId);
        if (await db.BankMovements.AnyAsync(m => m.TransactionId == transactionId && m.AccountId != other, ct))
        {
            return InboxErrors.TransactionAlreadyLinked;
        }

        var linked = movement.Link(transactionId, automatically: false, clock.GetUtcNow());
        if (linked.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return linked;
    }

    public static Task<Result> IgnoreAsync(IFinanceDb db, TimeProvider clock, Guid movementId, CancellationToken ct) =>
        DecideAsync(db, movementId, m => m.Ignore(clock.GetUtcNow()), ct);

    public static Task<Result> RestoreAsync(IFinanceDb db, Guid movementId, CancellationToken ct) =>
        DecideAsync(db, movementId, m => m.Restore(), ct);

    /// <summary>Undoes an automatic link: the movement goes back to the inbox and the transaction is free again.</summary>
    public static Task<Result> UnlinkAsync(IFinanceDb db, Guid movementId, CancellationToken ct) =>
        DecideAsync(db, movementId, m => m.Unlink(), ct);

    /// <summary>The ledger draft for confirming <paramref name="movement"/>, from the request or else the suggestion.</summary>
    public static Result<TransactionDraft> DraftFor(BankMovement movement, ConfirmRequest request)
    {
        var type = request.Type ?? movement.SuggestedType;
        var incoming = movement.Direction == MovementDirection.In;
        var suggestedCategory = type == movement.SuggestedType ? movement.SuggestedCategoryId : null;
        var description = request.Description ?? movement.Counterparty ?? movement.Description;
        TransactionDraft Draft(Guid accountId, Guid? category = null, Guid? counter = null, bool refund = false) =>
            new(type, movement.BookedOn, movement.Amount, movement.Currency, accountId,
                CategoryId: category, Nature: request.Nature, CounterAccountId: counter, FxRate: request.FxRate,
                Description: description, IsRefund: refund);

        switch (type)
        {
            case TransactionType.Expense:
                return Draft(movement.AccountId, request.CategoryId ?? suggestedCategory, refund: incoming);
            case TransactionType.Income when incoming:
                return Draft(movement.AccountId, request.CategoryId ?? suggestedCategory);
            case TransactionType.Transfer:
                var other = request.CounterAccountId ??
                            (movement.SuggestedType == TransactionType.Transfer ? movement.SuggestedCounterAccountId : null);
                if (other is not { } otherAccount)
                {
                    return InboxErrors.CounterAccountRequired;
                }

                return incoming
                    ? Draft(otherAccount, counter: movement.AccountId)
                    : Draft(movement.AccountId, counter: otherAccount);
            default:
                return InboxErrors.TypeDoesNotFitDirection;
        }
    }

    /// <summary>What the merchant's rule learns from a confirmation; refunds teach nothing.</summary>
    public static RuleTarget? RuleTargetFor(TransactionDraft draft, Guid movementAccountId) => draft switch
    {
        { IsRefund: true } => null,
        { Type: TransactionType.Transfer } => new RuleTarget(TransactionType.Transfer, null, null,
            draft.AccountId == movementAccountId ? draft.CounterAccountId : draft.AccountId),
        { Type: TransactionType.Expense or TransactionType.Income } =>
            new RuleTarget(draft.Type, draft.CategoryId, draft.Type == TransactionType.Expense ? draft.Nature : null,
                null),
        _ => null,
    };

    /// <summary>A transfer is one transaction: its other side, when it waits in the inbox, is linked to it.</summary>
    private static async Task LinkOtherLegAsync(IFinanceDb db, BankMovement movement, Transaction transaction,
        DateTimeOffset now, CancellationToken ct)
    {
        if (transaction.Type != TransactionType.Transfer ||
            OtherAccount(movement.AccountId, transaction.AccountId, transaction.CounterAccountId) is not { } other)
        {
            return;
        }

        var waiting = await TransferLegs.WaitingAsync(db, [other], movement.BookedOn, movement.BookedOn, ct);
        TransferLegs.Find(movement, other, waiting)?.Link(transaction.Id, automatically: true, now);
    }

    private static Guid? OtherAccount(Guid accountId, Guid transactionAccountId, Guid? counterAccountId) =>
        transactionAccountId == accountId ? counterAccountId : transactionAccountId;

    private static async Task<CategoryRule?> LearnAsync(IFinanceDb db, BankMovement movement, Transaction transaction,
        DateTimeOffset now, CancellationToken ct)
    {
        var draft = new TransactionDraft(transaction.Type, transaction.OccurredOn, transaction.OriginalAmount,
            transaction.OriginalCurrency, transaction.AccountId, transaction.CategoryId, transaction.Nature,
            transaction.CounterAccountId, IsRefund: transaction.IsRefund);
        if (movement.MerchantKey is not { } key || RuleTargetFor(draft, movement.AccountId) is not { } target)
        {
            return null;
        }

        var rule = await db.CategoryRules.FirstOrDefaultAsync(r => r.MerchantKey == key, ct);
        if (rule is null)
        {
            var created = CategoryRule.FromConfirmation(key, target, now);
            if (created.IsFailure)
            {
                return null;
            }

            db.CategoryRules.Add(created.Value);
            return created.Value;
        }

        return rule.Learn(target, now).IsSuccess ? rule : null;
    }

    private static async Task<Result> DecideAsync(IFinanceDb db, Guid movementId, Func<BankMovement, Result> decide,
        CancellationToken ct)
    {
        var movement = await db.BankMovements.FirstOrDefaultAsync(m => m.Id == movementId, ct);
        if (movement is null)
        {
            return BankMovementErrors.NotFound;
        }

        var decided = decide(movement);
        if (decided.IsSuccess)
        {
            await db.SaveChangesAsync(ct);
        }

        return decided;
    }
}

public static class InboxErrors
{
    public static readonly Error TypeDoesNotFitDirection = Error.Validation("Inbox.Type",
        "Money that left the account is an expense or a transfer; money that came in is an income, a refund or a transfer.");

    public static readonly Error EntryDoesNotFit = Error.Validation("Inbox.Expected",
        "The recurring entry is on another account or moves money the other way.");

    public static readonly Error CounterAccountRequired =
        Error.Validation("Inbox.CounterAccount", "A transfer needs the other account.");

    public static readonly Error TransactionOnAnotherAccount =
        Error.Validation("Inbox.Transaction", "The transaction is on another account.");

    public static readonly Error TransactionAlreadyLinked =
        Error.Conflict("Inbox.TransactionLinked", "The transaction is already linked to another bank movement.");
}
