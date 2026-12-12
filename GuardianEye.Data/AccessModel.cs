using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Data;

/// <summary>Mapping for the ADR-0017 access-control tables in the shared <c>core</c> schema.</summary>
public static class AccessModel
{
    public static void Configure(ModelBuilder b, bool excludeFromMigrations)
    {
        void Table<T>(
            Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e,
            string name
        )
            where T : class =>
            e.ToTable(
                name,
                CoreModel.Schema,
                t =>
                {
                    if (excludeFromMigrations)
                        t.ExcludeFromMigrations();
                }
            );

        b.Entity<PersonAccount>(e =>
        {
            Table(e, "person_account");
            e.HasKey(x => x.Id);
            e.Property(x => x.Login).IsRequired().HasMaxLength(400);
            e.HasIndex(x => new { x.HouseholdId, x.Login }).IsUnique();
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.PersonId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Guardianship>(e =>
        {
            Table(e, "guardianship");
            e.HasKey(x => x.Id);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.GuardianId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.ChildId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ChildId);
        });

        b.Entity<AccessGrant>(e =>
        {
            Table(e, "access_grant");
            e.HasKey(x => x.Id);
            e.Property(x => x.Domain).IsRequired().HasMaxLength(50);
            e.Property(x => x.Level).IsRequired().HasMaxLength(20);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.SubjectId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<DataSubject>()
                .WithMany()
                .HasForeignKey(x => x.GranteeId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.GranteeId, x.Domain });
            e.HasIndex(x => x.SubjectId);
        });

        b.Entity<GrantEvent>(e =>
        {
            Table(e, "grant_event");
            e.HasKey(x => x.Id);
            e.Property(x => x.Action).IsRequired().HasMaxLength(20);
            e.Property(x => x.Domain).IsRequired().HasMaxLength(50);
            e.Property(x => x.Actor).IsRequired().HasMaxLength(400);
            e.Property(x => x.Origin).IsRequired().HasMaxLength(20);
            e.Property(x => x.RequestId).IsRequired().HasMaxLength(100);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.HasIndex(x => x.SubjectId);
        });

        b.Entity<AccessLogEntry>(e =>
        {
            Table(e, "access_log");
            e.HasKey(x => x.Id);
            e.Property(x => x.HouseholdId)
                .ValueGeneratedOnAdd()
                .HasDefaultValueSql("core.current_household_id()");
            e.Property(x => x.Actor).IsRequired().HasMaxLength(400);
            e.Property(x => x.Domain).IsRequired().HasMaxLength(50);
            e.Property(x => x.Tool).IsRequired().HasMaxLength(100);
            e.Property(x => x.Outcome).IsRequired().HasMaxLength(20);
            e.Property(x => x.Origin).IsRequired().HasMaxLength(20);
            e.Property(x => x.RequestId).IsRequired().HasMaxLength(100);
            e.HasIndex(x => new { x.SubjectId, x.At });
        });
    }
}
