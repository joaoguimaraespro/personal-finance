using Finance.Domain.Inbox;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;

namespace Finance.Application.Inbox;

public enum InboxMatchKind
{
    /// <summary>A recurring entry that waits: confirming the movement fulfils it.</summary>
    Recurring = 0,

    /// <summary>A recurring entry the owner recorded by hand: the movement is linked to its transaction.</summary>
    AlreadyRecorded = 1,

    /// <summary>A payment from someone who owes the owner, or to someone the owner owes.</summary>
    Person = 2,
}

/// <summary>What a waiting movement is taken for, with the figures the owner sees before confirming.</summary>
/// <param name="Id">The entry, the transaction or the person, by <paramref name="Kind"/>.</param>
/// <param name="ShowsMonth">The entry is named by its month; else by its day (weekly and daily entries).</param>
/// <param name="Difference">How much more than expected the movement is; negative when it is less.</param>
/// <param name="Balance">What the person owes the owner now (negative: the owner owes them).</param>
public sealed record InboxMatch(
    InboxMatchKind Kind,
    Guid Id,
    string Name,
    DateOnly? DueOn = null,
    bool ShowsMonth = false,
    decimal? ExpectedAmount = null,
    string? ExpectedCurrency = null,
    decimal? Difference = null,
    decimal? TolerancePercent = null,
    decimal? Balance = null,
    decimal? BalanceAfter = null);

/// <summary>The one thing a movement is taken for, or several that fit equally well with none chosen.</summary>
public sealed record InboxMatches(InboxMatch? Match, IReadOnlyList<InboxMatch> Candidates)
{
    public static readonly InboxMatches None = new(null, []);

    public bool IsEmpty => Match is null && Candidates.Count == 0;
}

/// <summary>How far from the expected amount (percent) and day a movement can be and still match.</summary>
public sealed record MatchRules(decimal TolerancePercent, int WindowDays);

/// <summary>A recurring entry that still waits.</summary>
public sealed record ExpectedEntry(Guid Id, RecurringTransaction Template, DateOnly DueOn, decimal Amount,
    string Currency);

/// <summary>A recurring entry recorded by hand, whose transaction no bank movement is linked to.</summary>
public sealed record RecordedEntry(Guid TransactionId, RecurringTransaction Template, DateOnly DueOn,
    DateOnly OccurredOn, decimal Amount, string Currency);

/// <summary>An active person: what they owe the owner (negative: the owner owes them) and each open share.</summary>
public sealed record OpenPerson(Guid Id, string Name, string Currency, decimal Balance,
    IReadOnlyList<decimal> OpenShares);

public sealed record MatchPool(
    IReadOnlyList<ExpectedEntry> Expected,
    IReadOnlyList<RecordedEntry> Recorded,
    IReadOnlyList<OpenPerson> People,
    IReadOnlyList<CategoryRule> Learned);

/// <summary>
/// Recognises waiting movements as recurring entries or as payments with people. It only proposes: nothing is booked
/// or settled until the owner confirms. An entry goes to one movement of each account it moves money on, so both sides
/// of a transfer are recognised.
/// </summary>
public static class InboxMatcher
{
    private const int FiledBeforeScore = int.MaxValue;

    private sealed record Rank(bool UnknownMerchant, decimal AmountApart, int DaysApart) : IComparable<Rank>
    {
        public int CompareTo(Rank? other) => other is null
            ? 1
            : (UnknownMerchant, AmountApart, DaysApart).CompareTo(
                (other.UnknownMerchant, other.AmountApart, other.DaysApart));
    }

    private sealed record Fit(BankMovement Movement, InboxMatch Match, Rank Rank);

    public static IReadOnlyDictionary<Guid, InboxMatches> Match(IReadOnlyList<BankMovement> movements, MatchPool pool,
        MatchRules rules)
    {
        var open = movements.Where(m => m.State == BankMovementState.New && !m.IsFlagged).ToList();
        var learned = pool.Learned.ToDictionary(r => r.MerchantKey, StringComparer.Ordinal);
        var people = pool.People.Select(p => p.Id).ToHashSet();
        var entries = MatchEntries(open, pool, rules, learned, people);
        return movements.ToDictionary(m => m.Id, m => entries.GetValueOrDefault(m.Id) ??
            (open.Contains(m) ? MatchPerson(m, pool.People, learned) : InboxMatches.None));
    }

