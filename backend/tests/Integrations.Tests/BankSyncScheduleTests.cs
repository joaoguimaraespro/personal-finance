using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;
using SharedKernel.Notifications;

namespace Integrations.Tests;

public sealed class BankSyncScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now.UtcDateTime);

    private sealed class PlainProtector : ICredentialProtector
    {
        public string Protect(IReadOnlyDictionary<string, string> credentials) => "protected";

        public IReadOnlyDictionary<string, string> Unprotect(string protectedCredentials) =>
            new Dictionary<string, string> { ["session"] = "demo-session" };
    }

    private static BankConnection Active(DateOnly consentExpiresOn)
    {
        var connection = BankConnection.Create(BankProviderKind.Demo, "Banco Demo", "PT", "Demo current");
        connection.Activate(new PlainProtector(), "demo-session", consentExpiresOn);
        return connection;
    }

    private static BankAttempt Scheduled(DateTimeOffset at, bool failed = false) =>
        new(at, SyncTrigger.Scheduled, failed);

    [Fact]
    public void A_connection_never_synced_is_due()
    {
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), [], Now).ShouldBeTrue();
    }

    [Fact]
    public void A_connection_is_due_again_only_six_hours_after_its_last_attempt()
    {
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), [Scheduled(Now.AddHours(-5))], Now)
            .ShouldBeFalse();
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), [Scheduled(Now.AddHours(-6))], Now)
            .ShouldBeTrue();
    }

    [Fact]
    public void A_manual_sync_also_resets_the_six_hours()
    {
        var manual = new BankAttempt(Now.AddHours(-1), SyncTrigger.Manual, Failed: false);

        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), [manual], Now).ShouldBeFalse();
    }

    [Theory]
    [InlineData(BankConnectionStatus.Pending)]
    [InlineData(BankConnectionStatus.Paused)]
    [InlineData(BankConnectionStatus.NeedsAttention)]
    public void Connections_that_are_not_active_are_skipped(BankConnectionStatus status)
    {
        BankSyncSchedule.IsDue(status, Today.AddDays(90), [], Now).ShouldBeFalse();
    }

    [Fact]
    public void Failures_back_off_longer_each_time()
    {
        var oneFailure = new[] { Scheduled(Now.AddHours(-7), failed: true) };
        var twoFailures = new[] { Scheduled(Now.AddHours(-13), failed: true), Scheduled(Now.AddHours(-30), failed: true) };

        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), oneFailure, Now).ShouldBeFalse();
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), oneFailure, Now.AddHours(5))
            .ShouldBeTrue();
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), twoFailures, Now).ShouldBeFalse();
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), twoFailures, Now.AddHours(11))
            .ShouldBeTrue();
    }

    [Fact]
    public void A_success_after_failures_restores_the_normal_cadence()
    {
        var recovered = new[]
        {
            Scheduled(Now.AddHours(-6)), Scheduled(Now.AddHours(-18), failed: true),
            Scheduled(Now.AddHours(-30), failed: true),
        };

        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), recovered, Now).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Never_more_than_four_scheduled_reads_per_account_per_day(bool everyReadFails)
    {
        var attempts = new List<BankAttempt>();
        var dayStart = new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
        for (var tick = dayStart; tick < dayStart.AddDays(3); tick = tick.AddMinutes(5))
        {
            if (BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), attempts, tick))
            {
                attempts.Add(Scheduled(tick, everyReadFails));
            }
        }

        var perDay = attempts.GroupBy(a => a.StartedAtUtc.UtcDateTime.Date).Select(g => g.Count()).ToList();
        perDay.ShouldAllBe(count => count <= BankSyncSchedule.MaxScheduledReadsPerDay);
        if (!everyReadFails)
        {
            perDay.ShouldAllBe(count => count == BankSyncSchedule.MaxScheduledReadsPerDay);
        }
    }

    [Fact]
    public void Four_scheduled_reads_in_the_last_day_stop_a_fifth()
    {
        var four = Enumerable.Range(0, 4).Select(i => Scheduled(Now.AddHours(-23).AddMinutes(i))).ToList();

        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(90), four, Now).ShouldBeFalse();
    }

    [Fact]
    public void An_expired_consent_is_not_synced()
    {
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today.AddDays(-1), [], Now).ShouldBeFalse();
        BankSyncSchedule.IsDue(BankConnectionStatus.Active, Today, [], Now).ShouldBeTrue();
    }

    [Fact]
    public void Expiry_flips_the_connection_to_needs_attention()
    {
        var connection = Active(Today.AddDays(-1));

        connection.ExpireIfLapsed(Today).ShouldBeTrue();

        connection.Status.ShouldBe(BankConnectionStatus.NeedsAttention);
        connection.LastError.ShouldNotBeNullOrEmpty();
        BankSyncSchedule.IsDue(connection.Status, connection.ConsentExpiresOn, [], Now).ShouldBeFalse();
    }

    [Fact]
    public void A_valid_or_paused_consent_is_left_alone()
    {
        var valid = Active(Today);
        var paused = Active(Today.AddDays(-3));
        paused.Pause();

        valid.ExpireIfLapsed(Today).ShouldBeFalse();
        paused.ExpireIfLapsed(Today).ShouldBeFalse();

        valid.Status.ShouldBe(BankConnectionStatus.Active);
        paused.Status.ShouldBe(BankConnectionStatus.Paused);
    }

    [Fact]
    public void A_consent_expiring_within_fourteen_days_raises_a_reminder()
    {
        var items = BankConnectionNotificationSource.Describe(Active(Today.AddDays(14)), null, Today);

        var item = items.ShouldHaveSingleItem();
        item.Kind.ShouldBe(NotificationKind.BankAttention);
        item.Severity.ShouldBe(NotificationSeverity.Warning);
        item.Args["reason"].ShouldBe("expiring");
        item.Date.ShouldBe(Today.AddDays(14));
        item.Link.ShouldBe("/connections");
    }

    [Fact]
    public void A_consent_with_more_than_fourteen_days_left_is_quiet()
    {
        BankConnectionNotificationSource.Describe(Active(Today.AddDays(15)), null, Today).ShouldBeEmpty();
    }

    [Fact]
    public void An_expired_consent_is_an_error()
    {
        var connection = Active(Today.AddDays(-1));
        connection.ExpireIfLapsed(Today);

        var item = BankConnectionNotificationSource.Describe(connection, null, Today).ShouldHaveSingleItem();

        item.Severity.ShouldBe(NotificationSeverity.Error);
        item.Args["reason"].ShouldBe("expired");
    }

    [Fact]
    public void A_revoked_consent_is_an_error_with_the_stored_message_only()
    {
        var connection = Active(Today.AddDays(60));
        connection.NeedsAttention("The bank no longer grants access. Link the bank again.");

        var item = BankConnectionNotificationSource.Describe(connection, null, Today).ShouldHaveSingleItem();

        item.Severity.ShouldBe(NotificationSeverity.Error);
        item.Args["reason"].ShouldBe("revoked");
        item.Args["error"].ShouldBe("The bank no longer grants access. Link the bank again.");
        item.Args.Keys.ShouldNotContain("session");
    }

    [Fact]
    public void A_failed_sync_warns_and_keeps_the_expiry_reminder()
    {
        var connection = Active(Today.AddDays(10));
        connection.TemporaryFailure("The bank could not be reached; the next sync tries again.");

        var items = BankConnectionNotificationSource.Describe(connection, null, Today);

        items.Select(i => i.Args["reason"]).ShouldBe(["syncFailed", "expiring"], ignoreOrder: true);
        items.ShouldAllBe(i => i.Severity == NotificationSeverity.Warning);
        items.Select(i => i.Id).Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public void A_failed_last_job_warns_even_without_a_stored_error()
    {
        var connection = Active(Today.AddDays(60));
        var job = BankSyncJob.Start(connection.Id, SyncTrigger.Scheduled, Now.AddHours(-1));
        job.Finish(SyncOutcome.Failed, 0, 0, 0, "[]", Now.AddHours(-1));

        var item = BankConnectionNotificationSource.Describe(connection, job, Today).ShouldHaveSingleItem();

        item.Args["reason"].ShouldBe("syncFailed");
    }

    [Fact]
    public void Pending_connections_stay_quiet()
    {
        var pending = BankConnection.Create(BankProviderKind.Demo, "Banco Demo", "PT", "Demo pending");

        BankConnectionNotificationSource.Describe(pending, null, Today).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(14)]
    public void A_paused_connection_whose_consent_is_expiring_gives_only_the_reminder(int daysLeft)
    {
        var paused = Active(Today.AddDays(daysLeft));
        paused.TemporaryFailure("The bank could not be reached; the next sync tries again.");
        paused.Pause();

        var item = BankConnectionNotificationSource.Describe(paused, null, Today).ShouldHaveSingleItem();

        item.Args["reason"].ShouldBe("expiring");
        item.Severity.ShouldBe(NotificationSeverity.Warning);
        item.Date.ShouldBe(Today.AddDays(daysLeft));
    }

    [Theory]
    [InlineData(15)]
    [InlineData(-1)]
    public void A_paused_connection_with_a_distant_or_expired_consent_stays_quiet(int daysLeft)
    {
        var paused = Active(Today.AddDays(daysLeft));
        paused.Pause();

        BankConnectionNotificationSource.Describe(paused, null, Today).ShouldBeEmpty();
    }

    [Fact]
    public void A_revoked_consent_close_to_its_end_gives_no_expiring_reminder()
    {
        var revoked = Active(Today.AddDays(10));
        revoked.NeedsAttention("The bank no longer grants access. Link the bank again.");

        BankConnectionNotificationSource.Describe(revoked, null, Today)
            .ShouldNotContain(i => Equals(i.Args["reason"], "expiring"));
    }

    [Fact]
    public void Renewing_the_consent_makes_the_reminder_new_again()
    {
        var connection = Active(Today.AddDays(5));
        var first = BankConnectionNotificationSource.Describe(connection, null, Today).Single();

        connection.Activate(new PlainProtector(), "demo-session", Today.AddDays(95));
        BankConnectionNotificationSource.Describe(connection, null, Today).ShouldBeEmpty();

        var next = BankConnectionNotificationSource.Describe(connection, null, Today.AddDays(85)).Single();
        next.Id.ShouldNotBe(first.Id);
    }
}
