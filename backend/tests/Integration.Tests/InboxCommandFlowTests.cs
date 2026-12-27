using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Application.Interest;
using Finance.Application.Transactions;
using Finance.Domain.Accounts;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace Integration.Tests;

/// <summary>Inbox decisions against the real ledger: confirm, confirm all, link, ignore, restore and unlink.</summary>
[Collection(ApiCollection.Name)]
public sealed class InboxCommandFlowTests(ApiFactory factory)
{
    private sealed record Scope(IServiceScope Inner, IFinanceDb Db, IBankInbox Inbox, InterestAccrualService Interest,
        TimeProvider Clock) : IDisposable
    {
        public void Dispose() => Inner.Dispose();
    }

    private async Task<Scope> ScopeAsync()
    {
        await factory.OwnerAsync();
        var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        return new Scope(scope, sp.GetRequiredService<IFinanceDb>(), sp.GetRequiredService<IBankInbox>(),
            sp.GetRequiredService<InterestAccrualService>(), sp.GetRequiredService<TimeProvider>());
    }

    private static async Task<Guid> AccountAsync(IFinanceDb db, string name)
    {
        var account = Account.Create(name, AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));
        db.Accounts.Add(account);
        await db.SaveChangesAsync(CancellationToken.None);
        return account.Id;
    }

    private static Task<Category> ExpenseCategoryAsync(IFinanceDb db, int skip = 0) =>
        db.Categories.Where(c => c.Type == CategoryType.Expense && c.ArchivedAtUtc == null)
            .OrderBy(c => c.Key).Skip(skip).FirstAsync();

    private static async Task<BankMovement> AddAsync(Scope s, Guid account, string identity, decimal amount,
        string description, DateOnly? booked = null)
    {
        await s.Inbox.AddAsync(new InboxBatch(account, DataSource.Bank,
        [
            new IncomingMovement(new BankMovementDraft(identity, booked ?? new DateOnly(2026, 12, 15), null, amount,
                "EUR", MovementDirection.Out, description, null), IsBooked: true),
        ], new Dictionary<string, Guid>()), CancellationToken.None);
        return await s.Db.BankMovements.SingleAsync(m => m.AccountId == account && m.Identity == identity);
    }

    [Fact]
    public async Task Confirm_writes_one_audited_bank_transaction_and_teaches_the_rule()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox confirm bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var movement = await AddAsync(s, account, "confirm-1", 23.40m, "COMPRA 1234 PADARIA CONFIRMA");
        var before = await s.Db.Transactions.CountAsync(t => t.AccountId == account);

        var confirmed = await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, movement.Id,
            new ConfirmRequest(CategoryId: category.Id, Description: "Bread"), CancellationToken.None);

        var transaction = confirmed.Value;
        (await s.Db.Transactions.CountAsync(t => t.AccountId == account)).ShouldBe(before + 1);
        transaction.Source.ShouldBe(DataSource.Bank);
        transaction.ExternalId.ShouldBe($"bank:{movement.Id}");
        transaction.CategoryId.ShouldBe(category.Id);
        transaction.BaseAmount.ShouldBe(23.40m);
        transaction.OccurredOn.ShouldBe(new DateOnly(2026, 12, 15));
        transaction.Description.ShouldBe("Bread");
        (await s.Db.TransactionAudits.CountAsync(a =>
            a.TransactionId == transaction.Id && a.Action == AuditAction.Created)).ShouldBe(1);
        var stored = await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == movement.Id);
        stored.State.ShouldBe(BankMovementState.Confirmed);
        stored.TransactionId.ShouldBe(transaction.Id);
        var rule = await s.Db.CategoryRules.AsNoTracking().SingleAsync(r => r.MerchantKey == "PADARIA CONFIRMA");
        rule.CategoryId.ShouldBe(category.Id);

        var again = await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, movement.Id, new ConfirmRequest(),
            CancellationToken.None);
        again.Error.ShouldBe(BankMovementErrors.NotNew);
    }

    [Fact]
    public async Task A_later_confirmation_with_another_category_moves_the_rule()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox relearn bank");
        var first = await ExpenseCategoryAsync(s.Db);
        var second = await ExpenseCategoryAsync(s.Db, skip: 1);
        var one = await AddAsync(s, account, "relearn-1", 5m, "TALHO RELEARN");
        await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, one.Id, new ConfirmRequest(CategoryId: first.Id),
            CancellationToken.None);

        var two = await AddAsync(s, account, "relearn-2", 6m, "TALHO RELEARN", new DateOnly(2026, 12, 1));
        two.SuggestedCategoryId.ShouldBe(first.Id);
        two.SuggestionSource.ShouldBe(SuggestionSource.Rule);
        await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, two.Id, new ConfirmRequest(CategoryId: second.Id),
            CancellationToken.None);

        var rule = await s.Db.CategoryRules.AsNoTracking().SingleAsync(r => r.MerchantKey == "TALHO RELEARN");
        rule.CategoryId.ShouldBe(second.Id);
        rule.Hits.ShouldBe(2);
    }

    [Fact]
    public async Task Confirming_an_item_suggests_its_category_on_the_merchants_other_waiting_items()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox waiting bank");
        var elsewhere = await AccountAsync(s.Db, "Inbox waiting other bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var confirmed = await AddAsync(s, account, "waiting-1", 5m, "TALHO ESPERA");
        var waiting = await AddAsync(s, elsewhere, "waiting-2", 6m, "TALHO ESPERA");
        var ignored = await AddAsync(s, account, "waiting-3", 7m, "TALHO ESPERA");
        var otherMerchant = await AddAsync(s, account, "waiting-4", 8m, "PEIXARIA ESPERA");
        await InboxCommands.IgnoreAsync(s.Db, s.Clock, ignored.Id, CancellationToken.None);

        await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, confirmed.Id,
            new ConfirmRequest(CategoryId: category.Id), CancellationToken.None);

        var stored = await StoredAsync(s.Db, waiting.Id);
        stored.State.ShouldBe(BankMovementState.New);
        stored.SuggestedCategoryId.ShouldBe(category.Id);
        stored.SuggestionSource.ShouldBe(SuggestionSource.Rule);
        (await StoredAsync(s.Db, ignored.Id)).SuggestedCategoryId.ShouldBeNull();
        (await StoredAsync(s.Db, otherMerchant.Id)).SuggestedCategoryId.ShouldBeNull();
    }

    [Fact]
    public async Task Confirm_all_books_what_was_suggested_when_it_started()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox all snapshot bank");
        var first = await ExpenseCategoryAsync(s.Db);
        var second = await ExpenseCategoryAsync(s.Db, skip: 1);
        var one = await AddAsync(s, account, "snapshot-1", 5m, "MERCEARIA TODOS", new DateOnly(2026, 9, 1));
        var two = await AddAsync(s, account, "snapshot-2", 6m, "MERCEARIA TODOS", new DateOnly(2026, 9, 2));
        var unseen = await AddAsync(s, account, "snapshot-3", 7m, "MERCEARIA TODOS", new DateOnly(2026, 9, 3));
        one.Suggest(new InboxSuggestion(TransactionType.Expense, first.Id, null, SuggestionSource.Ai));
        two.Suggest(new InboxSuggestion(TransactionType.Expense, second.Id, null, SuggestionSource.Ai));
        await s.Db.SaveChangesAsync(CancellationToken.None);

        var result = await InboxCommands.ConfirmAllAsync(s.Db, s.Interest, s.Clock, CancellationToken.None,
            [one.Id, two.Id, unseen.Id]);

        result.ShouldBe(new ConfirmAllResult(2, 1));
        var booked = await s.Db.Transactions.AsNoTracking().Where(t => t.AccountId == account)
            .ToDictionaryAsync(t => t.OriginalAmount, t => t.CategoryId);
        booked.ShouldBe(new Dictionary<decimal, Guid?> { [5m] = first.Id, [6m] = second.Id }, ignoreOrder: true);
        var left = await StoredAsync(s.Db, unseen.Id);
        left.State.ShouldBe(BankMovementState.New);
        left.SuggestedCategoryId.ShouldBe(second.Id);
    }

    private static Task<BankMovement> StoredAsync(IFinanceDb db, Guid id) =>
        db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == id);

    [Fact]
    public async Task Confirm_all_skips_flagged_and_unsuggested_items()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox all bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var date = new DateOnly(2026, 11, 20);
        foreach (var _ in Enumerable.Range(0, 2))
        {
            await TransactionCommands.CreateAsync(s.Db, s.Interest, new TransactionDraft(TransactionType.Expense, date,
                7.77m, "EUR", account, category.Id), DataSource.Manual, CancellationToken.None);
        }

        var seed = await AddAsync(s, account, "all-seed", 3m, "QUIOSQUE TODOS", new DateOnly(2026, 10, 1));
        await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, seed.Id,
            new ConfirmRequest(CategoryId: category.Id), CancellationToken.None);
        var suggested = await AddAsync(s, account, "all-suggested", 4m, "QUIOSQUE TODOS", new DateOnly(2026, 10, 2));
        var unsuggested = await AddAsync(s, account, "all-none", 5m, "LOJA SEM REGRA TODOS", new DateOnly(2026, 10, 3));
        var flagged = await AddAsync(s, account, "all-flagged", 7.77m, "QUIOSQUE TODOS", date);
        flagged.IsFlagged.ShouldBeTrue();

        await InboxCommands.ConfirmAllAsync(s.Db, s.Interest, s.Clock, CancellationToken.None);

        var states = await s.Db.BankMovements.AsNoTracking().Where(m => m.AccountId == account)
            .ToDictionaryAsync(m => m.Identity, m => m.State);
        states["all-suggested"].ShouldBe(BankMovementState.Confirmed);
        states["all-none"].ShouldBe(BankMovementState.New);
        states["all-flagged"].ShouldBe(BankMovementState.New);
        unsuggested.HasSuggestion.ShouldBeFalse();
        suggested.HasSuggestion.ShouldBeTrue();
    }

    [Fact]
    public async Task Link_creates_nothing_and_a_linked_transaction_cannot_be_linked_again()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox link bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var date = new DateOnly(2026, 11, 10);
        var typed = new List<Guid>();
        foreach (var _ in Enumerable.Range(0, 2))
        {
            typed.Add((await TransactionCommands.CreateAsync(s.Db, s.Interest, new TransactionDraft(
                TransactionType.Expense, date, 9m, "EUR", account, category.Id), DataSource.Manual,
                CancellationToken.None)).Value.Id);
        }

        var flagged = await AddAsync(s, account, "link-1", 9m, "LOJA LIGAR", date);
        var other = await AddAsync(s, account, "link-2", 9m, "LOJA LIGAR", date.AddDays(1));
        var before = await s.Db.Transactions.CountAsync(t => t.AccountId == account);

        (await InboxCommands.LinkAsync(s.Db, s.Clock, flagged.Id, typed[0], CancellationToken.None)).IsSuccess
            .ShouldBeTrue();

        (await s.Db.Transactions.CountAsync(t => t.AccountId == account)).ShouldBe(before);
        var stored = await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == flagged.Id);
        stored.State.ShouldBe(BankMovementState.Linked);
        stored.LinkedAutomatically.ShouldBeFalse();
        (await InboxCommands.LinkAsync(s.Db, s.Clock, other.Id, typed[0], CancellationToken.None)).Error
            .ShouldBe(InboxErrors.TransactionAlreadyLinked);
    }

    [Fact]
    public async Task Deleting_a_confirmed_transaction_does_not_reopen_the_item()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox delete bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var movement = await AddAsync(s, account, "delete-1", 11m, "FARMACIA APAGAR");
        var transaction = (await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, movement.Id,
            new ConfirmRequest(CategoryId: category.Id), CancellationToken.None)).Value;

        await TransactionCommands.DeleteAsync(s.Db, s.Interest, transaction.Id, s.Clock.GetUtcNow(),
            CancellationToken.None);
        var readded = await s.Inbox.AddAsync(new InboxBatch(account, DataSource.Bank,
        [
            new IncomingMovement(new BankMovementDraft("delete-1", new DateOnly(2026, 12, 15), null, 11m, "EUR",
                MovementDirection.Out, "FARMACIA APAGAR", null), IsBooked: true),
        ], new Dictionary<string, Guid>()), CancellationToken.None);

        readded.Value.Known.ShouldBe(1);
        (await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == movement.Id)).State
            .ShouldBe(BankMovementState.Confirmed);
    }

    [Fact]
    public async Task Unlink_sends_an_automatic_link_back_to_the_inbox()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox unlink bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var typed = (await TransactionCommands.CreateAsync(s.Db, s.Interest, new TransactionDraft(
            TransactionType.Expense, new DateOnly(2026, 12, 14), 12.50m, "EUR", account, category.Id),
            DataSource.Manual, CancellationToken.None)).Value;
        var movement = await AddAsync(s, account, "unlink-1", 12.50m, "CAFE DESLIGAR");
        movement.TransactionId.ShouldBe(typed.Id);

        (await InboxCommands.UnlinkAsync(s.Db, movement.Id, CancellationToken.None)).IsSuccess.ShouldBeTrue();

        var stored = await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == movement.Id);
        stored.State.ShouldBe(BankMovementState.New);
        stored.TransactionId.ShouldBeNull();
        (await s.Db.Transactions.AnyAsync(t => t.Id == typed.Id)).ShouldBeTrue();
    }

    [Fact]
    public async Task Ignore_then_restore_brings_the_item_back()
    {
        using var s = await ScopeAsync();
        var account = await AccountAsync(s.Db, "Inbox ignore bank");
        var movement = await AddAsync(s, account, "ignore-1", 2m, "PORTAGEM IGNORAR");

        (await InboxCommands.IgnoreAsync(s.Db, s.Clock, movement.Id, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == movement.Id)).State
            .ShouldBe(BankMovementState.Ignored);

        (await InboxCommands.RestoreAsync(s.Db, movement.Id, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        (await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Id == movement.Id)).State
            .ShouldBe(BankMovementState.New);
    }

    private static async Task AddLegAsync(Scope s, Guid account, string identity, MovementDirection direction,
        DateOnly booked, Guid? other)
    {
        const string suffix = "7001";
        var own = other is { } id ? new Dictionary<string, Guid> { [suffix] = id } : new Dictionary<string, Guid>();
        (await s.Inbox.AddAsync(new InboxBatch(account, DataSource.Bank,
        [
            new IncomingMovement(new BankMovementDraft(identity, booked, null, 200m, "EUR", direction,
                $"TRF PERNAS {identity}", null), IsBooked: true, suffix),
        ], own), CancellationToken.None)).IsSuccess.ShouldBeTrue();
    }

    private static Task<List<BankMovement>> LegsAsync(Scope s, Guid current, Guid savings) =>
        s.Db.BankMovements.AsNoTracking().Where(m => m.AccountId == current || m.AccountId == savings).ToListAsync();

    [Fact]
    public async Task Confirm_all_books_a_transfer_between_own_accounts_once()
    {
        using var s = await ScopeAsync();
        var current = await AccountAsync(s.Db, "Legs all current");
        var savings = await AccountAsync(s.Db, "Legs all savings");
        foreach (var month in new[] { 9, 10, 11 })
        {
            var day = new DateOnly(2026, month, 26);
            await AddLegAsync(s, current, $"all-out-{month}", MovementDirection.Out, day, savings);
            await AddLegAsync(s, savings, $"all-in-{month}", MovementDirection.In, day, current);
        }

        var ids = (await LegsAsync(s, current, savings)).Select(m => m.Id).ToList();
        var result = await InboxCommands.ConfirmAllAsync(s.Db, s.Interest, s.Clock, CancellationToken.None, ids);

        result.ShouldBe(new ConfirmAllResult(Confirmed: 3, Skipped: 0));
        var booked = await s.Db.Transactions.AsNoTracking()
            .Where(t => t.AccountId == current || t.CounterAccountId == current).ToListAsync();
        booked.Count.ShouldBe(3);
        booked.ShouldAllBe(t => t.Type == TransactionType.Transfer && t.AccountId == current &&
                                t.CounterAccountId == savings && t.BaseAmount == 200m);
        var legs = await LegsAsync(s, current, savings);
        legs.Count(m => m.State == BankMovementState.Confirmed).ShouldBe(3);
        legs.Count(m => m.State == BankMovementState.Linked && m.LinkedAutomatically).ShouldBe(3);
        legs.GroupBy(m => m.TransactionId).ShouldAllBe(g => g.Count() == 2);
    }

    [Fact]
    public async Task A_leg_that_arrives_after_its_transfer_was_confirmed_is_linked_to_it()
    {
        using var s = await ScopeAsync();
        var current = await AccountAsync(s.Db, "Legs later current");
        var savings = await AccountAsync(s.Db, "Legs later savings");
        var day = new DateOnly(2026, 8, 26);
        await AddLegAsync(s, current, "later-out", MovementDirection.Out, day, savings);
        var outgoing = await s.Db.BankMovements.SingleAsync(m => m.AccountId == current);
        var transaction = (await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, outgoing.Id,
            new ConfirmRequest(), CancellationToken.None)).Value;

        await AddLegAsync(s, savings, "later-in", MovementDirection.In, day.AddDays(1), current);
        await AddLegAsync(s, savings, "later-in-again", MovementDirection.In, day.AddDays(1), current);

        var incoming = await s.Db.BankMovements.AsNoTracking().Where(m => m.AccountId == savings)
            .ToDictionaryAsync(m => m.Identity);
        incoming["later-in"].State.ShouldBe(BankMovementState.Linked);
        incoming["later-in"].TransactionId.ShouldBe(transaction.Id);
        incoming["later-in-again"].State.ShouldBe(BankMovementState.New);
    }

    [Fact]
    public async Task A_leg_synced_before_the_other_account_was_mapped_is_suggested_as_a_transfer()
    {
        using var s = await ScopeAsync();
        var current = await AccountAsync(s.Db, "Legs unmapped current");
        var savings = await AccountAsync(s.Db, "Legs unmapped savings");
        var day = new DateOnly(2026, 7, 26);
        await AddLegAsync(s, current, "unmapped-out", MovementDirection.Out, day, other: null);

        await AddLegAsync(s, savings, "unmapped-in", MovementDirection.In, day, current);

        var outgoing = await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.AccountId == current);
        outgoing.SuggestedType.ShouldBe(TransactionType.Transfer);
        outgoing.SuggestedCounterAccountId.ShouldBe(savings);
    }

    [Fact]
    public async Task An_undone_leg_can_be_linked_to_its_transfer_again()
    {
        using var s = await ScopeAsync();
        var current = await AccountAsync(s.Db, "Legs undo current");
        var savings = await AccountAsync(s.Db, "Legs undo savings");
        var day = new DateOnly(2026, 6, 26);
        await AddLegAsync(s, current, "undo-out", MovementDirection.Out, day, savings);
        await AddLegAsync(s, savings, "undo-in", MovementDirection.In, day, current);
        var outgoing = await s.Db.BankMovements.SingleAsync(m => m.AccountId == current);
        var incoming = await s.Db.BankMovements.SingleAsync(m => m.AccountId == savings);
        var transaction = (await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, outgoing.Id,
            new ConfirmRequest(), CancellationToken.None)).Value;
        (await InboxCommands.UnlinkAsync(s.Db, incoming.Id, CancellationToken.None)).IsSuccess.ShouldBeTrue();

        (await InboxCommands.LinkAsync(s.Db, s.Clock, incoming.Id, transaction.Id, CancellationToken.None)).IsSuccess
            .ShouldBeTrue();
    }

    [Fact]
    public async Task Movements_follow_their_bank_account_from_an_archived_account_to_an_active_one()
    {
        using var s = await ScopeAsync();
        var old = await AccountAsync(s.Db, "Moved old bank");
        var target = await AccountAsync(s.Db, "Moved new bank");
        var category = await ExpenseCategoryAsync(s.Db);
        var waiting = await AddAsync(s, old, "moved-new", 5m, "LOJA MUDADA");
        var ignored = await AddAsync(s, old, "moved-ignored", 6m, "LOJA MUDADA");
        await InboxCommands.IgnoreAsync(s.Db, s.Clock, ignored.Id, CancellationToken.None);
        (await s.Db.Accounts.SingleAsync(a => a.Id == old)).Archive(s.Clock.GetUtcNow());
        await s.Db.SaveChangesAsync(CancellationToken.None);
        var request = new ConfirmRequest(CategoryId: category.Id);
        (await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, waiting.Id, request, CancellationToken.None))
            .IsFailure.ShouldBeTrue();
        (await InboxEndpoints.ListAsync(s.Db, InboxList.New, old, CancellationToken.None)).ShouldHaveSingleItem();

        await s.Inbox.MoveAsync(old, target, CancellationToken.None);

        var confirmed = await InboxCommands.ConfirmAsync(s.Db, s.Interest, s.Clock, waiting.Id, request,
            CancellationToken.None);
        confirmed.Value.AccountId.ShouldBe(target);
        await AddAsync(s, target, "moved-ignored", 6m, "LOJA MUDADA");
        var kept = await s.Db.BankMovements.AsNoTracking().SingleAsync(m => m.Identity == "moved-ignored");
        kept.AccountId.ShouldBe(target);
        kept.State.ShouldBe(BankMovementState.Ignored);
    }
}
