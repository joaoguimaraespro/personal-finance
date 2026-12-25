using Finance.Domain.Accounts;
using Finance.Domain.Categories;
using Finance.Domain.Inbox;
using Finance.Domain.Transactions;
using Finance.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SharedKernel;
using Testcontainers.PostgreSql;

namespace Integration.Tests;

/// <summary>The inbox tables on a real PostgreSQL: one movement per bank identity and account, one rule per merchant.</summary>
public sealed class BankInboxPersistenceTests : IAsyncLifetime
{
    private const string MigrationBeforeInbox = "20261018172114_TransferFromOutside";
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17.6-alpine")
        .WithDatabase("finance")
        .WithUsername("finance_test")
        .WithPassword("finance_test")
        .Build();

    public async ValueTask InitializeAsync() => await _db.StartAsync();

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private FinanceDbContext NewContext(string database) => new(
        new DbContextOptionsBuilder<FinanceDbContext>()
            .UseNpgsql(ConnectionString(database), npgsql => npgsql
                .MigrationsHistoryTable("__ef_migrations", FinanceDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options,
        new EphemeralDataProtectionProvider());

    private string ConnectionString(string database) =>
        new Npgsql.NpgsqlConnectionStringBuilder(_db.GetConnectionString()) { Database = database }.ConnectionString;

    private async Task<FinanceDbContext> FreshDatabaseAsync(string name)
    {
        await using (var admin = new Npgsql.NpgsqlConnection(_db.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return NewContext(name);
    }

    private static BankMovement Movement(Guid account, string identity) =>
        BankMovement.Create(account, DataSource.Bank, new BankMovementDraft(identity, new DateOnly(2026, 12, 15), null,
            12.50m, "EUR", MovementDirection.Out, "COMPRA 1234 SUPERMERCADO EXEMPLO", null)).Value;

    private static Account NewAccount() =>
        Account.Create("Demo bank", AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));

    [Fact]
    public async Task Migration_applies_on_an_empty_database_and_round_trips_the_inbox()
    {
        await using var db = await FreshDatabaseAsync("inbox_empty");
        await db.Database.MigrateAsync();
        var account = NewAccount();
        db.Accounts.Add(account);
        var movement = Movement(account.Id, "entry-001");
        movement.Link(Guid.NewGuid(), automatically: true, Now);
        db.BankMovements.Add(movement);
        db.CategoryRules.Add(CategoryRule.FromConfirmation("SUPERMERCADO EXEMPLO",
            new RuleTarget(TransactionType.Expense, Guid.NewGuid(), ExpenseNature.Variable, null), Now).Value);
        var settings = InboxSettings.CreateDefault();
        settings.SetAiSuggestions(true);
        db.InboxSettings.Add(settings);
        await db.SaveChangesAsync();

        await using var read = NewContext("inbox_empty");
        var stored = await read.BankMovements.SingleAsync();
        stored.Identity.ShouldBe("entry-001");
        stored.Amount.ShouldBe(12.50m);
        stored.State.ShouldBe(BankMovementState.Linked);
        stored.LinkedAutomatically.ShouldBeTrue();
        stored.MerchantKey.ShouldBe("SUPERMERCADO EXEMPLO");
        (await read.CategoryRules.SingleAsync()).Hits.ShouldBe(1);
        (await read.InboxSettings.SingleAsync()).AiSuggestionsEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task The_same_identity_twice_for_one_account_is_refused()
    {
        await using var db = await FreshDatabaseAsync("inbox_unique");
        await db.Database.MigrateAsync();
        var account = NewAccount();
        var other = NewAccount();
        db.Accounts.AddRange(account, other);
        db.BankMovements.AddRange(Movement(account.Id, "entry-001"), Movement(other.Id, "entry-001"));
        await db.SaveChangesAsync();

        await using var again = NewContext("inbox_unique");
        again.BankMovements.Add(Movement(account.Id, "entry-001"));
        await Should.ThrowAsync<DbUpdateException>(() => again.SaveChangesAsync());
    }

    [Fact]
    public async Task The_same_merchant_key_twice_is_refused()
    {
        await using var db = await FreshDatabaseAsync("inbox_rules");
        await db.Database.MigrateAsync();
        var target = new RuleTarget(TransactionType.Expense, Guid.NewGuid(), null, null);
        db.CategoryRules.AddRange(CategoryRule.FromConfirmation("LOJA EXEMPLO", target, Now).Value,
            CategoryRule.FromConfirmation("LOJA EXEMPLO", target, Now).Value);

        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Migration_applies_on_a_seeded_database()
    {
        await using var db = await FreshDatabaseAsync("inbox_seeded");
        await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeInbox);
        var account = NewAccount();
        db.Accounts.Add(account);
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();

        await using var after = NewContext("inbox_seeded");
        (await after.Accounts.SingleAsync()).Id.ShouldBe(account.Id);
        after.BankMovements.Add(Movement(account.Id, "entry-001"));
        await after.SaveChangesAsync();
        (await after.BankMovements.CountAsync()).ShouldBe(1);
        (await after.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }
}
