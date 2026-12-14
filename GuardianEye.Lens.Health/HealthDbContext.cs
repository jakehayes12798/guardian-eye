using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace GuardianEye.Lens.Health;

public class HealthDbContext(DbContextOptions<HealthDbContext> options) : DbContext(options)
{
    public const string Schema = "health";

    public DbSet<Household> Households => Set<Household>();
    public DbSet<DataSubject> DataSubjects => Set<DataSubject>();
    public DbSet<SourceDocument> SourceDocuments => Set<SourceDocument>();
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<HealthConnection> HealthConnections => Set<HealthConnection>();
    public DbSet<HealthResource> Resources => Set<HealthResource>();
    public DbSet<IngestRun> IngestRuns => Set<IngestRun>();
    public DbSet<HealthChangeLogEntry> ChangeLog => Set<HealthChangeLogEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // core tables belong to CoreDbContext's migrations; mapped here only for references.
        CoreModel.Configure(b, excludeFromMigrations: true);

        b.Entity<Provider>(e =>
        {
            e.ToTable("provider", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(50);
            e.Property(x => x.DefaultSensitivity)
                .IsRequired()
                .HasMaxLength(20)
                .HasDefaultValue(Sensitivity.Standard);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.HasIndex(x => new { x.HouseholdId, x.Name }).IsUnique();
            e.HasOne<Household>()
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<HealthConnection>(e =>
        {
            e.ToTable("health_connection", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.FhirBase).IsRequired().HasMaxLength(500);
            e.Property(x => x.PatientFhirId).IsRequired().HasMaxLength(200);
            e.Property(x => x.RefreshTokenSecretId).IsRequired().HasMaxLength(100);
            e.Property(x => x.ClientSecretId).HasMaxLength(100);
            e.Property(x => x.ClientId).HasMaxLength(200);
            e.Property(x => x.TrustedAuthorizationHost).HasMaxLength(253);
            e.Property(x => x.Status)
                .IsRequired()
                .HasMaxLength(20)
                .HasDefaultValue(HealthConnection.Active);
            e.Property(x => x.LastError).HasMaxLength(1000);
            e.HasOne<Household>()
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Provider>()
                .WithMany()
                .HasForeignKey(x => x.ProviderId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SubjectId, x.ProviderId }).IsUnique();
        });

        b.Entity<HealthResource>(e =>
        {
            e.ToTable("resource", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.ResourceType).IsRequired().HasMaxLength(50);
            e.Property(x => x.FhirId).IsRequired().HasMaxLength(200);
            e.Property(x => x.Resource).IsRequired().HasColumnType("jsonb");
            e.Property(x => x.SourceKind).IsRequired().HasMaxLength(30).HasDefaultValue("provider");
            e.Property(x => x.SourceType).IsRequired().HasMaxLength(30).HasDefaultValue("document");
            e.Property(x => x.ClaimStatus).IsRequired().HasMaxLength(20).HasDefaultValue("current");
            e.Property(x => x.CodeSystem).HasMaxLength(300);
            e.Property(x => x.Code).HasMaxLength(100);
            e.Property(x => x.Display).HasMaxLength(500);
            e.Property(x => x.Sensitivity)
                .IsRequired()
                .HasMaxLength(20)
                .HasDefaultValue(Models.Sensitivity.Standard);
            e.Property(x => x.SourceRecordId).HasMaxLength(200);
            e.Property(x => x.ContentHash).IsRequired().HasMaxLength(64);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.ReporterId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.FactClaimId).IsUnique();
            e.HasIndex(x => new
            {
                x.SubjectId,
                x.SourceKind,
                x.AssertedAt,
            });
            e.Property(x => x.MappingVersion).IsRequired().HasMaxLength(50);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Provider>()
                .WithMany()
                .HasForeignKey(x => x.ProviderId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<SourceDocument>()
                .WithMany()
                .HasForeignKey(x => x.SourceDocumentId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<IngestRun>()
                .WithMany()
                .HasForeignKey(x => x.IngestRunId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SubjectId, x.ContentHash }).IsUnique();
            e.HasIndex(x => new
            {
                x.SubjectId,
                x.ResourceType,
                x.EffectiveAt,
            });
            e.HasIndex(x => new
            {
                x.SubjectId,
                x.ProviderId,
                x.FhirId,
                x.Version,
            });
        });

        b.Entity<IngestRun>(e =>
        {
            e.ToTable("ingest_run", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Outcome).IsRequired().HasMaxLength(20);
            e.Property(x => x.Warnings).IsRequired().HasColumnType("jsonb");
            e.Property(x => x.MapperVersion).IsRequired().HasMaxLength(50);
            e.Property(x => x.Actor).IsRequired().HasMaxLength(400);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SubjectId, x.StartedAt });
        });

        b.Entity<HealthChangeLogEntry>(e =>
        {
            e.ToTable("change_log", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.HouseholdId)
                .ValueGeneratedOnAdd()
                .HasDefaultValueSql("core.current_household_id()");
            e.Property(x => x.Action).IsRequired().HasMaxLength(20);
            e.Property(x => x.Kind).IsRequired().HasMaxLength(50);
            e.Property(x => x.Before).HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
            e.Property(x => x.Actor).IsRequired().HasMaxLength(400);
            e.Property(x => x.Origin).IsRequired().HasMaxLength(20);
            e.Property(x => x.RequestId).IsRequired().HasMaxLength(100);
            e.HasIndex(x => x.At);
        });
    }
}

public class HealthDesignTimeFactory : IDesignTimeDbContextFactory<HealthDbContext>
{
    public HealthDbContext CreateDbContext(string[] args)
    {
        var o = new DbContextOptionsBuilder<HealthDbContext>().UseGuardianEyePostgres(
            DatabaseConfig.DesignTimeConnectionString(),
            HealthDbContext.Schema
        );
        return new HealthDbContext(o.Options);
    }
}
