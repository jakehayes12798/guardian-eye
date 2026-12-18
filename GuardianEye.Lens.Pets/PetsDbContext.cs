using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GuardianEye.Lens.Pets;

public class PetsDbContext(DbContextOptions<PetsDbContext> options) : DbContext(options)
{
    public const string Schema = "pets";

    public DbSet<Household> Households => Set<Household>();
    public DbSet<DataSubject> DataSubjects => Set<DataSubject>();
    public DbSet<SourceDocument> SourceDocuments => Set<SourceDocument>();
    public DbSet<Pet> Pets => Set<Pet>();
    public DbSet<Visit> Visits => Set<Visit>();
    public DbSet<Vaccination> Vaccinations => Set<Vaccination>();
    public DbSet<Medication> Medications => Set<Medication>();
    public DbSet<Condition> Conditions => Set<Condition>();
    public DbSet<Measurement> Measurements => Set<Measurement>();
    public DbSet<ChangeLogEntry> ChangeLog => Set<ChangeLogEntry>();
    public DbSet<ExtractionCandidate> ExtractionCandidates => Set<ExtractionCandidate>();
    internal DbSet<PetCareShare> CareShares => Set<PetCareShare>();

    /// <summary>The household's veterinary clinics and the addresses of their online pet portals.</summary>
    public DbSet<Clinic> Clinics => Set<Clinic>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // core tables are owned by CoreDbContext's migrations; mapped here only so we can reference them.
        CoreModel.Configure(b, excludeFromMigrations: true);

        b.Entity<Pet>(e =>
        {
            e.ToTable("pet", Schema);
            e.HasKey(x => x.SubjectId);
            e.HasOne(x => x.Subject)
                .WithOne()
                .HasForeignKey<Pet>(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Species).IsRequired().HasMaxLength(50);
            e.Property(x => x.SpeciesCode).HasMaxLength(50);
            e.Property(x => x.Breed).HasMaxLength(100);
            e.Property(x => x.BreedCode).HasMaxLength(50);
            e.Property(x => x.ReproductiveStatus).HasMaxLength(20);
            e.Property(x => x.Status).IsRequired().HasMaxLength(20).HasDefaultValue("Active");
            e.HasIndex(x => x.Status);
            e.Property(x => x.Sex).HasMaxLength(30);
            e.Property(x => x.Color).HasMaxLength(100);
            e.Property(x => x.Microchip).HasMaxLength(50);
        });

