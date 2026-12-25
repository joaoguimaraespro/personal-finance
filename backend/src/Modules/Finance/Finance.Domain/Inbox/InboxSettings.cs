using SharedKernel;

namespace Finance.Domain.Inbox;

/// <summary>The owner's inbox preferences (one row). AI category suggestions stay off until the owner turns them on.</summary>
public sealed class InboxSettings : Entity, IAuditable
{
    private InboxSettings() { }

    public bool AiSuggestionsEnabled { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public static InboxSettings CreateDefault() => new();

    public void SetAiSuggestions(bool enabled) => AiSuggestionsEnabled = enabled;
}
