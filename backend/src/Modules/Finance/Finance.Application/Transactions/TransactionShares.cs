using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using SharedKernel;

namespace Finance.Application.Transactions;

/// <summary>
/// A person's part of a shared expense, in the expense's currency: someone already known (<paramref name="PersonId"/>)
/// or a name typed while sharing, never both.
/// </summary>
public sealed record ShareRequest(Guid? PersonId, decimal Amount, string? NewPersonName = null)
{
    internal bool NamesOnePerson => PersonId is null != string.IsNullOrWhiteSpace(NewPersonName);
}

/// <summary>A share as shown on its expense.</summary>
public sealed record ShareDto(Guid TransactionId, Guid PersonId, string PersonName, decimal Amount);

public static class ShareErrors
{
    public static readonly Error NotShareable = Error.Validation("Transaction.Shares",
        "Only an expense with one category, paid from your own account, can be shared.");

    public static readonly Error InvalidPerson = Error.Validation("Transaction.Shares.Person",
        "Each share needs a different person.");

    public static readonly Error InvalidAmount = Error.Validation("Transaction.Shares.Amount",
        "Each share must be positive, and together they cannot exceed the expense.");

    public static readonly Error EditTheExpense = Error.Validation("Transaction.Share",
        "A share follows its expense: edit the expense, or delete the share to take that part on.");
}

/// <summary>
/// Keeps the people's shares of an expense in step with it (ADR-0011): each share is a refund of the expense's
/// category in the person's account, so spending counts only the owner's part.
/// </summary>
public static class TransactionShares
{
    /// <param name="expenseId">The expense being edited: people archived since it was shared can keep their part.</param>
    public static async Task<Error?> ValidateAsync(IFinanceDb db, TransactionDraft expense,
        IReadOnlyList<ShareRequest> shares, CancellationToken ct, Guid? expenseId = null)
    {
        if (shares.Count == 0)
        {
            return null;
        }

        if (expense.Type != TransactionType.Expense || expense.IsRefund || expense.Splits is { Count: > 0 })
        {
            return ShareErrors.NotShareable;
        }

        var payer = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == expense.AccountId, ct);
        if (payer is null || payer.Kind == AccountKind.Person)
        {
            return ShareErrors.NotShareable;
        }

        var alreadySharing = expenseId is null
            ? []
            : await db.Transactions.Where(t => t.SharedFromId == expenseId).Select(t => t.AccountId).ToListAsync(ct);
        var matched = SharePeople.Match(shares, await SharePeople.CandidatesAsync(db, shares, ct), alreadySharing);
        if (matched.IsFailure)
        {
            return matched.Error;
        }

        return shares.Any(s => s.Amount <= 0 || decimal.Round(s.Amount, 2) != s.Amount) ||
               shares.Sum(s => s.Amount) > expense.Amount
            ? ShareErrors.InvalidAmount
            : null;
    }

    /// <summary>
    /// Brings the shares of <paramref name="expense"/> in line: with <paramref name="wanted"/> they become exactly
    /// those; without, the current ones keep their amounts and follow the expense's day, category and currency.
    /// A typed name with no match becomes a temporary person, saved together with the expense.
    /// </summary>
    public static async Task<Error?> SyncAsync(IFinanceDb db, Transaction expense, IReadOnlyList<ShareRequest>? wanted,
        DateTimeOffset now, CancellationToken ct)
    {
        var current = await db.Transactions.Where(t => t.SharedFromId == expense.Id).ToListAsync(ct);
        var target = wanted?.Select(s => (s.PersonId, s.Amount)).ToList() ??
                     current.Select(s => (PersonId: (Guid?)s.AccountId, Amount: s.OriginalAmount)).ToList();
        if (target.Count > 0 && (expense.Type != TransactionType.Expense || expense.IsRefund || expense.IsSplit ||
                                 target.Sum(s => s.Amount) > expense.OriginalAmount))
        {
            return wanted is null && target.Sum(s => s.Amount) > expense.OriginalAmount
                ? ShareErrors.InvalidAmount
                : ShareErrors.NotShareable;
        }

        if (wanted is not null && wanted.Any(s => s.PersonId is null))
        {
            var resolved = await ResolveNamesAsync(db, expense, wanted, current, ct);
            if (resolved.IsFailure)
            {
                return resolved.Error;
            }

            target = resolved.Value;
        }

        foreach (var share in current.Where(s => target.All(w => w.PersonId != s.AccountId)))
        {
            share.SoftDelete(now);
        }

        foreach (var (personId, amount) in target)
        {
            if (current.FirstOrDefault(s => s.AccountId == personId) is { } existing)
            {
                if (existing.UpdateShare(expense, amount) is { IsFailure: true } failed)
                {
                    return failed.Error;
                }

                continue;
            }

            var created = Transaction.CreateShare(expense, personId!.Value, amount);
            if (created.IsFailure)
            {
                return created.Error;
            }

            db.Transactions.Add(created.Value);
        }

        return null;
    }

    private static async Task<Result<List<(Guid? PersonId, decimal Amount)>>> ResolveNamesAsync(IFinanceDb db,
        Transaction expense, IReadOnlyList<ShareRequest> wanted, IReadOnlyList<Transaction> current, CancellationToken ct)
    {
        var matched = SharePeople.Match(wanted, await SharePeople.CandidatesAsync(db, wanted, ct),
            current.Select(s => s.AccountId).ToList());
        if (matched.IsFailure)
        {
            return matched.Error;
        }

        var shares = new List<(Guid? PersonId, decimal Amount)>();
        foreach (var match in matched.Value)
        {
            var person = match.Person;
            if (person is null)
            {
                person = Account.CreateTemporaryPerson(match.NewName!, Currency.Base, expense.OccurredOn);
                db.Accounts.Add(person);
            }
            else if (current.All(s => s.AccountId != person.Id))
            {
                person.Restore();
            }

            shares.Add((person.Id, match.Amount));
        }

        return shares;
    }
}
