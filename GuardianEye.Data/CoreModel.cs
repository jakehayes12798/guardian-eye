using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Data;

/// <summary>
/// The shared <c>core</c> schema mapping. <see cref="CoreDbContext"/> owns its migrations; Lens contexts
/// include it with <paramref name="excludeFromMigrations"/> so they can declare foreign keys to it
/// without generating its tables.
/// </summary>
public static class CoreModel
{
    public const string Schema = "core";

    public static void Configure(ModelBuilder b, bool excludeFromMigrations)
    {
        b.Entity<Household>(e =>
        {
            e.ToTable(
                "household",
                Schema,
                t =>
                {
                    if (excludeFromMigrations)
                        t.ExcludeFromMigrations();
                }
            );
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
        });

        b.Entity<DataSubject>(e =>
        {
            e.ToTable(
                "data_subject",
                Schema,
                t =>
                {
                    if (excludeFromMigrations)
                        t.ExcludeFromMigrations();
                }
            );
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.DisplayName).IsRequired().HasMaxLength(200);
            e.HasOne(x => x.Household)
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new
                {
                    x.HouseholdId,
                    x.Kind,
                    x.DisplayName,
                })
                .IsUnique();
        });

        b.Entity<SourceDocument>(e =>
        {
            e.ToTable(
                "source_document",
                Schema,
                t =>
                {
                    if (excludeFromMigrations)
                        t.ExcludeFromMigrations();
                }
            );
            e.HasKey(x => x.Id);
            e.Property(x => x.Domain).IsRequired().HasMaxLength(50);
            e.Property(x => x.FileName).IsRequired().HasMaxLength(500);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Sha256).IsRequired().HasMaxLength(64);
            e.Property(x => x.StoragePath).IsRequired().HasMaxLength(1000);
            e.HasOne<Household>()
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.HouseholdId, x.Sha256 }).IsUnique();
        });

        b.Entity<CareReminder>(e =>
        {
            e.ToTable(
                "care_reminder",
                Schema,
                t =>
                {
                    if (excludeFromMigrations)
                        t.ExcludeFromMigrations();
                }
            );
            e.HasKey(x => x.Id);
            e.Property(x => x.Domain).IsRequired().HasMaxLength(30);
            e.Property(x => x.EventKey).IsRequired().HasMaxLength(300);
            e.Property(x => x.ItemKind).IsRequired().HasMaxLength(40);
            e.Property(x => x.ItemDisplay).IsRequired().HasMaxLength(500);
            e.Property(x => x.DueDateIsManual).IsRequired().HasDefaultValue(false);
            e.Property(x => x.Status)
                .IsRequired()
                .HasMaxLength(20)
                .HasDefaultValue(CareReminder.Active);
            e.HasIndex(x => new
                {
                    x.HouseholdId,
                    x.Domain,
                    x.EventKey,
                })
                .IsUnique();
            e.HasIndex(x => new
            {
                x.Domain,
                x.SubjectId,
                x.DueOn,
            });
            e.HasOne<Household>()
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options)
{
    public DbSet<Household> Households => Set<Household>();
    public DbSet<DataSubject> DataSubjects => Set<DataSubject>();
    public DbSet<SourceDocument> SourceDocuments => Set<SourceDocument>();
    public DbSet<PersonAccount> PersonAccounts => Set<PersonAccount>();
    public DbSet<Guardianship> Guardianships => Set<Guardianship>();
    public DbSet<AccessGrant> AccessGrants => Set<AccessGrant>();
    public DbSet<GrantEvent> GrantEvents => Set<GrantEvent>();
    public DbSet<AccessLogEntry> AccessLog => Set<AccessLogEntry>();

    /// <summary>Gets shared reminders for scheduled care events.</summary>
    public DbSet<CareReminder> CareReminders => Set<CareReminder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        CoreModel.Configure(modelBuilder, excludeFromMigrations: false);
        AccessModel.Configure(modelBuilder, excludeFromMigrations: false);
    }
}
