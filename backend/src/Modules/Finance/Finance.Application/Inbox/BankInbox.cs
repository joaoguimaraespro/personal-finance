using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Inbox;

public sealed class BankInbox(IFinanceDb db, TimeProvider clock, ICategorySuggester suggester) : IBankInbox
{
    /// <summary>The new inbox items, the counts, and what happened to each movement in batch order.</summary>
    public sealed record Admission(IReadOnlyList<BankMovement> Movements, InboxAddResult Result,
        IReadOnlyList<InboxAdmission> Outcomes);

    public static readonly Error AccountNotFound = Error.NotFound("BankInbox.Account", "Account not found.");

    public async Task<Result<InboxAddResult>> AddAsync(InboxBatch batch, CancellationToken ct)
    {
        var currency = await db.Accounts.Where(a => a.Id == batch.AccountId).Select(a => a.Currency)
            .FirstOrDefaultAsync(ct);
        if (currency is null)
        {
            return AccountNotFound;
        }

        var admission = await AdmitAsync(batch, ct);
        await SuggestAsync(admission.Movements, batch, ct);
        var linked = DuplicateFinder.Resolve(admission.Movements,
            await LedgerCandidatesAsync(batch.AccountId, currency, admission.Movements, ct), clock.GetUtcNow());
        await SuggestOtherLegsAsync(admission.Movements, ct);
        await SuggestRefundsAsync(batch.AccountId, admission.Movements, ct);
        await SuggestWithAiAsync(admission.Movements, ct);
        db.BankMovements.AddRange(admission.Movements);
        await db.SaveChangesAsync(ct);
        return admission.Result with { Added = admission.Result.Added - linked, Linked = linked };
    }

