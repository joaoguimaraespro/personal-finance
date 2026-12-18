using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Finance.Domain.Inbox;

namespace Integrations.Application.Banks;

/// <summary>
/// The identity a bank movement keeps across syncs and statement files: the bank's entry reference when it gives one,
/// otherwise a hash of the booking day, signed amount, currency, normalised description and the position among
/// identical movements that day.
/// </summary>
public static class MovementIdentity
{
    private const string ReferencePrefix = "ref:";
    private const string HashedReferencePrefix = "refh:";
    private const string FallbackPrefix = "h:";

    public static string FromReference(string entryReference)
    {
        var reference = entryReference.Trim();
        return ReferencePrefix.Length + reference.Length <= BankMovement.MaxIdentityLength
            ? ReferencePrefix + reference
            : HashedReferencePrefix + Hash(reference);
    }

    public static string Fallback(DateOnly bookedOn, decimal signedAmount, string currency, string? description,
        int index) =>
        FallbackPrefix + Hash(string.Join('|',
            bookedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            signedAmount.ToString("0.############################", CultureInfo.InvariantCulture),
            currency.Trim().ToUpperInvariant(),
            Normalise(description),
            index.ToString(CultureInfo.InvariantCulture)));

    public static string Normalise(string? description) =>
        string.Join(' ', (description ?? string.Empty).ToUpperInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Hash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
