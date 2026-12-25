using System.Globalization;
using System.Text;

namespace Finance.Domain.Inbox;

/// <summary>
/// The normalised name of who was paid (or who paid), so movements from the same merchant share a category rule:
/// the counterparty when the bank gives one, otherwise the description, upper case, without accents, punctuation,
/// words holding digits (card numbers, dates, references), card masks and the banks' own booking words.
/// </summary>
public static class MerchantKey
{
    private static readonly HashSet<string> BookingWords = new(StringComparer.Ordinal)
    {
        "COMPRA", "COMPRAS", "PAG", "PAGTO", "PAGAMENTO", "POS", "TPA", "CARTAO", "CARD", "REF", "DD", "TRF",
        "TRANSF",
    };

    public static string? From(string? counterparty, string? description)
    {
        var source = string.IsNullOrWhiteSpace(counterparty) ? description : counterparty;
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }

        var words = Words(WithoutAccents(source).ToUpperInvariant())
            .Where(w => !w.Any(char.IsDigit) && !IsCardMask(w) && !BookingWords.Contains(w))
            .ToList();
        return words.Count == 0 ? null : string.Join(' ', words);
    }

    private static IEnumerable<string> Words(string text)
    {
        var word = new StringBuilder();
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
            }
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    private static bool IsCardMask(string word) => word.Length >= 3 && word.All(c => c == 'X');

    private static string WithoutAccents(string text) =>
        new(text.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .ToArray());
}
