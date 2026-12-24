using Finance.Domain.Inbox;

namespace Finance.Application.Inbox;

/// <summary>
/// Recognises a movement that reached the account through the other source: the bank link and a statement file give
/// the same payment different identities and wording, but the same day, amount, currency and direction.
/// </summary>
public static class CrossSourceMatcher
{
    /// <summary>
    /// The movements of <paramref name="incoming"/> that <paramref name="stored"/> already holds. Each stored movement
    /// covers one incoming movement, the one of the same merchant first.
    /// </summary>
    public static IReadOnlySet<BankMovement> Covered(IReadOnlyList<BankMovement> incoming,
        IReadOnlyList<BankMovement> stored)
    {
        var free = stored.ToList();
        var covered = new HashSet<BankMovement>();
        Cover((a, b) => IsSameEntry(a, b) && a.MerchantKey == b.MerchantKey);
        Cover(IsSameEntry);
        return covered;

        void Cover(Func<BankMovement, BankMovement, bool> matches)
        {
            foreach (var movement in incoming.Where(m => !covered.Contains(m)))
            {
                var index = free.FindIndex(s => matches(movement, s));
                if (index >= 0)
                {
                    free.RemoveAt(index);
                    covered.Add(movement);
                }
            }
        }
    }

    private static bool IsSameEntry(BankMovement a, BankMovement b) =>
        a.BookedOn == b.BookedOn && a.Amount == b.Amount && a.Direction == b.Direction &&
        string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase);
}
