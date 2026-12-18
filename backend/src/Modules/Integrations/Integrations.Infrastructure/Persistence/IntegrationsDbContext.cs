using Integrations.Application;
using Integrations.Application.Banks;
using Integrations.Application.Connections;
using Microsoft.EntityFrameworkCore;

namespace Integrations.Infrastructure.Persistence;

public sealed class IntegrationsDbContext(DbContextOptions<IntegrationsDbContext> options) : DbContext(options), IIntegrationsDb
{
    public const string Schema = "integrations";

    public DbSet<BrokerConnection> Connections => Set<BrokerConnection>();
    public DbSet<SyncJob> SyncJobs => Set<SyncJob>();
    public DbSet<BankConnection> BankConnections => Set<BankConnection>();
    public DbSet<BankAccountLink> BankAccounts => Set<BankAccountLink>();
    public DbSet<BankSyncJob> BankSyncJobs => Set<BankSyncJob>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<string>().HaveMaxLength(200);
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<BrokerConnection>(e =>
        {
            e.ToTable("broker_connections");
            e.Property(x => x.ProtectedCredentials).HasMaxLength(4000);
            e.Property(x => x.LastError).HasMaxLength(500);
            // Movements of the whole account history (Binance): a few hundred KB at most.
            e.Property(x => x.HistoryState).HasColumnType("text").HasMaxLength(10_000_000);
            e.HasIndex(x => x.AccountId).IsUnique();
        });
        modelBuilder.Entity<SyncJob>(e =>
        {
            e.Property(x => x.Errors).HasColumnType("jsonb").HasMaxLength(20000);
            e.HasIndex(x => new { x.ConnectionId, x.StartedAtUtc });
            e.HasOne<BrokerConnection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });
        ConfigureBanks(modelBuilder);
    }

    private static void ConfigureBanks(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BankConnection>(e =>
        {
            e.ToTable("bank_connections");
            e.Property(x => x.ProtectedSession).HasMaxLength(4000);
            e.Property(x => x.LastError).HasMaxLength(BankConnection.MaxErrorLength);
        });
        modelBuilder.Entity<BankAccountLink>(e =>
        {
            e.ToTable("bank_accounts");
            e.Property(x => x.MaskedIban).HasMaxLength(4);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.HasIndex(x => new { x.ConnectionId, x.ProviderAccountId }).IsUnique();
            e.HasOne<BankConnection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<BankSyncJob>(e =>
        {
            e.ToTable("bank_sync_jobs");
            e.Property(x => x.Errors).HasColumnType("jsonb").HasMaxLength(20000);
            e.HasIndex(x => new { x.ConnectionId, x.StartedAtUtc });
            e.HasOne<BankConnection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
