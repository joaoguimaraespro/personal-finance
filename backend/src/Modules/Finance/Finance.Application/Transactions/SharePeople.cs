using System.Globalization;
using System.Text;
using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Transactions;

/// <summary>A share with the person it belongs to; no person means someone new, called <paramref name="NewName"/>.</summary>
public sealed record ShareMatch(Account? Person, string? NewName, decimal Amount);

/// <summary>Finds who each share of an expense belongs to, by id or by a typed name.</summary>
public static class SharePeople
{
    /// <param name="alreadySharing">People who already have a part of the expense: archived ones can keep it.</param>
    public static Result<List<ShareMatch>> Match(IReadOnlyList<ShareRequest> shares, IReadOnlyCollection<Account> people,
        IReadOnlyCollection<Guid> alreadySharing)
    {
        var matches = new List<ShareMatch>();
        foreach (var share in shares)
        {
            if (!share.NamesOnePerson)
            {
                return ShareErrors.InvalidPerson;
            }

            if (share.PersonId is { } id)
            {
                var person = people.FirstOrDefault(p => p.Id == id && p.IsPerson);
                if (person is null || person.ArchivedAtUtc is not null && !alreadySharing.Contains(id))
                {
                    return ShareErrors.InvalidPerson;
                }

                matches.Add(new ShareMatch(person, null, share.Amount));
                continue;
            }

            var name = share.NewPersonName!.Trim();
            var key = NameKey(name);
            var known = people.Where(p => p.IsPerson && NameKey(p.Name) == key)
                .OrderBy(p => p.ArchivedAtUtc is not null).ThenBy(p => p.IsTemporary).FirstOrDefault();
            matches.Add(new ShareMatch(known, known is null ? name : null, share.Amount));
        }

        var distinct = matches.Select(m => m.Person?.Id.ToString() ?? NameKey(m.NewName!)).Distinct().Count();
        return distinct == matches.Count ? matches : ShareErrors.InvalidPerson;
    }

    /// <summary>The people <paramref name="shares"/> may refer to: everyone when a name was typed.</summary>
    public static async Task<List<Account>> CandidatesAsync(IFinanceDb db, IReadOnlyList<ShareRequest> shares,
        CancellationToken ct)
    {
        var people = db.Accounts.Where(a => a.Kind == AccountKind.Person);
        if (shares.All(s => s.PersonId is not null))
        {
            var ids = shares.Select(s => s.PersonId!.Value).ToList();
            people = people.Where(a => ids.Contains(a.Id));
        }

        return await people.ToListAsync(ct);
    }

    private static string NameKey(string name) =>
        new string(name.Trim().Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray())
            .ToUpperInvariant();
}
