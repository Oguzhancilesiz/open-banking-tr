using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpenBankingTr.Bank.Domain;

namespace OpenBankingTr.Bank.Data;

public sealed class BankDbContext(DbContextOptions<BankDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CompanyUser> CompanyUsers => Set<CompanyUser>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<AccountTransaction> Transactions => Set<AccountTransaction>();
    public DbSet<Consent> Consents => Set<Consent>();
    public DbSet<IssuedToken> Tokens => Set<IssuedToken>();
    public DbSet<ScaSession> ScaSessions => Set<ScaSession>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<IdempotentResponse> IdempotentResponses => Set<IdempotentResponse>();
    public DbSet<AutomaticQueryCounter> AutomaticQueryCounters => Set<AutomaticQueryCounter>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(23, 5);
        // PostgreSQL timestamptz yalnız UTC kabul eder.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(e =>
        {
            e.ToTable("customers");
            e.HasIndex(x => x.CustomerNo).IsUnique();
            e.HasIndex(x => x.NationalId).IsUnique();
            e.Property(x => x.CustomerNo).HasMaxLength(30);
            e.Property(x => x.NationalId).HasMaxLength(11);
            e.Property(x => x.FullName).HasMaxLength(140);
        });
        modelBuilder.Entity<Company>(e =>
        {
            e.ToTable("companies");
            e.HasIndex(x => x.CustomerNo).IsUnique();
            e.HasIndex(x => x.TaxNo).IsUnique();
            e.Property(x => x.CustomerNo).HasMaxLength(30);
            e.Property(x => x.TaxNo).HasMaxLength(10);
            e.Property(x => x.Title).HasMaxLength(140);
        });
        modelBuilder.Entity<CompanyUser>(e =>
        {
            e.ToTable("company_users");
            e.HasKey(x => new { x.CompanyId, x.CustomerId });
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        });
        modelBuilder.Entity<Account>(e =>
        {
            e.ToTable("accounts", t => t.HasCheckConstraint(
                "ck_accounts_single_owner", "(\"CustomerId\" IS NULL) <> (\"CompanyId\" IS NULL)"));
            e.HasIndex(x => x.Iban).IsUnique();
            e.Property(x => x.Iban).HasMaxLength(26);
            e.Property(x => x.Currency).HasMaxLength(3);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        });
        modelBuilder.Entity<AccountTransaction>(e =>
        {
            e.ToTable("transactions", t => t.HasCheckConstraint("ck_transactions_amount", "\"Amount\" > 0"));
            // İşlem listesinin tek erişim yolu: hesap + zaman aralığı, zamana göre sıralı.
            e.HasIndex(x => new { x.AccountId, x.OccurredAt, x.Id });
            e.HasIndex(x => x.TransactionNo).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId);
        });
        modelBuilder.Entity<Consent>(ConfigureConsent);
        modelBuilder.Entity<IssuedToken>(e =>
        {
            e.ToTable("tokens");
            e.HasKey(x => x.Hash);
            e.HasIndex(x => x.ExpiresAt);
            e.HasOne<Consent>().WithMany().HasForeignKey(x => x.ConsentId);
        });
        modelBuilder.Entity<ScaSession>(e =>
        {
            e.ToTable("sca_sessions");
            e.HasKey(x => x.IdHash);
            e.HasIndex(x => x.ExpiresAt);
            e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
            e.HasOne<Consent>().WithMany().HasForeignKey(x => x.ConsentId);
        });
        modelBuilder.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.HasIndex(x => new { x.ConsentId, x.At });
        });
        modelBuilder.Entity<IdempotentResponse>(e =>
        {
            e.ToTable("idempotent_responses");
            e.HasKey(x => x.Checksum);
            e.HasIndex(x => x.ExpiresAt);
        });
        modelBuilder.Entity<AutomaticQueryCounter>(e =>
        {
            e.ToTable("automatic_query_counters");
            e.HasKey(x => new { x.Key, x.WindowStart });
        });
    }

    private static void ConfigureConsent(EntityTypeBuilder<Consent> e)
    {
        e.ToTable("consents");
        e.Property(x => x.Status).HasMaxLength(1);
        e.Property(x => x.CancelCode).HasMaxLength(2);
        e.Property(x => x.TppCode).HasMaxLength(4);
        e.Property(x => x.RedirectUri).HasMaxLength(1024);
        e.Property<uint>("xmin").IsRowVersion();
        e.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId);
        e.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        e.HasIndex(x => new { x.Status, x.UpdatedAt });

        // Uygulama kilidinin arkasındaki son güvence: bir müşterinin bir YÖS için
        // en fazla bir "bekleyen" ve bir "kullanılan" rızası olabilir.
        e.HasIndex(x => x.OwnerKey, "ux_consents_one_pending").IsUnique().HasFilter("\"Status\" = 'B'");
        e.HasIndex(x => x.OwnerKey, "ux_consents_one_active").IsUnique().HasFilter("\"Status\" = 'K'");
    }

    private sealed class UtcConverter() : ValueConverter<DateTimeOffset, DateTimeOffset>(
        value => value.ToUniversalTime(), value => value);
}
