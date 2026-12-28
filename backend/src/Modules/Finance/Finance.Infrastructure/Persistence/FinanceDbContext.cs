using Finance.Application.Abstractions;
using Finance.Domain.Accounts;
using Finance.Domain.Allocation;
using Finance.Domain.Budgets;
using Finance.Domain.Categories;
using Finance.Domain.Goals;
using Finance.Domain.Imports;
using Finance.Domain.Inbox;
using Finance.Domain.Interest;
using Finance.Domain.Loans;
using Finance.Domain.Recurring;
using Finance.Domain.Transactions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Finance.Infrastructure.Persistence;

public sealed class FinanceDbContext(DbContextOptions<FinanceDbContext> options, IDataProtectionProvider protection)
    : DbContext(options), IFinanceDb
{
    public const string Schema = "finance";

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<AllocationBucket> Buckets => Set<AllocationBucket>();
    public DbSet<AllocationCheck> AllocationChecks => Set<AllocationCheck>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<TransactionAudit> TransactionAudits => Set<TransactionAudit>();
    public DbSet<RecurringTransaction> RecurringTransactions => Set<RecurringTransaction>();
    public DbSet<ExpectedTransaction> ExpectedTransactions => Set<ExpectedTransaction>();
    public DbSet<Budget> Budgets => Set<Budget>();
    public DbSet<FinancialGoal> Goals => Set<FinancialGoal>();
    public DbSet<ImportBatch> Imports => Set<ImportBatch>();
    public DbSet<AccountInterestRate> InterestRates => Set<AccountInterestRate>();
    public DbSet<InterestMonth> InterestMonths => Set<InterestMonth>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<BankMovement> BankMovements => Set<BankMovement>();
    public DbSet<BankBalanceReading> BankBalanceReadings => Set<BankBalanceReading>();
    public DbSet<CategoryRule> CategoryRules => Set<CategoryRule>();
    public DbSet<InboxSettings> InboxSettings => Set<InboxSettings>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Money is numeric(19,4) everywhere; never float.
        configurationBuilder.Properties<decimal>().HavePrecision(19, 4);
        configurationBuilder.Properties<string>().HaveMaxLength(200);
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var b = modelBuilder;
        b.HasDefaultSchema(Schema);

        // Account identifiers (IBAN, account numbers) are encrypted at rest with ASP.NET Data Protection.
        var protector = protection.CreateProtector("finance.account-identifier.v1");
        var identifierConverter = new ValueConverter<string?, string?>(
            v => v == null ? null : protector.Protect(v),
            v => v == null ? null : protector.Unprotect(v));

        b.Entity<Account>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.Institution).HasMaxLength(80);
            e.Property(x => x.Identifier).HasConversion(identifierConverter).HasMaxLength(1024);
            e.Ignore(x => x.IsManual);
            e.Ignore(x => x.IsLiability);
            e.Ignore(x => x.IsPerson);
            e.Ignore(x => x.SupportsInterest);
        });

        b.Entity<Loan>(e =>
        {
            e.ToTable("loans");
            e.HasIndex(x => x.AccountId).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.SpreadPercent).HasPrecision(9, 4);
            e.Property(x => x.IndexName).HasMaxLength(40);
            e.HasMany(x => x.Rates).WithOne().HasForeignKey(x => x.LoanId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Prepayments).WithOne().HasForeignKey(x => x.LoanId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Rates).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Navigation(x => x.Prepayments).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        // Children get their id in the domain: new ones added to a tracked loan must be inserted, not updated.
        b.Entity<LoanRate>(e =>
        {
            e.ToTable("loan_rates");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.AnnualRatePercent).HasPrecision(9, 4);
            e.Property(x => x.IndexRatePercent).HasPrecision(9, 4);
            e.HasIndex(x => new { x.LoanId, x.EffectiveFrom }).IsUnique();
        });

        b.Entity<LoanPrepayment>(e =>
        {
            e.ToTable("loan_prepayments");
            e.Property(x => x.Id).ValueGeneratedNever();
        });

        b.Entity<AccountInterestRate>(e =>
        {
            e.ToTable("account_interest_rates");
            e.Property(x => x.AnnualRatePercent).HasPrecision(9, 4);
            e.Property(x => x.WithholdingPercent).HasPrecision(9, 4);
            // Append-only history: one period per start date.
            e.HasIndex(x => new { x.AccountId, x.EffectiveFrom }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<InterestMonth>(e =>
        {
            e.ToTable("interest_months");
            e.Ignore(x => x.Period);
            e.Ignore(x => x.IsResolved);
            e.HasIndex(x => new { x.AccountId, x.Year, x.Month }).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Category>(e =>
        {
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Color).HasMaxLength(7);
            e.Property(x => x.Icon).HasMaxLength(40);
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AllocationBucket>(e =>
        {
            e.ToTable("allocation_buckets");
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(60);
        });

        b.Entity<AllocationCheck>(e =>
        {
            e.HasKey(x => new { x.Year, x.Month, x.BucketId });
            e.Ignore(x => x.Period);
            e.HasOne<AllocationBucket>().WithMany().HasForeignKey(x => x.BucketId);
        });

        b.Entity<Transaction>(e =>
        {
            e.HasQueryFilter(x => x.DeletedAtUtc == null);
            e.Property(x => x.OriginalCurrency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.BaseCurrency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.FxRate).HasPrecision(19, 10);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.Property(x => x.ExternalId).HasMaxLength(128);
            e.HasIndex(x => x.SharedFromId);
            e.Ignore(x => x.IsShare);
            e.Property(x => x.AssetSymbol).HasMaxLength(32);
            e.Property(x => x.AssetIsin).HasMaxLength(12);
            e.Property(x => x.AssetPriceSource).HasMaxLength(32);
            e.Property(x => x.AssetQuantity).HasPrecision(28, 10);
            e.Property(x => x.AssetUnitPrice).HasPrecision(28, 10);
            e.HasIndex(x => x.OccurredOn);
            e.HasIndex(x => new { x.Type, x.OccurredOn });
            e.HasIndex(x => x.CategoryId);
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.ImportId);
            // Idempotency for imports and broker syncs: the same external record can only land once.
            e.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL");
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.CounterAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AllocationBucket>().WithMany().HasForeignKey(x => x.BucketId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<FinancialGoal>().WithMany().HasForeignKey(x => x.GoalId).OnDelete(DeleteBehavior.SetNull);
            e.Ignore(x => x.IsSplit);
            // Split lines live in their own table so reports can group by a line's category in SQL.
            e.OwnsMany(x => x.Splits, s =>
            {
                s.ToTable("transaction_splits");
                s.WithOwner().HasForeignKey("TransactionId");
                s.HasKey(x => x.Id);
                s.Property(x => x.Id).ValueGeneratedNever();
                s.Property(x => x.Note).HasMaxLength(SplitRules.MaxNoteLength);
                s.HasIndex(x => x.CategoryId);
                s.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            });
            e.Navigation(x => x.Splits).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<TransactionAudit>(e =>
        {
            e.ToTable("transaction_audit");
            e.Property(x => x.Actor).HasMaxLength(100);
            e.Property(x => x.Changes).HasColumnType("jsonb");
            e.HasIndex(x => x.TransactionId);
        });

        b.Entity<RecurringTransaction>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.OwnsMany(x => x.Splits, s =>
            {
                s.ToTable("recurring_transaction_splits");
                s.WithOwner().HasForeignKey("RecurringTransactionId");
                s.HasKey(x => x.Id);
                s.Property(x => x.Id).ValueGeneratedNever();
                s.Property(x => x.Note).HasMaxLength(SplitRules.MaxNoteLength);
                s.HasIndex(x => x.CategoryId);
                s.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            });
            e.Navigation(x => x.Splits).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.OwnsMany(x => x.Shares, s =>
            {
                s.ToTable("recurring_transaction_shares");
                s.WithOwner().HasForeignKey("RecurringTransactionId");
                s.HasKey(x => x.Id);
                s.Property(x => x.Id).ValueGeneratedNever();
                s.Property(x => x.Percent).HasPrecision(9, 6);
                s.HasOne<Account>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            });
            e.Navigation(x => x.Shares).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<ExpectedTransaction>(e =>
        {
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.HasIndex(x => new { x.RecurringTransactionId, x.DueOn }).IsUnique();
            e.HasIndex(x => x.Status);
            e.HasOne<RecurringTransaction>().WithMany().HasForeignKey(x => x.RecurringTransactionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Budget>(e =>
        {
            e.HasIndex(x => x.EffectiveFrom).IsUnique();
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasMany(x => x.Items).WithOne().HasForeignKey(x => x.BudgetId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<BudgetItem>(e =>
        {
            // Ids are assigned in the domain: items added when a version is replaced are new, not stale updates.
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Value).HasPrecision(19, 6);
            e.HasOne<AllocationBucket>().WithMany().HasForeignKey(x => x.BucketId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Category>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ImportBatch>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(64);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.FileSha256).HasMaxLength(64);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.HasIndex(x => x.CreatedAtUtc);
        });

        b.Entity<BankMovement>(e =>
        {
            e.ToTable("bank_movements");
            e.Property(x => x.Identity).HasMaxLength(BankMovement.MaxIdentityLength);
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.Description).HasMaxLength(BankMovement.MaxTextLength);
            e.Property(x => x.Counterparty).HasMaxLength(BankMovement.MaxTextLength);
            e.Property(x => x.MerchantKey).HasMaxLength(BankMovement.MaxTextLength);
            e.HasIndex(x => new { x.AccountId, x.Identity }).IsUnique();
            e.HasIndex(x => x.State);
            e.HasIndex(x => x.TransactionId);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<BankBalanceReading>(e =>
        {
            e.ToTable("bank_balance_readings");
            e.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
            e.Property(x => x.Type).HasMaxLength(BankBalanceReading.MaxTypeLength);
            e.HasIndex(x => new { x.AccountId, x.On }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<CategoryRule>(e =>
        {
            e.ToTable("category_rules");
            e.Property(x => x.MerchantKey).HasMaxLength(BankMovement.MaxTextLength);
            e.HasIndex(x => x.MerchantKey).IsUnique();
        });

        b.Entity<InboxSettings>(e =>
        {
            e.ToTable("inbox_settings");
            e.Property(x => x.AmountTolerancePercent).HasDefaultValue(Domain.Inbox.InboxSettings.DefaultTolerancePercent)
                .ValueGeneratedNever();
            e.Property(x => x.MatchWindowDays).HasDefaultValue(Domain.Inbox.InboxSettings.DefaultWindowDays).ValueGeneratedNever();
        });

        b.Entity<FinancialGoal>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Icon).HasMaxLength(40);
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.SetNull);
        });
    }
}
