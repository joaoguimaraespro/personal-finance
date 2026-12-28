using Finance.Application.Abstractions;
using Finance.Application.Http;
using Finance.Application.Interest;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Finance.Application.Inbox;

/// <summary>Which list of the inbox: waiting for a decision, ignored, or linked automatically to a typed transaction.</summary>
public enum InboxList
{
    New = 0,
    Ignored = 1,
    AutoLinked = 2,
}

public sealed record InboxTransactionDto(Guid Id, DateOnly OccurredOn, string? Description, decimal Amount);

public sealed record InboxItemDto(
    Guid Id,
    Guid AccountId,
    string AccountName,
    DateOnly BookedOn,
    decimal Amount,
    string Currency,
    MovementDirection Direction,
    string? Description,
    string? Counterparty,
    TransactionType SuggestedType,
    Guid? SuggestedCategoryId,
    Guid? SuggestedCounterAccountId,
    SuggestionSource SuggestionSource,
    bool IsFlagged,
    IReadOnlyList<InboxTransactionDto> DuplicateCandidates,
    InboxTransactionDto? LinkedTransaction,
    InboxMatch? Match = null,
    IReadOnlyList<InboxMatch>? MatchCandidates = null);

public sealed record LinkRequest(Guid TransactionId);

public sealed record ConfirmAllRequest(IReadOnlyList<Guid>? Ids);

/// <summary>The inbox preferences. In a request, what is left out keeps its value.</summary>
public sealed record InboxSettingsDto(bool? AiSuggestionsEnabled, decimal? AmountTolerancePercent = null,
    int? MatchWindowDays = null);

/// <summary>
/// The review inbox for synced and imported bank movements. Nothing here counts in the ledger until it is confirmed
/// (a new transaction) or linked (an existing one).
/// </summary>
public static class InboxEndpoints
{
    /// <summary>The most items one list returns, newest first.</summary>
    public const int MaxItems = 500;

