namespace Integrations.Application.Banks;

/// <summary>
/// Chooses the balance to show among those a bank reports: closing booked, then interim booked, then the first one in
/// the account's currency. Expected and available balances are never chosen.
/// </summary>
public static class BankBalancePicker
{
    private static readonly IReadOnlyList<string> BookedTypes = ["CLBD", "ITBD"];

    private static readonly HashSet<string> ExpectedOrAvailableTypes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "XPCD", "CLAV", "ITAV", "OPAV", "FWAV" };

    public static BankBalance? Pick(IReadOnlyList<BankBalance> balances, string currency)
    {
        var usable = balances
            .Where(b => string.Equals(b.Currency, currency, StringComparison.OrdinalIgnoreCase) &&
                        !ExpectedOrAvailableTypes.Contains(b.Type))
            .ToList();
        return BookedTypes
                   .Select(type => usable.Find(b => string.Equals(b.Type, type, StringComparison.OrdinalIgnoreCase)))
                   .FirstOrDefault(b => b is not null)
               ?? usable.FirstOrDefault();
    }
}