    /// <summary>An entry seen from a movement, whatever the amount or the day.</summary>
    public static InboxMatch Describe(BankMovement movement, ExpectedEntry entry, decimal? tolerancePercent = null) =>
        Describe(movement, InboxMatchKind.Recurring, entry.Id, entry.Template, entry.DueOn, entry.Amount,
            entry.Currency, tolerancePercent);

    /// <summary>A person seen from a movement: what is owed now and what would be after it.</summary>
    public static InboxMatch Describe(BankMovement movement, OpenPerson person) => new(InboxMatchKind.Person, person.Id,
        person.Name, Balance: person.Balance, BalanceAfter: movement.Direction == MovementDirection.In
            ? person.Balance - movement.Amount
            : person.Balance + movement.Amount);

    /// <summary>The movement is on one of the entry's accounts and moves money in the entry's direction.</summary>
    public static bool IsSameFlow(BankMovement movement, RecurringTransaction template) =>
        DuplicateFinder.DirectionOn(movement.AccountId, template.AccountId, template.CounterAccountId, template.Type,
            isRefund: false, fromOutside: false) == movement.Direction;

    private static Dictionary<Guid, InboxMatches> MatchEntries(List<BankMovement> open, MatchPool pool,
        MatchRules rules, Dictionary<string, CategoryRule> learned, HashSet<Guid> people)
    {
        var fits = new List<Fit>();
        foreach (var movement in open)
        {
            var rule = movement.MerchantKey is { } key ? learned.GetValueOrDefault(key) : null;
            fits.AddRange(pool.Expected
                .Select(e => FitOf(movement, e.Template, e.DueOn, e.Amount, e.Currency, rules, rule, people,
                    () => Describe(movement, e, rules.TolerancePercent)))
                .OfType<Fit>());
            fits.AddRange(pool.Recorded
                .Select(e => FitOf(movement, e.Template, e.OccurredOn, e.Amount, e.Currency, rules, rule, people,
                    () => Describe(movement, InboxMatchKind.AlreadyRecorded, e.TransactionId, e.Template, e.DueOn,
                        e.Amount, e.Currency, rules.TolerancePercent)))
                .OfType<Fit>());
        }

        var result = new Dictionary<Guid, InboxMatches>();
        var chosen = new HashSet<(Guid Entry, Guid Account)>();
        var offered = new Dictionary<(Guid Entry, Guid Account), Rank>();
        foreach (var best in fits.OrderBy(f => f.Rank).ThenBy(f => f.Movement.BookedOn))
        {
            if (result.ContainsKey(best.Movement.Id) || !IsFree(best))
            {
                continue;
            }

            var equal = fits.Where(f => f.Movement == best.Movement && f.Rank == best.Rank && IsFree(f)).ToList();
            if (equal.Count == 1)
            {
                chosen.Add(KeyOf(best));
                result[best.Movement.Id] = new InboxMatches(best.Match, []);
                continue;
            }

            foreach (var fit in equal)
            {
                offered[KeyOf(fit)] = best.Rank;
            }

            result[best.Movement.Id] = new InboxMatches(null, equal.Select(f => f.Match).ToList());
        }

        return result;

        static (Guid, Guid) KeyOf(Fit fit) => (fit.Match.Id, fit.Movement.AccountId);

        bool IsFree(Fit fit) => !chosen.Contains(KeyOf(fit)) &&
                                (!offered.TryGetValue(KeyOf(fit), out var rank) || rank == fit.Rank);
    }

    private static Fit? FitOf(BankMovement movement, RecurringTransaction template, DateOnly on, decimal amount,
        string currency, MatchRules rules, CategoryRule? rule, HashSet<Guid> people, Func<InboxMatch> describe)
    {
        var amountApart = Math.Abs(movement.Amount - amount);
        var daysApart = Math.Abs(movement.BookedOn.DayNumber - on.DayNumber);
        if (!IsSameFlow(movement, template) || movement.Currency != currency || daysApart > rules.WindowDays ||
            amountApart > amount * rules.TolerancePercent / 100m || GoesElsewhere(movement, template, people))
        {
            return null;
        }

        var agrees = rule is null ? null : Agrees(rule, movement, template, people);
        return agrees == false ? null : new Fit(movement, describe(), new Rank(agrees is null, amountApart, daysApart));
    }

