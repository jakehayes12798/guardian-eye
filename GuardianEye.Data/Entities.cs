namespace GuardianEye.Data;

/// <summary>The ownership and administration boundary (ADR-0007, ADR-0010).</summary>
public class Household
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum DataSubjectKind
{
    Person,
    Pet,
    Household,
}

/// <summary>
/// The person, pet, or household a record belongs to (ADR-0007). Domain Lenses hang their own
/// detail tables off this row, e.g. <c>pets.pet</c> shares its primary key with a Pet-kind subject.
/// </summary>
public class DataSubject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Household? Household { get; set; }
    public DataSubjectKind Kind { get; set; }
    public string DisplayName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// An original source document (e.g. a vet PDF) retained on disk, with provenance (ADR-0009).
/// Deduplicated per household by content hash.
/// </summary>
public class SourceDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid? SubjectId { get; set; }
    public string Domain { get; set; } = "";
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }

    /// <summary>Path relative to the configured document-store root.</summary>
    public string StoragePath { get; set; } = "";
    public DateTimeOffset ImportedAt { get; set; } = DateTimeOffset.UtcNow;
    public string? Notes { get; set; }
}

/// <summary>Links a login (issuer-qualified subject, or "local" for the PC's own Lens) to a Person (ADR-0017).</summary>
public class PersonAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public string Login { get; set; } = "";
    public Guid PersonId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>An explicit guardian-to-child relationship; active when today is within StartsOn..EndsOn (ADR-0017).</summary>
public class Guardianship
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid GuardianId { get; set; }
    public Guid ChildId { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly? EndsOn { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A data subject lets another person see a domain. Revoked or expired grants have no effect (ADR-0017).</summary>
public class AccessGrant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid SubjectId { get; set; }
    public Guid GranteeId { get; set; }
    public string Domain { get; set; } = "";
    public bool IncludesSensitive { get; set; }
    public string Level { get; set; } = "read";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? RevokedBy { get; set; }
    public string? Note { get; set; }

    public bool IsActive(DateTimeOffset now) =>
        RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}

/// <summary>Append-only: one row per grant created or revoked.</summary>
public class GrantEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Guid GrantId { get; set; }
    public string Action { get; set; } = "";
    public Guid SubjectId { get; set; }
    public Guid GranteeId { get; set; }
    public string Domain { get; set; } = "";
    public bool IncludesSensitive { get; set; }
    public Guid? ActorPersonId { get; set; }
    public string Actor { get; set; } = "";
    public string Origin { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string? Note { get; set; }
}

/// <summary>Append-only: every read of a person's data by someone else, and every denial.</summary>
public class AccessLogEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The owning household, supplied by the scoped database session.</summary>
    public Guid HouseholdId { get; set; }

    public Guid? CallerPersonId { get; set; }
    public string Actor { get; set; } = "";
    public Guid? SubjectId { get; set; }
    public string Domain { get; set; } = "";
    public string Tool { get; set; } = "";
    public string Outcome { get; set; } = "";
    public int Count { get; set; }
    public string Origin { get; set; } = "";
    public string RequestId { get; set; } = "";
}
