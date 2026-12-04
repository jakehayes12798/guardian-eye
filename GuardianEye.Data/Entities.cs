namespace GuardianEye.Data;

/// <summary>The ownership and administration boundary (ADR-0007, ADR-0010).</summary>
public class Household
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum DataSubjectKind { Person, Pet, Household }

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