        b.Entity<PetAlias>(e =>
        {
            e.ToTable("pet_alias", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Alias).IsRequired().HasMaxLength(200);
            e.Property(x => x.AliasKey).HasComputedColumnSql("lower(\"Alias\")", stored: true);
            e.HasIndex(x => x.AliasKey).IsUnique();
            e.HasOne<Pet>()
                .WithMany(p => p.Aliases)
                .HasForeignKey(x => x.PetId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ChangeLogEntry>(e =>
        {
            e.ToTable("change_log", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.HouseholdId)
                .ValueGeneratedOnAdd()
                .HasDefaultValueSql("core.current_household_id()");
            e.Property(x => x.Action).IsRequired().HasMaxLength(20);
            e.Property(x => x.Kind).IsRequired().HasMaxLength(30);
            e.Property(x => x.Before).IsRequired().HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
            e.Property(x => x.Actor).IsRequired().HasMaxLength(300);
            e.Property(x => x.Origin).IsRequired().HasMaxLength(20);
            e.Property(x => x.RequestId).IsRequired().HasMaxLength(100);
            e.HasIndex(x => x.At);
        });

        b.Entity<PetCareShare>(e =>
        {
            e.ToTable("care_share", Schema, t =>
                t.HasCheckConstraint(
                    "CK_care_share_expiry",
                    "\"ExpiresAt\" > \"CreatedAt\" AND \"ExpiresAt\" <= \"CreatedAt\" + INTERVAL '168 hours'"
                )
            );
            e.HasKey(x => x.Id);
            e.Property(x => x.CredentialHash).HasMaxLength(64);
            e.HasIndex(x => x.CredentialHash).IsUnique();
            e.HasOne<Household>()
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.CreatedBy)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Clinic>(e =>
        {
            e.ToTable("clinic", Schema);
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.Property(x => x.NameKey).IsRequired().HasMaxLength(200);
            e.Property(x => x.PortalAddress).IsRequired().HasMaxLength(500);
            e.Property(x => x.PortalKind).HasMaxLength(50);
            e.HasIndex(x => new { x.HouseholdId, x.NameKey }).IsUnique();
            e.HasOne<Household>()
                .WithMany()
                .HasForeignKey(x => x.HouseholdId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ExtractionCandidate>(e =>
        {
            e.ToTable("extraction_candidate", Schema);
            e.HasKey(x => x.Id);
            e.HasOne<Pet>().WithMany().HasForeignKey(x => x.PetId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SourceDocument>()
                .WithMany()
                .HasForeignKey(x => x.SourceDocumentId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Kind).IsRequired().HasMaxLength(20);
            e.Property(x => x.CandidateKey).IsRequired().HasMaxLength(64);
            e.Property(x => x.Excerpt).IsRequired().HasMaxLength(600);
            e.Property(x => x.ProposedJson).IsRequired().HasColumnType("jsonb");
            e.Property(x => x.ReviewedJson).HasColumnType("jsonb");
            e.Property(x => x.FlagsJson).IsRequired().HasColumnType("jsonb");
            e.Property(x => x.Status).IsRequired().HasMaxLength(20);
            e.Property(x => x.DecidedBy).HasMaxLength(300);
            e.Property(x => x.DecisionNote).HasMaxLength(500);
            e.HasIndex(x => new
                {
                    x.SourceDocumentId,
                    x.PetId,
                    x.CandidateKey,
                })
                .IsUnique();
            e.HasIndex(x => new { x.PetId, x.Status });
            e.HasIndex(x => x.RecordId);
        });

        Child<Visit>(b, "visit", e =>
        {
            e.Property(x => x.Clinic).HasMaxLength(200);
            e.Property(x => x.Veterinarian).HasMaxLength(200);
            e.Property(x => x.Cost).HasPrecision(10, 2);
            e.HasIndex(x => new { x.PetId, x.Date });
        });
        Child<Vaccination>(b, "vaccination", e =>
        {
            e.Property(x => x.Vaccine).IsRequired().HasMaxLength(200);
            e.HasIndex(x => new { x.PetId, x.AdministeredOn });
            e.HasOne<Visit>()
                .WithMany()
                .HasForeignKey(x => x.VisitId)
                .OnDelete(DeleteBehavior.SetNull);
        });
        Child<Medication>(b, "medication", e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.HasIndex(x => new { x.PetId, x.NextDueOn });
        });
        Child<Condition>(b, "condition", e =>
        {
            e.Property(x => x.Name).IsRequired().HasMaxLength(200);
            e.Property(x => x.Status).IsRequired().HasMaxLength(20);
        });
        Child<Measurement>(b, "measurement", e =>
        {
            e.Property(x => x.Kind).IsRequired().HasMaxLength(100);
            e.Property(x => x.Value).HasPrecision(14, 4);
            e.Property(x => x.Unit).HasMaxLength(30);
            e.Property(x => x.Code).HasMaxLength(50);
            e.HasIndex(x => new
            {
                x.PetId,
                x.Kind,
                x.ObservedOn,
            });
            e.HasOne<Visit>()
                .WithMany()
                .HasForeignKey(x => x.VisitId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }

    private static void Child<T>(ModelBuilder b, string table, Action<EntityTypeBuilder<T>> more)
        where T : class
    {
        b.Entity<T>(e =>
        {
            e.ToTable(table, Schema);
            e.HasKey("Id");
            e.HasOne<Pet>().WithMany().HasForeignKey("PetId").OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SourceDocument>()
                .WithMany()
                .HasForeignKey("SourceDocumentId")
                .OnDelete(DeleteBehavior.SetNull);
            more(e);
        });
    }
}

public class PetsDesignTimeFactory : IDesignTimeDbContextFactory<PetsDbContext>
{
    public PetsDbContext CreateDbContext(string[] args)
    {
        var o = new DbContextOptionsBuilder<PetsDbContext>().UseGuardianEyePostgres(
            DatabaseConfig.DesignTimeConnectionString(),
            PetsDbContext.Schema
        );
        return new PetsDbContext(o.Options);
    }
}
