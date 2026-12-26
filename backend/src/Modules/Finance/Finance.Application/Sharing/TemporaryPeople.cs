using Finance.Application.Abstractions;
using Finance.Application.Accounts;
using Finance.Domain.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Finance.Application.Sharing;

/// <summary>Temporary people are listed only while money is owed either way: settling up archives them.</summary>
public static class TemporaryPeople
{
    /// <summary>
    /// Archives or restores the temporary people a saved change touched: those among <paramref name="accountIds"/> and
    /// everyone who has, or had, a share of <paramref name="transactionId"/>.
    /// </summary>
    public static async Task SyncAsync(IFinanceDb db, Guid transactionId, IEnumerable<Guid?> accountIds,
        DateTimeOffset now, CancellationToken ct)
    {
        var ids = accountIds.OfType<Guid>().Distinct().ToList();
        var people = await db.Accounts
            .Where(a => a.Kind == AccountKind.Person && a.IsTemporary && (ids.Contains(a.Id) ||
                db.Transactions.IgnoreQueryFilters().Any(t => t.SharedFromId == transactionId && t.AccountId == a.Id)))
            .ToListAsync(ct);
        if (people.Count == 0)
        {
            return;
        }

        var balances = await AccountBalances.ComputeAsync(db, people, null, ct);
        foreach (var person in people)
        {
            Apply(person, balances[person.Id], now);
        }

        await db.SaveChangesAsync(ct);
    }

    public static void Apply(Account person, decimal balance, DateTimeOffset now)
    {
        if (!person.IsTemporary)
        {
            return;
        }

        if (balance != 0)
        {
            person.Restore();
        }
        else if (person.ArchivedAtUtc is null)
        {
            person.Archive(now);
        }
    }
}
