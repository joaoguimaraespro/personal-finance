using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Recurring;

namespace Finance.Application.Recurring;

/// <summary>What a pending recurring entry needs from the owner.</summary>
public enum ExpectedState
{
    /// <summary>No bank brings its movement: the owner confirms it.</summary>
    ToConfirm = 0,

    /// <summary>Its movement will arrive in the inbox, or is already there, and confirms it.</summary>
    WaitingForBank = 1,

    /// <summary>The days in which its movement could arrive are over: the owner records or skips it.</summary>
    NotSeen = 2,
}

/// <summary>What decides whether an entry waits for its bank movement.</summary>
/// <param name="WindowDays">How many days after the due day the movement can still arrive.</param>
/// <param name="InInbox">Entries a movement waiting in the inbox is recognised as, or could be.</param>
public sealed record BankWait(IReadOnlyDictionary<Guid, BankFeed> Feeds, int WindowDays, IReadOnlySet<Guid> InInbox)
{
    public static async Task<BankWait> LoadAsync(IFinanceDb db, IBankFeeds bankFeeds, CancellationToken ct)
    {
        var feeds = await bankFeeds.GetAsync(ct);
        var window = (await InboxEndpoints.SettingsAsync(db, ct)).MatchWindowDays;
        var inInbox = feeds.Count == 0 ? [] : (await InboxMatching.ForWaitingAsync(db, ct)).Values
            .SelectMany(m => m.Match is { } match ? [match] : m.Candidates)
            .Where(m => m.Kind == InboxMatchKind.Recurring)
            .Select(m => m.Id)
            .ToHashSet();
        return new BankWait(feeds, window, inInbox);
    }
}

public static class ExpectedStates
{
    /// <summary>
    /// The state of the pending entry <paramref name="id"/> of <paramref name="template"/> due on
    /// <paramref name="dueOn"/>. Worked out each time, so linking or pausing a bank changes it at once.
    /// </summary>
    /// <param name="paidFrom">The account it is really paid from, when that is not the template's.</param>
    public static ExpectedState Of(Guid id, RecurringTransaction template, DateOnly dueOn, BankWait wait,
        DateOnly today, Guid? paidFrom = null)
    {
        if (Feed(template, wait.Feeds, paidFrom) is null)
        {
            return ExpectedState.ToConfirm;
        }

        return today > dueOn.AddDays(wait.WindowDays) && !wait.InInbox.Contains(id)
            ? ExpectedState.NotSeen
            : ExpectedState.WaitingForBank;
    }

    /// <summary>The bank feed that will bring the entry's movement; null when none does or no money moves.</summary>
    public static BankFeed? Feed(RecurringTransaction template, IReadOnlyDictionary<Guid, BankFeed> feeds,
        Guid? paidFrom = null)
    {
        var account = paidFrom ?? template.AccountId;
        return new[] { account, template.CounterAccountId }
            .OfType<Guid>()
            .Where(id => DuplicateFinder.DirectionOn(id, account, template.CounterAccountId, template.Type,
                isRefund: false, fromOutside: false) is not null)
            .Select(feeds.GetValueOrDefault)
            .FirstOrDefault(f => f is not null);
    }
}
