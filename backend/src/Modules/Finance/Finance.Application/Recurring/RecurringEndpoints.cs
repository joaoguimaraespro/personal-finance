using Finance.Application.Abstractions;
using Finance.Application.Http;
using Finance.Application.Inbox;
using Finance.Application.Transactions;
using Finance.Domain.Categories;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Recurring;

public sealed record RecurringDto(
    Guid Id,
    string Name,
    TransactionType Type,
    decimal Amount,
    string Currency,
    Guid AccountId,
    Guid? CounterAccountId,
    Guid? CategoryId,
    ExpenseNature? Nature,
    Guid? BucketId,
    string? Description,
    RecurrenceFrequency Frequency,
    int Interval,
    int? DayOfMonth,
    DateOnly StartOn,
    DateOnly? EndOn,
    DateOnly NextDueOn,
    bool IsActive,
    IReadOnlyList<RecurringSplitDto> Splits,
    IReadOnlyList<RecurringShareDto>? Shares = null);

/// <summary>A person who shares each occurrence of a recurring expense, and their percentage.</summary>
public sealed record RecurringShareDto(Guid PersonId, decimal Percent);

/// <summary>A category line of a split recurring item (amount in the item's currency).</summary>
public sealed record RecurringSplitDto(Guid CategoryId, decimal Amount, string? Note);

public sealed record RecurringRequest(
    string Name,
    TransactionType Type,
    decimal Amount,
    string? Currency,
    Guid AccountId,
    RecurrenceFrequency Frequency,
    DateOnly StartOn,
    int? Interval,
    int? DayOfMonth,
    DateOnly? EndOn,
    Guid? CategoryId,
    ExpenseNature? Nature,
    Guid? CounterAccountId,
    Guid? BucketId,
    string? Description,
    IReadOnlyList<SplitLineRequest>? Splits = null,
    IReadOnlyList<RecurringShareDto>? Shares = null)
{
    public RecurringDefinition ToDefinition() => new(Name, Type, Amount, Currency ?? SharedKernel.Currency.Base,
        AccountId, Frequency, StartOn, Interval ?? 1, DayOfMonth, EndOn, CategoryId, Nature, CounterAccountId,
        BucketId, Description, Splits is { Count: > 0 } ? Splits.Select(s => s.ToDomain()).ToList() : null,
        Shares is { Count: > 0 } ? Shares.Select(s => new RecurringShareLine(s.PersonId, s.Percent)).ToList() : null);
}

public sealed class RecurringRequestValidator : AbstractValidator<RecurringRequest>
{
    public RecurringRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(80);
        RuleFor(x => x.Amount).GreaterThan(0);
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Frequency).IsInEnum();
        RuleFor(x => x.Interval).InclusiveBetween(1, RecurringTransaction.MaxDailyInterval)
            .When(x => x.Interval is not null && x.Frequency == RecurrenceFrequency.Daily);
        RuleFor(x => x.Interval).InclusiveBetween(1, RecurringTransaction.MaxInterval)
            .When(x => x.Interval is not null && x.Frequency != RecurrenceFrequency.Daily);
        RuleFor(x => x.DayOfMonth).InclusiveBetween(1, 31).When(x => x.DayOfMonth is not null);
        RuleFor(x => x.DayOfMonth).Null().When(x => x.Frequency == RecurrenceFrequency.Daily)
            .WithMessage("Day of month does not apply to daily items: they repeat every N days from the start date.");
        RuleFor(x => x.EndOn).GreaterThanOrEqualTo(x => x.StartOn).When(x => x.EndOn is not null);
        RuleFor(x => x.Currency).Must(c => c is null || Currency.IsValid(c));
        RuleFor(x => x.Description).MaximumLength(200);
        When(x => x.Splits is { Count: > 0 }, () =>
        {
            RuleForEach(x => x.Splits).ChildRules(line =>
            {
                line.RuleFor(l => l.CategoryId).NotEmpty();
                line.RuleFor(l => l.Amount).GreaterThan(0).PrecisionScale(19, 4, true);
                line.RuleFor(l => l.Note).MaximumLength(SplitRules.MaxNoteLength);
            });
            RuleFor(x => x.Splits!.Sum(l => l.Amount)).Equal(x => x.Amount).OverridePropertyName("Splits")
                .WithMessage("The split lines must add up exactly to the amount.");
        });
    }
}

public sealed record ExpectedDto(
    Guid Id,
    Guid RecurringTransactionId,
    string Name,
    TransactionType Type,
    DateOnly DueOn,
    decimal Amount,
    string Currency,
    ExpectedStatus Status,
    Guid? TransactionId,
    // A split template's lines scaled to this occurrence's amount; empty when not split.
    IReadOnlyList<RecurringSplitDto>? Splits = null,
    ExpectedState State = ExpectedState.ToConfirm,
    DateOnly? BankLastReadOn = null);

/// <summary>Optional overrides when confirming: the real amount/date often differ slightly from the template.</summary>
public sealed record ConfirmExpectedRequest(decimal? Amount, DateOnly? OccurredOn, Guid? AccountId, decimal? FxRate,
    string? Notes);

public static class RecurringEndpoints
{
    /// <summary>Confirmed or skipped proposals returned at most; the pending ones are always complete.</summary>
    public const int MaxResolved = 200;

    public static readonly Error NotFound = Error.NotFound("Recurring.NotFound", "Recurring transaction not found.");
    public static readonly Error ExpectedNotFound = Error.NotFound("Expected.NotFound", "Expected transaction not found.");
    public static readonly Error WaitsForBank = Error.Conflict("Expected.WaitsForBank",
        "The bank brings this movement to the inbox: confirm it there. It can be recorded by hand if it does not arrive.");
    public static readonly Error AlreadyResolved = Error.Conflict("Expected.Resolved", "Already confirmed or skipped.");

