using Finance.Domain.Inbox;

namespace Finance.Tests.Inbox;

public sealed class InboxSettingsTests
{
    [Fact]
    public void Matching_starts_at_ten_percent_and_five_days()
    {
        var settings = InboxSettings.CreateDefault();

        settings.AmountTolerancePercent.ShouldBe(10m);
        settings.MatchWindowDays.ShouldBe(5);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 7)]
    public void The_limits_are_accepted(int tolerance, int days)
    {
        var settings = InboxSettings.CreateDefault();

        settings.SetMatching(tolerance, days).IsSuccess.ShouldBeTrue();

        settings.AmountTolerancePercent.ShouldBe(tolerance);
        settings.MatchWindowDays.ShouldBe(days);
    }

    [Theory]
    [InlineData(-1, 5)]
    [InlineData(51, 5)]
    [InlineData(10, -1)]
    [InlineData(10, 8)]
    public void Values_outside_the_limits_change_nothing(int tolerance, int days)
    {
        var settings = InboxSettings.CreateDefault();

        settings.SetMatching(tolerance, days).Error.ShouldBe(InboxSettingsErrors.MatchingOutOfRange);

        settings.AmountTolerancePercent.ShouldBe(10m);
        settings.MatchWindowDays.ShouldBe(5);
    }
}