    public async Task<Result<IReadOnlyList<InboxAdmission>>> PreviewAsync(InboxBatch batch, CancellationToken ct)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == batch.AccountId, ct))
        {
            return AccountNotFound;
        }

        return Result.Success((await AdmitAsync(batch, ct)).Outcomes);
    }

    public async Task MoveAsync(Guid fromAccountId, Guid toAccountId, CancellationToken ct)
    {
        var moving = await db.BankMovements
            .Where(m => m.AccountId == fromAccountId &&
                        !db.BankMovements.Any(o => o.AccountId == toAccountId && o.Identity == m.Identity))
            .ToListAsync(ct);
        foreach (var movement in moving)
        {
            movement.MoveTo(toAccountId);
        }

        var pointing = await db.BankMovements
            .Where(m => m.State == BankMovementState.New && m.SuggestedCounterAccountId == fromAccountId &&
                        m.AccountId != toAccountId)
            .ToListAsync(ct);
        foreach (var movement in pointing)
        {
            movement.Suggest(new InboxSuggestion(movement.SuggestedType, movement.SuggestedCategoryId, toAccountId,
                movement.SuggestionSource));
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<Result> RecordBalanceAsync(Guid accountId, BankBalanceDraft balance, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null)
        {
            return AccountNotFound;
        }

        var now = clock.GetUtcNow();
        var sameDay = await db.BankBalanceReadings
            .FirstOrDefaultAsync(r => r.AccountId == accountId && r.On == balance.On, ct);
        if (sameDay is not null)
        {
            var replaced = sameDay.Replace(account, balance, now);
            if (replaced.IsFailure)
            {
                return replaced;
            }
        }
        else
        {
            var created = BankBalanceReading.Create(account, balance, now);
            if (created.IsFailure)
            {
                return created.Error;
            }

            db.BankBalanceReadings.Add(created.Value);
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task SuggestOtherLegsAsync(IReadOnlyList<BankMovement> added, CancellationToken ct)
    {
        var legs = added.Where(TransferLegs.IsWaitingTransfer).ToList();
        if (legs.Count == 0)
        {
            return;
        }

        var others = legs.Select(m => m.SuggestedCounterAccountId).OfType<Guid>().Distinct().ToList();
        TransferLegs.SuggestOtherSide(legs, await TransferLegs.WaitingAsync(db, others, legs.Min(m => m.BookedOn),
            legs.Max(m => m.BookedOn), ct));
    }

    private async Task<Admission> AdmitAsync(InboxBatch batch, CancellationToken ct)
    {
        if (batch.Movements.Count == 0)
        {
            return Admit(batch.AccountId, batch.Source, [], new HashSet<string>());
        }

        var identities = batch.Movements.Select(m => m.Draft.Identity.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var known = await db.BankMovements
            .Where(m => m.AccountId == batch.AccountId && identities.Contains(m.Identity))
            .Select(m => m.Identity)
            .ToListAsync(ct);
        var from = batch.Movements.Min(m => m.Draft.BookedOn);
        var to = batch.Movements.Max(m => m.Draft.BookedOn);
        var otherSource = await db.BankMovements.AsNoTracking()
            .Where(m => m.AccountId == batch.AccountId && m.Source != batch.Source && m.BookedOn >= from &&
                        m.BookedOn <= to)
            .ToListAsync(ct);
        return Admit(batch.AccountId, batch.Source, batch.Movements, known.ToHashSet(StringComparer.Ordinal),
            otherSource);
    }

    private async Task<List<LedgerCandidate>> LedgerCandidatesAsync(Guid accountId, string accountCurrency,
        IReadOnlyList<BankMovement> movements, CancellationToken ct)
    {
        if (movements.Count == 0)
        {
            return [];
        }

        var from = movements.Min(m => m.BookedOn).AddDays(-DuplicateFinder.WindowDays);
        var to = movements.Max(m => m.BookedOn).AddDays(DuplicateFinder.WindowDays);
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => (t.AccountId == accountId || t.CounterAccountId == accountId) &&
                        t.OccurredOn >= from && t.OccurredOn <= to &&
                        !db.BankMovements.Any(b => b.TransactionId == t.Id &&
                            b.AccountId != (t.AccountId == accountId ? t.CounterAccountId : t.AccountId)))
            .Select(t => new
            {
                t.Id,
                t.OccurredOn,
                t.AccountId,
                t.CounterAccountId,
                t.Type,
                t.IsRefund,
                t.FromOutside,
                t.BaseAmount,
                t.OriginalAmount,
            })
            .ToListAsync(ct);

        return rows
            .Select(t => DuplicateFinder.DirectionOn(accountId, t.AccountId, t.CounterAccountId, t.Type, t.IsRefund,
                    t.FromOutside) is { } direction
                ? new LedgerCandidate(t.Id, t.OccurredOn,
                    accountCurrency == Currency.Base ? t.BaseAmount : t.OriginalAmount, direction)
                : null)
            .OfType<LedgerCandidate>()
            .ToList();
    }

    private async Task SuggestAsync(IReadOnlyList<BankMovement> movements, InboxBatch batch, CancellationToken ct)
    {
        if (movements.Count == 0)
        {
            return;
        }

        var keys = movements.Select(m => m.MerchantKey).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var rules = await db.CategoryRules.Where(r => keys.Contains(r.MerchantKey)).ToDictionaryAsync(r => r.MerchantKey, ct);
        var active = await ActiveCategoryTypesAsync(ct);
        var suffixes = batch.Movements
            .GroupBy(m => m.Draft.Identity.Trim(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CounterpartyAccountSuffix, StringComparer.Ordinal);

        foreach (var movement in movements)
        {
            movement.Suggest(Suggestions.For(movement, suffixes.GetValueOrDefault(movement.Identity), rules, active,
                batch.OwnAccountsBySuffix));
        }
    }

    private async Task SuggestRefundsAsync(Guid accountId, IReadOnlyList<BankMovement> added, CancellationToken ct)
    {
        var expenses = await Refunds.ExpensesAsync(db, accountId, added, ct);
        if (expenses.Count > 0)
        {
            Refunds.Suggest(added, expenses, await ActiveCategoryTypesAsync(ct));
        }
    }

    private Task<Dictionary<Guid, CategoryType>> ActiveCategoryTypesAsync(CancellationToken ct) =>
        db.Categories.AsNoTracking().Where(c => c.ArchivedAtUtc == null).ToDictionaryAsync(c => c.Id, c => c.Type, ct);

    private async Task SuggestWithAiAsync(IReadOnlyList<BankMovement> movements, CancellationToken ct)
    {
        if (movements.Count == 0 ||
            !await db.InboxSettings.AsNoTracking().Select(s => s.AiSuggestionsEnabled).FirstOrDefaultAsync(ct))
        {
            return;
        }

        var categories = await db.Categories.AsNoTracking().Where(c => c.ArchivedAtUtc == null)
            .OrderBy(c => c.SortOrder)
            .Select(c => new ActiveCategory(c.Id, c.Key, c.Name, c.Type))
            .ToListAsync(ct);
        await Suggestions.AddAiSuggestionsAsync(movements, enabled: true, suggester, categories, ct);
    }

    /// <summary>
    /// Which movements of <paramref name="batch"/> become new inbox items: booked, valid, with an identity that is
    /// neither in <paramref name="known"/> nor earlier in the batch, and not already brought by
    /// <paramref name="otherSource"/>.
    /// </summary>
    public static Admission Admit(Guid accountId, DataSource source, IReadOnlyList<IncomingMovement> batch,
        IReadOnlySet<string> known, IReadOnlyList<BankMovement>? otherSource = null)
    {
        var seen = new HashSet<string>(known, StringComparer.Ordinal);
        var outcomes = new InboxAdmission[batch.Count];
        var fresh = new List<(int Index, BankMovement Movement)>();
        for (var i = 0; i < batch.Count; i++)
        {
            if (!batch[i].IsBooked)
            {
                outcomes[i] = InboxAdmission.Pending;
                continue;
            }

            var created = BankMovement.Create(accountId, source, batch[i].Draft);
            if (created.IsFailure)
            {
                outcomes[i] = InboxAdmission.Invalid;
            }
            else if (!seen.Add(created.Value.Identity))
            {
                outcomes[i] = InboxAdmission.Known;
            }
            else
            {
                fresh.Add((i, created.Value));
            }
        }

        var covered = CrossSourceMatcher.Covered(fresh.Select(f => f.Movement).ToList(), otherSource ?? []);
        foreach (var (index, _) in fresh.Where(f => covered.Contains(f.Movement)))
        {
            outcomes[index] = InboxAdmission.Known;
        }

        int Count(InboxAdmission outcome) => outcomes.Count(o => o == outcome);
        return new Admission(fresh.Select(f => f.Movement).Where(m => !covered.Contains(m)).ToList(),
            new InboxAddResult(Count(InboxAdmission.New), Count(InboxAdmission.Known), Count(InboxAdmission.Pending),
                Count(InboxAdmission.Invalid)), outcomes);
    }
}
