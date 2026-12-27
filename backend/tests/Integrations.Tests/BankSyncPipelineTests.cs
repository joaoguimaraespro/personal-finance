using System.Text;
using System.Text.Json;
using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Inbox;
using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Contracts;
using Integrations.Infrastructure.Banks.Demo;
using SharedKernel;

namespace Integrations.Tests;

public sealed class BankSyncPipelineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now.UtcDateTime);
    private static readonly Guid CurrentAccount = Guid.Parse("0f3a2c1e-0000-4000-8000-000000000001");
    private static readonly Guid SavingsAccount = Guid.Parse("0f3a2c1e-0000-4000-8000-000000000002");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingInbox : IBankInbox
    {
        private readonly HashSet<(Guid, string)> _known = [];

        public List<InboxBatch> Batches { get; } = [];

        public Task<Result<InboxAddResult>> AddAsync(InboxBatch batch, CancellationToken ct)
        {
            Batches.Add(batch);
            var booked = batch.Movements.Where(m => m.IsBooked).ToList();
            var added = booked.Count(m => _known.Add((batch.AccountId, m.Draft.Identity)));
            return Task.FromResult(Result.Success(new InboxAddResult(added, booked.Count - added,
                batch.Movements.Count - booked.Count, 0)));
        }

        public Task<Result<IReadOnlyList<InboxAdmission>>> PreviewAsync(InboxBatch batch, CancellationToken ct) =>
            throw new NotSupportedException("A sync adds its movements without a preview.");

        public Task MoveAsync(Guid fromAccountId, Guid toAccountId, CancellationToken ct) =>
            throw new NotSupportedException("A sync never moves movements to another account.");

        public Task<Result> RecordBalanceAsync(Guid accountId, BankBalanceDraft balance, CancellationToken ct) =>
            Task.FromResult(Result.Success());
    }

    private sealed class ReversibleProtector : ICredentialProtector
    {
        public string Protect(IReadOnlyDictionary<string, string> credentials) =>
            "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(credentials)));

        public IReadOnlyDictionary<string, string> Unprotect(string protectedCredentials) =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(
                Encoding.UTF8.GetString(Convert.FromBase64String(protectedCredentials["enc:".Length..]))) ?? [];
    }

    private static DemoBankProvider Demo() => new(new FixedClock(Now));

    private static async Task<(BankAccountLink Current, BankAccountLink Savings)> DemoLinksAsync(Guid connectionId)
    {
        var accounts = await Demo().GetAccountsAsync("demo-session", CancellationToken.None);
        var current = BankAccountLink.Create(connectionId, accounts.Single(a => a.Name == "Conta Demo"), Today);
        var savings = BankAccountLink.Create(connectionId, accounts.Single(a => a.Name == "Poupança Demo"), Today);
        return (current, savings);
    }

    private static BankTransaction Unreferenced(DateOnly on, decimal amount, string description) =>
        new(null, on, null, amount, "EUR", IsCredit: false, description, null, null, IsBooked: true);

    [Fact]
    public async Task Two_syncs_over_the_same_demo_data_add_each_movement_once()
    {
        var (current, _) = await DemoLinksAsync(Guid.NewGuid());
        current.MapTo(CurrentAccount, current.SyncFrom);
        var inbox = new RecordingInbox();
        var sync = new BankAccountSync(inbox);
        var own = new Dictionary<string, Guid>();

        var first = await sync.SyncAsync(Demo(), "demo-session", current, own, current.SyncFrom, CancellationToken.None);
        var second = await sync.SyncAsync(Demo(), "demo-session", current, own, current.SyncFrom, CancellationToken.None);

        first.Value.Added.ShouldBeGreaterThan(0);
        second.Value.Added.ShouldBe(0);
        second.Value.Known.ShouldBe(first.Value.Added);
        inbox.Batches[0].Movements.Select(m => m.Draft.Identity)
            .ShouldBe(inbox.Batches[1].Movements.Select(m => m.Draft.Identity));
    }

    [Fact]
    public async Task A_sync_hands_only_booked_movements_of_the_mapped_app_account_to_the_inbox()
    {
        var (current, _) = await DemoLinksAsync(Guid.NewGuid());
        current.MapTo(CurrentAccount, current.SyncFrom);
        var inbox = new RecordingInbox();

        await new BankAccountSync(inbox).SyncAsync(Demo(), "demo-session", current, new Dictionary<string, Guid>(),
            current.SyncFrom, CancellationToken.None);

        var batch = inbox.Batches.ShouldHaveSingleItem();
        batch.AccountId.ShouldBe(CurrentAccount);
        batch.Source.ShouldBe(DataSource.Bank);
        batch.Movements.ShouldNotBeEmpty();
        batch.Movements.ShouldAllBe(m => m.IsBooked);
        batch.Movements.ShouldAllBe(m => m.Draft.BookedOn >= current.SyncFrom);
        batch.Movements.ShouldContain(m => m.Draft.Direction == MovementDirection.In && m.Draft.Amount == 1850m);
    }

    [Fact]
    public async Task A_sync_remembers_the_last_booked_day()
    {
        var (current, _) = await DemoLinksAsync(Guid.NewGuid());
        current.MapTo(CurrentAccount, current.SyncFrom);
        var inbox = new RecordingInbox();

        await new BankAccountSync(inbox).SyncAsync(Demo(), "demo-session", current, new Dictionary<string, Guid>(),
            current.SyncFrom, CancellationToken.None);

        current.LastBookedOn.ShouldBe(inbox.Batches[0].Movements.Max(m => m.Draft.BookedOn));
    }

    [Fact]
    public async Task Unmapped_accounts_are_skipped()
    {
        var (current, savings) = await DemoLinksAsync(Guid.NewGuid());
        current.MapTo(CurrentAccount, current.SyncFrom);

        BankSyncPipeline.ToSync([current, savings]).ShouldBe([current]);
    }

    [Fact]
    public async Task Linked_accounts_are_known_by_their_iban_suffix()
    {
        var (current, savings) = await DemoLinksAsync(Guid.NewGuid());
        current.MapTo(CurrentAccount, current.SyncFrom);
        savings.MapTo(SavingsAccount, savings.SyncFrom);

        var own = BankSyncPipeline.OwnAccounts([current, savings]);

        own.ShouldBe(new Dictionary<string, Guid> { ["0101"] = CurrentAccount, ["0202"] = SavingsAccount },
            ignoreOrder: true);
    }

    [Fact]
    public void A_new_link_starts_ninety_days_back_and_keeps_only_the_iban_suffix()
    {
        var info = new BankAccountInfo("acc-uid-1", "Conta Exemplo", "EUR", "PT50000000000000000001234");

        var link = BankAccountLink.Create(Guid.NewGuid(), info, Today);

        link.SyncFrom.ShouldBe(Today.AddDays(-90));
        link.MaskedIban.ShouldBe("1234");
        link.AppAccountId.ShouldBeNull();
        link.LastBookedOn.ShouldBeNull();
    }

    [Fact]
    public async Task Accounts_linked_at_another_bank_are_own_accounts_too()
    {
        var (current, _) = await DemoLinksAsync(Guid.NewGuid());
        var (sameSuffix, savings) = await DemoLinksAsync(Guid.NewGuid());
        current.MapTo(CurrentAccount, current.SyncFrom);
        sameSuffix.MapTo(Guid.NewGuid(), sameSuffix.SyncFrom);
        savings.MapTo(SavingsAccount, savings.SyncFrom);

        var own = BankSyncPipeline.OwnAccounts([current], [sameSuffix, savings]);

        own.ShouldBe(new Dictionary<string, Guid> { ["0101"] = CurrentAccount, ["0202"] = SavingsAccount },
            ignoreOrder: true);
    }

    [Fact]
    public void A_never_read_account_is_read_from_its_sync_from_day()
    {
        var syncFrom = new DateOnly(2026, 9, 18);

        BankSyncPipeline.ReadFrom(syncFrom, lastBookedOn: null, lastSuccessUtc: Now.AddDays(-1)).ShouldBe(syncFrom);
    }

    [Fact]
    public void A_read_account_is_read_again_from_five_days_before_the_last_success()
    {
        var syncFrom = new DateOnly(2026, 9, 18);

        BankSyncPipeline.ReadFrom(syncFrom, new DateOnly(2026, 12, 14), Now.AddDays(-1))
            .ShouldBe(new DateOnly(2026, 12, 11));
        BankSyncPipeline.ReadFrom(syncFrom, new DateOnly(2026, 9, 19), new DateTimeOffset(2026, 9, 20, 0, 0, 0,
            TimeSpan.Zero)).ShouldBe(syncFrom);
    }

    [Fact]
    public void Movements_without_an_entry_reference_get_a_stable_identity()
    {
        var on = new DateOnly(2026, 12, 10);
        BankTransaction[] twins = [Unreferenced(on, 2.40m, "CAFE EXEMPLO"), Unreferenced(on, 2.40m, "cafe  exemplo")];

        var first = BankAccountSync.ToMovements(twins).Select(m => m.Draft.Identity).ToList();
        var again = BankAccountSync.ToMovements(twins).Select(m => m.Draft.Identity).ToList();

        first.ShouldBe(again);
        first.Distinct().Count().ShouldBe(2);
        first.ShouldAllBe(i => i.Length <= BankMovement.MaxIdentityLength);
    }

    [Fact]
    public void The_fallback_identity_ignores_case_and_spacing_but_not_amount_or_day()
    {
        var on = new DateOnly(2026, 12, 10);
        var a = MovementIdentity.Fallback(on, -2.40m, "EUR", "CAFE EXEMPLO", 0);

        MovementIdentity.Fallback(on, -2.4m, "eur", " cafe   exemplo ", 0).ShouldBe(a);
        MovementIdentity.Fallback(on, -2.41m, "EUR", "CAFE EXEMPLO", 0).ShouldNotBe(a);
        MovementIdentity.Fallback(on, 2.40m, "EUR", "CAFE EXEMPLO", 0).ShouldNotBe(a);
        MovementIdentity.Fallback(on.AddDays(1), -2.40m, "EUR", "CAFE EXEMPLO", 0).ShouldNotBe(a);
        MovementIdentity.Fallback(on, -2.40m, "EUR", "CAFE EXEMPLO", 1).ShouldNotBe(a);
    }

    [Fact]
    public void An_entry_reference_is_the_identity_whatever_the_description()
    {
        var on = new DateOnly(2026, 12, 10);
        BankTransaction Referenced(string description) =>
            new("ref-0042", on, null, 5m, "EUR", false, description, null, null, true);

        var first = BankAccountSync.ToMovements([Referenced("CAFE EXEMPLO")]).Single().Draft.Identity;
        var renamed = BankAccountSync.ToMovements([Referenced("CAFE EXEMPLO LDA")]).Single().Draft.Identity;

        renamed.ShouldBe(first);
    }

    [Fact]
    public void Transport_errors_are_stored_without_payloads()
    {
        var failure = BankSyncPipeline.Describe(
            new HttpRequestException("400 {\"iban\":\"PT50000000000000000001234\",\"name\":\"Exemplo\"}"));

        failure.Message.ShouldNotContain("PT50");
        failure.Message.ShouldNotContain("Exemplo");
        failure.NeedsAttention.ShouldBeFalse();
    }

    [Fact]
    public void Unexpected_errors_are_stored_without_their_message()
    {
        var failure = BankSyncPipeline.Describe(new InvalidOperationException("session sess-secret-1 rejected"));

        failure.Message.ShouldNotContain("sess-secret-1");
        failure.IsUnexpected.ShouldBeTrue();
    }

    [Fact]
    public void A_rejected_consent_needs_the_owners_attention()
    {
        var failure = BankSyncPipeline.Describe(new ProviderConfigurationException("The bank consent has expired."));

        failure.NeedsAttention.ShouldBeTrue();
        failure.Message.ShouldBe("The bank consent has expired.");
    }

    [Fact]
    public void The_session_is_stored_encrypted()
    {
        var protector = new ReversibleProtector();
        var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Banco Demo");

        connection.Activate(protector, "sess-plain-0001", Today.AddDays(180));

        connection.Status.ShouldBe(BankConnectionStatus.Active);
        connection.ProtectedSession.ShouldNotBeNull();
        connection.ProtectedSession.ShouldNotContain("sess-plain-0001");
        connection.SessionId(protector).ShouldBe("sess-plain-0001");
        connection.ConsentExpiresOn.ShouldBe(Today.AddDays(180));
    }

    [Fact]
    public void A_connection_waits_for_consent_until_activated()
    {
        var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Banco Demo");

        connection.Status.ShouldBe(BankConnectionStatus.Pending);
        connection.ProtectedSession.ShouldBeNull();
        Should.Throw<ProviderConfigurationException>(() => connection.SessionId(new ReversibleProtector()));
    }

    [Fact]
    public void Failures_keep_at_most_five_hundred_characters()
    {
        var connection = BankConnection.Create(BankProviderKind.Demo, DemoBankProvider.BankName, "PT", "Banco Demo");
        connection.Activate(new ReversibleProtector(), "sess-plain-0002", Today.AddDays(90));

        connection.NeedsAttention(new string('x', 800));

        connection.Status.ShouldBe(BankConnectionStatus.NeedsAttention);
        connection.LastError.ShouldNotBeNull().Length.ShouldBe(500);
        connection.Succeeded(Now);
        connection.Status.ShouldBe(BankConnectionStatus.Active);
        connection.LastError.ShouldBeNull();
        connection.LastSuccessfulSyncUtc.ShouldBe(Now);
    }
}
