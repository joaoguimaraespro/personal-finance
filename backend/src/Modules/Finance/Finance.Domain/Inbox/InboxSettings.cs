using SharedKernel;

namespace Finance.Domain.Inbox;

/// <summary>
/// The owner's inbox preferences (one row). AI category suggestions stay off until the owner turns them on. A movement
/// matches an expected entry when its amount is within <see cref="AmountTolerancePercent"/> of it and its day within
/// <see cref="MatchWindowDays"/> of the expected one.
/// </summary>
public sealed class InboxSettings : Entity, IAuditable
{
    public const decimal DefaultTolerancePercent = 10m;
    public const decimal MaxTolerancePercent = 50m;
    public const int DefaultWindowDays = 5;
    public const int MaxWindowDays = 7;

    private InboxSettings() { }

    public bool AiSuggestionsEnabled { get; private set; }
    public decimal AmountTolerancePercent { get; private set; } = DefaultTolerancePercent;
    public int MatchWindowDays { get; private set; } = DefaultWindowDays;

    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public static InboxSettings CreateDefault() => new();

    public void SetAiSuggestions(bool enabled) => AiSuggestionsEnabled = enabled;

    public Result SetMatching(decimal tolerancePercent, int windowDays)
    {
        if (tolerancePercent is < 0 or > MaxTolerancePercent || windowDays is < 0 or > MaxWindowDays)
        {
            return InboxSettingsErrors.MatchingOutOfRange;
        }

        AmountTolerancePercent = tolerancePercent;
        MatchWindowDays = windowDays;
        return Result.Success();
    }
}

public static class InboxSettingsErrors
{
    public static readonly Error MatchingOutOfRange = Error.Validation("InboxSettings.Matching",
        "The amount tolerance goes from 0 to 50 percent and the window from 0 to 7 days.");
}
