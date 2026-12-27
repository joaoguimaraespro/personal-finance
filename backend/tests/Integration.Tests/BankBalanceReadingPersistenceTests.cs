using Finance.Application.Abstractions;
using Finance.Application.Inbox;
using Finance.Domain.Accounts;
using Finance.Infrastructure.Persistence;
using Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Integration.Tests;

[Collection(ApiCollection.Name)]
public sealed class BankBalanceReadingPersistenceTests(ApiFactory factory)
{
    private const string MigrationBeforeReadings = "20261217200205_BankMovementDuplicates";
    private static readonly DateOnly Day = new(2026, 12, 25);

    private static Account NewAccount(string name) =>
        Account.Create(name, AccountKind.Bank, "EUR", 0m, new DateOnly(2026, 1, 1));

    [Fact]
    public async Task Each_account_keeps_one_reading_per_day_and_the_latest_wins()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var account = NewAccount("Reading bank");
        db.Accounts.Add(account);
        await db.SaveChangesAsync(CancellationToken.None);
        BankBalanceDraft[] drafts =
        [
            new(1000m, "EUR", Day.AddDays(-1), "CLBD"),
            new(1250m, "EUR", Day, "ITBD"),
            new(1190.50m, "EUR", Day, "CLBD"),
        ];

        foreach (var draft in drafts)
        {
            (await inbox.RecordBalanceAsync(account.Id, draft, CancellationToken.None)).IsSuccess.ShouldBeTrue();
        }

        var stored = await db.BankBalanceReadings.AsNoTracking().Where(r => r.AccountId == account.Id)
            .OrderBy(r => r.On).ToListAsync();
        stored.Select(r => (r.On, r.Amount, r.Type)).ShouldBe(
            [(Day.AddDays(-1), 1000m, "CLBD"), (Day, 1190.50m, "CLBD")]);
    }

    [Fact]
    public async Task A_refused_reading_stores_nothing()
    {
        await factory.OwnerAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        var inbox = scope.ServiceProvider.GetRequiredService<IBankInbox>();
        var account = NewAccount("Refused reading bank");
        db.Accounts.Add(account);
        await db.SaveChangesAsync(CancellationToken.None);

        var foreign = await inbox.RecordBalanceAsync(account.Id, new BankBalanceDraft(5m, "USD", Day, "CLBD"),
            CancellationToken.None);
        var unknown = await inbox.RecordBalanceAsync(Guid.NewGuid(), new BankBalanceDraft(5m, "EUR", Day, "CLBD"),
            CancellationToken.None);

        foreign.Error.ShouldBe(BankBalanceErrors.OtherCurrency);
        unknown.Error.ShouldBe(BankInbox.AccountNotFound);
        (await db.BankBalanceReadings.AnyAsync(r => r.AccountId == account.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task Migration_applies_on_a_seeded_database()
    {
        await using var server = new PostgreSqlBuilder("postgres:17.6-alpine")
            .WithDatabase("finance").WithUsername("finance_test").WithPassword("finance_test").Build();
        await server.StartAsync();
        FinanceDbContext NewContext() => new(
            new DbContextOptionsBuilder<FinanceDbContext>()
                .UseNpgsql(server.GetConnectionString(), npgsql => npgsql
                    .MigrationsHistoryTable("__ef_migrations", FinanceDbContext.Schema))
                .UseSnakeCaseNamingConvention()
                .Options,
            new EphemeralDataProtectionProvider());
        var seeded = Guid.NewGuid();
        await using (var before = NewContext())
        {
            await before.GetService<IMigrator>().MigrateAsync(MigrationBeforeReadings);
            await using (var seed = new Npgsql.NpgsqlConnection(server.GetConnectionString()))
            {
                await seed.OpenAsync();
                await using var insert = new Npgsql.NpgsqlCommand(
                    """
                    INSERT INTO finance.accounts (id, name, kind, currency, opening_balance, opening_balance_on,
                        interest_payout, restricted_use, created_at_utc, updated_at_utc)
                    VALUES (@id, 'Seeded bank', 'Bank', 'EUR', 0, '2026-01-01', 'Monthly', false, now(), now())
                    """, seed);
                insert.Parameters.AddWithValue("id", seeded);
                await insert.ExecuteNonQueryAsync();
            }

            await before.Database.MigrateAsync();
        }

        await using var after = NewContext();
        var kept = await after.Accounts.SingleAsync();
        kept.Id.ShouldBe(seeded);
        var draft = new BankBalanceDraft(10m, "EUR", Day, "CLBD");
        after.BankBalanceReadings.Add(BankBalanceReading.Create(kept, draft, DateTimeOffset.UtcNow).Value);
        await after.SaveChangesAsync();
        after.BankBalanceReadings.Add(BankBalanceReading.Create(kept, draft, DateTimeOffset.UtcNow).Value);
        await Should.ThrowAsync<DbUpdateException>(() => after.SaveChangesAsync());
        (await after.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
    }
}