    private static bool GoesElsewhere(BankMovement movement, RecurringTransaction template, HashSet<Guid> people) =>
        movement.SuggestedType == TransactionType.Transfer && movement.SuggestedCounterAccountId is { } other &&
        !people.Contains(other) && other != OtherSide(movement, template);

    /// <summary>Whether what the owner filed the merchant as is this entry; null when the rule says nothing here.</summary>
    private static bool? Agrees(CategoryRule rule, BankMovement movement, RecurringTransaction template,
        HashSet<Guid> people)
    {
        if (rule.Type == TransactionType.Transfer)
        {
            return rule.CounterAccountId is not { } other || people.Contains(other)
                ? null
                : other == OtherSide(movement, template);
        }

        var plain = movement.Direction == MovementDirection.In ? TransactionType.Income : TransactionType.Expense;
        if (rule.Type != plain || rule.CategoryId is not { } category)
        {
            return null;
        }

        return template.Type == rule.Type &&
               (template.CategoryId == category || template.Splits.Any(s => s.CategoryId == category));
    }

    private static Guid? OtherSide(BankMovement movement, RecurringTransaction template) =>
        template.AccountId == movement.AccountId ? template.CounterAccountId : template.AccountId;

    private static InboxMatches MatchPerson(BankMovement movement, IReadOnlyList<OpenPerson> people,
        Dictionary<string, CategoryRule> learned)
    {
        var isOwnTransfer = movement.SuggestedType == TransactionType.Transfer &&
                            people.All(p => p.Id != movement.SuggestedCounterAccountId);
        if (isOwnTransfer)
        {
            return InboxMatches.None;
        }

        var incoming = movement.Direction == MovementDirection.In;
        var owing = people
            .Where(p => p.Currency == movement.Currency && (incoming ? p.Balance > 0 : p.Balance < 0))
            .ToList();
        var words = Words(movement.MerchantKey);
        var filedAs = movement.MerchantKey is { } key ? learned.GetValueOrDefault(key)?.CounterAccountId : null;
        var named = owing
            .Select(p => (Person: p, Score: p.Id == filedAs ? FiledBeforeScore : NameScore(p.Name, words)))
            .Where(p => p.Score > 0)
            .ToList();
        if (named.Count > 0)
        {
            var best = named.Max(p => p.Score);
            return Pick(movement, named.Where(p => p.Score == best).Select(p => p.Person));
        }

        var hasReason = movement.SuggestionSource == SuggestionSource.Rule || Refunds.IsSuggested(movement);
        return hasReason
            ? InboxMatches.None
            : Pick(movement, owing.Where(p => Math.Abs(p.Balance) == movement.Amount ||
                                              (incoming && p.OpenShares.Contains(movement.Amount))));
    }

    private static InboxMatches Pick(BankMovement movement, IEnumerable<OpenPerson> people)
    {
        var matches = people.Select(p => Describe(movement, p)).ToList();
        return matches.Count switch
        {
            0 => InboxMatches.None,
            1 => new InboxMatches(matches[0], []),
            _ => new InboxMatches(null, matches),
        };
    }

    /// <summary>How many words the name has when all of them are in <paramref name="words"/>; else zero.</summary>
    private static int NameScore(string name, HashSet<string> words)
    {
        var wanted = Words(MerchantKey.From(name, null));
        return wanted.Count > 0 && wanted.IsSubsetOf(words) ? wanted.Count : 0;
    }

    private static HashSet<string> Words(string? key) =>
        key is null ? [] : key.Split(' ').ToHashSet(StringComparer.Ordinal);

    private static InboxMatch Describe(BankMovement movement, InboxMatchKind kind, Guid id,
        RecurringTransaction template, DateOnly dueOn, decimal amount, string currency, decimal? tolerancePercent) =>
        new(kind, id, template.Name, dueOn,
            template.Frequency is RecurrenceFrequency.Monthly or RecurrenceFrequency.Yearly, amount, currency,
            movement.Currency == currency ? movement.Amount - amount : null, tolerancePercent);
}