    public static void MapInbox(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/inbox").WithTags("Inbox");

        group.MapGet("/", async (IFinanceDb db, InboxList? state, Guid? accountId, CancellationToken ct) =>
            Results.Ok(await ListAsync(db, state ?? InboxList.New, accountId, ct)));

        group.MapGet("/count", async (IFinanceDb db, CancellationToken ct) =>
            Results.Ok(new { New = await CountNewAsync(db, ct) }));

        group.MapGet("/{id:guid}/options", async (Guid id, IFinanceDb db, CancellationToken ct) =>
            (await InboxMatching.OptionsAsync(db, id, ct)).ToHttp(Results.Ok));

        group.MapPost("/{id:guid}/confirm", async (Guid id, ConfirmRequest? req, IFinanceDb db,
                InterestAccrualService interest, TimeProvider clock, CancellationToken ct) =>
            (await InboxCommands.ConfirmAsync(db, interest, clock, id, req ?? new ConfirmRequest(), ct))
            .ToHttp(t => Results.Created($"/api/transactions/{t.Id}", new { TransactionId = t.Id })));

        group.MapPost("/confirm-all", async (ConfirmAllRequest? req, IFinanceDb db, InterestAccrualService interest,
                TimeProvider clock, CancellationToken ct) =>
            Results.Ok(await InboxCommands.ConfirmAllAsync(db, interest, clock, ct, req?.Ids)));

        group.MapPost("/{id:guid}/link", async (Guid id, LinkRequest req, IFinanceDb db, TimeProvider clock,
                CancellationToken ct) =>
            (await InboxCommands.LinkAsync(db, clock, id, req.TransactionId, ct)).ToHttp());

        group.MapPost("/{id:guid}/ignore", async (Guid id, IFinanceDb db, TimeProvider clock, CancellationToken ct) =>
            (await InboxCommands.IgnoreAsync(db, clock, id, ct)).ToHttp());

        group.MapPost("/{id:guid}/restore", async (Guid id, IFinanceDb db, CancellationToken ct) =>
            (await InboxCommands.RestoreAsync(db, id, ct)).ToHttp());

        group.MapPost("/{id:guid}/unlink", async (Guid id, IFinanceDb db, CancellationToken ct) =>
            (await InboxCommands.UnlinkAsync(db, id, ct)).ToHttp());

        group.MapGet("/settings", async (IFinanceDb db, CancellationToken ct) =>
        {
            var settings = await SettingsAsync(db, ct);
            return Results.Ok(new InboxSettingsDto(settings.AiSuggestionsEnabled, settings.AmountTolerancePercent,
                settings.MatchWindowDays));
        });

        group.MapPut("/settings", async (InboxSettingsDto req, IFinanceDb db, CancellationToken ct) =>
        {
            var settings = await db.InboxSettings.FirstOrDefaultAsync(ct);
            if (settings is null)
            {
                settings = InboxSettings.CreateDefault();
                db.InboxSettings.Add(settings);
            }

            var matching = settings.SetMatching(req.AmountTolerancePercent ?? settings.AmountTolerancePercent,
                req.MatchWindowDays ?? settings.MatchWindowDays);
            if (matching.IsFailure)
            {
                return ResultHttp.Problem(matching.Error);
            }

            settings.SetAiSuggestions(req.AiSuggestionsEnabled ?? settings.AiSuggestionsEnabled);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapRules();
    }

    /// <summary>The owner's preferences, or the defaults while nothing was saved.</summary>
    public static async Task<InboxSettings> SettingsAsync(IFinanceDb db, CancellationToken ct) =>
        await db.InboxSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? InboxSettings.CreateDefault();

    public static Task<int> CountNewAsync(IFinanceDb db, CancellationToken ct) =>
        db.BankMovements.CountAsync(m => m.State == BankMovementState.New, ct);

    public static async Task<IReadOnlyList<InboxItemDto>> ListAsync(IFinanceDb db, InboxList list, Guid? accountId,
        CancellationToken ct)
    {
        var query = db.BankMovements.AsNoTracking();
        query = list switch
        {
            InboxList.Ignored => query.Where(m => m.State == BankMovementState.Ignored),
            InboxList.AutoLinked => query.Where(m => m.State == BankMovementState.Linked && m.LinkedAutomatically),
            _ => query.Where(m => m.State == BankMovementState.New),
        };
        if (accountId is { } account)
        {
            query = query.Where(m => m.AccountId == account);
        }

        var movements = await query.OrderByDescending(m => m.BookedOn).ThenBy(m => m.Identity).Take(MaxItems)
            .ToListAsync(ct);
        if (movements.Count == 0)
        {
            return [];
        }

        var accountIds = movements.Select(m => m.AccountId).Distinct().ToList();
        var names = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var transactionIds = movements.SelectMany(m => m.DuplicateCandidates)
            .Concat(movements.Select(m => m.TransactionId).OfType<Guid>())
            .Distinct().ToList();
        var transactions = await db.Transactions.AsNoTracking().Where(t => transactionIds.Contains(t.Id))
            .Select(t => new InboxTransactionDto(t.Id, t.OccurredOn, t.Description, t.OriginalAmount))
            .ToDictionaryAsync(t => t.Id, ct);

        var matches = list == InboxList.New
            ? await InboxMatching.ForWaitingAsync(db, ct)
            : new Dictionary<Guid, InboxMatches>();

        return movements.Select(m => (Movement: m, Found: matches.GetValueOrDefault(m.Id, InboxMatches.None)))
            .Select(x => ToDto(x.Movement, x.Found, names, transactions)).ToList();
    }

    private static InboxItemDto ToDto(BankMovement m, InboxMatches found, IReadOnlyDictionary<Guid, string> names,
        IReadOnlyDictionary<Guid, InboxTransactionDto> transactions) =>
        new InboxItemDto(m.Id, m.AccountId, names.GetValueOrDefault(m.AccountId, ""),
            m.BookedOn, m.Amount, m.Currency, m.Direction, m.Description, m.Counterparty, m.SuggestedType,
            m.SuggestedCategoryId, m.SuggestedCounterAccountId, m.SuggestionSource, m.IsFlagged,
            m.IsFlagged
                ? m.DuplicateCandidates.Select(transactions.GetValueOrDefault).OfType<InboxTransactionDto>().ToList()
                : [],
            m.TransactionId is { } linked ? transactions.GetValueOrDefault(linked) : null,
            found.Match, found.Candidates);
}
