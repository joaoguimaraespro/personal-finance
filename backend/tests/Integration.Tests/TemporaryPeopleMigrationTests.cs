using Finance.Domain.Accounts;
using Finance.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Testcontainers.PostgreSql;

namespace Integration.Tests;

public sealed class TemporaryPeopleMigrationTests : IAsyncLifetime
{
    private const string MigrationBefore = "20261217200205_BankMovementDuplicates";
    private static readonly DateOnly Today = new(2026, 12, 25);

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17.6-alpine")
        .WithDatabase("finance")
        .WithUsername("finance_test")
        .WithPassword("finance_test")
        .Build();

    public async ValueTask InitializeAsync() => await _db.StartAsync();

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private FinanceDbContext NewContext() => new(
        new DbContextOptionsBuilder<FinanceDbContext>()
            .UseNpgsql(_db.GetConnectionString(), npgsql => npgsql
                .MigrationsHistoryTable("__ef_migrations", FinanceDbContext.Schema))
            .UseSnakeCaseNamingConvention()
            .Options,
        new EphemeralDataProtectionProvider());

    [Fact]
    public async Task People_from_before_the_migration_stay_permanent()
    {
        var existing = Guid.NewGuid();
        await using (var before = NewContext())
        {
            await before.GetService<IMigrator>().MigrateAsync(MigrationBefore);
            await using var seed = new Npgsql.NpgsqlConnection(_db.GetConnectionString());
            await seed.OpenAsync();
            await using var insert = new Npgsql.NpgsqlCommand(
                """
                INSERT INTO finance.accounts (id, name, kind, currency, opening_balance, opening_balance_on,
                    interest_payout, restricted_use, created_at_utc, updated_at_utc)
                VALUES (@id, 'Pessoa Exemplo', 'Person', 'EUR', 0, '2026-01-01', 'Monthly', false, now(), now())
                """, seed);
            insert.Parameters.AddWithValue("id", existing);
            await insert.ExecuteNonQueryAsync();
        }

        await using var db = NewContext();
        await db.Database.MigrateAsync();
        var temporary = Account.CreateTemporaryPerson("Pessoa Nova", "EUR", Today);
        db.Accounts.Add(temporary);
        await db.SaveChangesAsync();

        await using var after = NewContext();
        (await after.Accounts.SingleAsync(a => a.Id == existing)).IsTemporary.ShouldBeFalse();
        (await after.Accounts.SingleAsync(a => a.Id == temporary.Id)).IsTemporary.ShouldBeTrue();
        (await after.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }
}
