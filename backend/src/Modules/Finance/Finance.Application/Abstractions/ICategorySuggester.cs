using Finance.Domain.Inbox;

namespace Finance.Application.Abstractions;

/// <summary>One inbox item as the AI sees it: a key for the answer, the bank's description and the sign.</summary>
public sealed record CategorySuggestionItem(string Key, string Description, MovementDirection Direction);

/// <summary>One of the owner's active categories as the AI sees it: its key, name and the sign it applies to.</summary>
public sealed record CategoryChoice(string Key, string Name, MovementDirection Direction);

/// <summary>
/// Picks a category for inbox items no learned rule covers. Implemented by the AI module; it receives only
/// descriptions, signs and category names, and answers item key → category key. Answers may be partial; anything it
/// cannot do (off, not configured, failed) is an empty answer.
/// </summary>
public interface ICategorySuggester
{
    Task<IReadOnlyDictionary<string, string>> SuggestAsync(IReadOnlyList<CategorySuggestionItem> items,
        IReadOnlyList<CategoryChoice> categories, CancellationToken ct);
}
