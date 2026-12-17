using Finance.Application.Abstractions;
using Finance.Domain.Inbox;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Inbox;

public sealed class BankInbox(IFinanceDb db) : IBankInbox
{
    public sealed record Admission(IReadOnlyList<BankMovement> Movements, InboxAddResult Result);

    public static readonly Error AccountNotFound = Error.NotFound("BankInbox.Account", "Account not found.");

    public async Task<Result<InboxAddResult>> AddAsync(InboxBatch batch, CancellationToken ct)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == batch.AccountId, ct))
        {
            return AccountNotFound;
        }

        var identities = batch.Movements.Select(m => m.Draft.Identity.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var known = await db.BankMovements
            .Where(m => m.AccountId == batch.AccountId && identities.Contains(m.Identity))
            .Select(m => m.Identity)
            .ToListAsync(ct);

        var admission = Admit(batch.AccountId, batch.Source, batch.Movements, known.ToHashSet(StringComparer.Ordinal));
        await SuggestAsync(admission.Movements, batch, ct);
        db.BankMovements.AddRange(admission.Movements);
        await db.SaveChangesAsync(ct);
        return admission.Result;
    }

    private async Task SuggestAsync(IReadOnlyList<BankMovement> movements, InboxBatch batch, CancellationToken ct)
    {
        if (movements.Count == 0)
        {
            return;
        }

        var keys = movements.Select(m => m.MerchantKey).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var rules = await db.CategoryRules.Where(r => keys.Contains(r.MerchantKey)).ToDictionaryAsync(r => r.MerchantKey, ct);
        var active = await db.Categories.AsNoTracking().Where(c => c.ArchivedAtUtc == null)
            .ToDictionaryAsync(c => c.Id, c => c.Type, ct);
        var suffixes = batch.Movements
            .GroupBy(m => m.Draft.Identity.Trim(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().CounterpartyAccountSuffix, StringComparer.Ordinal);

        foreach (var movement in movements)
        {
            movement.Suggest(Suggestions.For(movement, suffixes.GetValueOrDefault(movement.Identity), rules, active,
                batch.OwnAccountsBySuffix));
        }
    }

    /// <summary>
    /// Which movements of <paramref name="batch"/> become new inbox items: booked, valid, and with an identity that is
    /// neither in <paramref name="known"/> nor earlier in the batch.
    /// </summary>
    public static Admission Admit(Guid accountId, DataSource source, IReadOnlyList<IncomingMovement> batch,
        IReadOnlySet<string> known)
    {
        var seen = new HashSet<string>(known, StringComparer.Ordinal);
        var added = new List<BankMovement>();
        int knownCount = 0, pending = 0, invalid = 0;
        foreach (var incoming in batch)
        {
            if (!incoming.IsBooked)
            {
                pending++;
                continue;
            }

            var created = BankMovement.Create(accountId, source, incoming.Draft);
            if (created.IsFailure)
            {
                invalid++;
            }
            else if (!seen.Add(created.Value.Identity))
            {
                knownCount++;
            }
            else
            {
                added.Add(created.Value);
            }
        }

        return new Admission(added, new InboxAddResult(added.Count, knownCount, pending, invalid));
    }
}
