using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Recurring;

namespace Finance.Application.Recurring;

/// <summary>What a pending recurring entry needs from the owner.</summary>
public enum ExpectedState
{
    /// <summary>No bank brings its movement: the owner confirms it.</summary>
    ToConfirm = 0,

    /// <summary>Its movement will arrive in the inbox and confirm it.</summary>
    WaitingForBank = 1,

    /// <summary>The days in which its movement could arrive are over: the owner records or skips it.</summary>
    NotSeen = 2,
}

public static class ExpectedStates
{
    /// <summary>
    /// The state of a pending entry of <paramref name="template"/> due on <paramref name="dueOn"/>. Worked out each time,
    /// so linking or pausing a bank changes it at once.
    /// </summary>
    /// <param name="paidFrom">The account it is really paid from, when that is not the template's.</param>
    public static ExpectedState Of(RecurringTransaction template, DateOnly dueOn,
        IReadOnlyDictionary<Guid, BankFeed> feeds, int windowDays, DateOnly today, Guid? paidFrom = null)
    {
        if (Feed(template, feeds, paidFrom) is null)
        {
            return ExpectedState.ToConfirm;
        }

        return today > dueOn.AddDays(windowDays) ? ExpectedState.NotSeen : ExpectedState.WaitingForBank;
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