    public static void MapRecurring(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/recurring").WithTags("Recurring");

        group.MapGet("/", async (IFinanceDb db, RecurringProposer proposer, CancellationToken ct) =>
        {
            // NextDueOn is the first scheduled date on or after today, even when it is already awaiting confirmation.
            var today = proposer.Today;
            var templates = await db.RecurringTransactions.AsNoTracking().ToListAsync(ct);
            return Results.Ok(templates
                .Select(r => new RecurringDto(r.Id, r.Name, r.Type, r.Amount, r.Currency, r.AccountId,
                    r.CounterAccountId, r.CategoryId, r.Nature, r.BucketId, r.Description, r.Frequency, r.Interval,
                    r.DayOfMonth, r.StartOn, r.EndOn, r.NextOccurrenceOnOrAfter(today) ?? r.NextDueOn, r.IsActive,
                    r.Splits.OrderBy(s => s.Position).Select(s => new RecurringSplitDto(s.CategoryId, s.Amount, s.Note))
                        .ToList(),
                    r.Shares.Select(s => new RecurringShareDto(s.PersonId, s.Percent)).ToList()))
                .OrderBy(r => r.NextDueOn)
                .ToList());
        });

        group.MapPost("/", async (RecurringRequest req, IFinanceDb db, RecurringProposer proposer,
                CancellationToken ct) =>
            (await RecurringCommands.CreateAsync(db, proposer, req.ToDefinition(), ct))
            .ToHttp(r => Results.Created($"/api/recurring/{r.Id}", new { r.Id })))
            .Validate<RecurringRequest>();

        group.MapPut("/{id:guid}", async (Guid id, RecurringRequest req, IFinanceDb db, RecurringProposer proposer,
                    CancellationToken ct) =>
                (await RecurringCommands.UpdateAsync(db, proposer, id, req.ToDefinition(), ct))
                .ToHttp(_ => Results.NoContent()))
            .Validate<RecurringRequest>();

        group.MapPost("/{id:guid}/pause", (Guid id, IFinanceDb db, CancellationToken ct) => SetActive(id, false, db, ct));
        group.MapPost("/{id:guid}/resume", (Guid id, IFinanceDb db, CancellationToken ct) => SetActive(id, true, db, ct));

        group.MapDelete("/{id:guid}", async (Guid id, IFinanceDb db, CancellationToken ct) =>
        {
            var recurring = await db.RecurringTransactions.FindAsync([id], ct);
            if (recurring is null)
            {
                return ResultHttp.Problem(NotFound);
            }

            // Pending proposals go with the template; confirmed ones are already real transactions.
            await db.ExpectedTransactions
                .Where(e => e.RecurringTransactionId == id && e.Status == ExpectedStatus.Pending)
                .ExecuteDeleteAsync(ct);
            db.RecurringTransactions.Remove(recurring);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        var expected = app.MapGroup("/expected").WithTags("Recurring");

        expected.MapGet("/", async (IFinanceDb db, IBankFeeds bankFeeds, RecurringProposer proposer,
            ExpectedStatus? status, CancellationToken ct) =>
        {
            var feeds = await bankFeeds.GetAsync(ct);
            var window = (await InboxEndpoints.SettingsAsync(db, ct)).MatchWindowDays;
            var wanted = status ?? ExpectedStatus.Pending;
            var query =
                from e in db.ExpectedTransactions.AsNoTracking()
                join r in db.RecurringTransactions on e.RecurringTransactionId equals r.Id
                where e.Status == wanted
                orderby e.DueOn
                select new { e, r };
            var rows = await (wanted == ExpectedStatus.Pending ? query : query.Take(MaxResolved)).ToListAsync(ct);
            return Results.Ok(rows.Select(x => new ExpectedDto(x.e.Id, x.r.Id, x.r.Name, x.r.Type, x.e.DueOn,
                x.e.Amount, x.e.Currency, x.e.Status, x.e.TransactionId,
                x.r.SplitLinesFor(x.e.Amount)?.Select(l => new RecurringSplitDto(l.CategoryId, l.Amount, l.Note))
                    .ToList(),
                x.e.Status == ExpectedStatus.Pending
                    ? ExpectedStates.Of(x.r, x.e.DueOn, feeds, window, proposer.Today)
                    : ExpectedState.ToConfirm,
                ExpectedStates.Feed(x.r, feeds)?.LastReadOn)));
        });

        expected.MapPost("/{id:guid}/confirm", async (Guid id, ConfirmExpectedRequest? req, IFinanceDb db,
                IBankFeeds feeds, TimeProvider clock, CancellationToken ct) =>
            (await RecurringCommands.ConfirmAsync(db, feeds, id, req, clock.GetUtcNow(), ct))
            .ToHttp(t => Results.Ok(new { TransactionId = t.Id })));

        expected.MapPost("/{id:guid}/skip", async (Guid id, IFinanceDb db, TimeProvider clock, CancellationToken ct) =>
            (await RecurringCommands.SkipAsync(db, id, clock.GetUtcNow(), ct)).ToHttp(_ => Results.NoContent()));
    }

    private static async Task<IResult> SetActive(Guid id, bool active, IFinanceDb db, CancellationToken ct)
    {
        var recurring = await db.RecurringTransactions.FindAsync([id], ct);
        if (recurring is null)
        {
            return ResultHttp.Problem(NotFound);
        }

        recurring.SetActive(active);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
