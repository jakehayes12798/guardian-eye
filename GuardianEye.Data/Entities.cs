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

/// <summary>A sourced assertion about one fact in any Lens. Claims are append-only; corrections create new rows.</summary>
public class FactClaim
{
    /// <summary>Gets or sets the unique claim identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the owning household identifier.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>Gets or sets the subject whose fact is asserted.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>Gets or sets the Lens that owns the fact.</summary>
    public string Lens { get; set; } = "";

    /// <summary>Gets or sets the stable key identifying the asserted fact.</summary>
    public string FactKey { get; set; } = "";

    /// <summary>Gets or sets the JSON value asserted by this claim.</summary>
    public string Value { get; set; } = "";

    /// <summary>Gets or sets whether the source is a portal, document, or user.</summary>
    public string SourceKind { get; set; } = "document";

    /// <summary>Gets or sets whether this is a fact, correction, or self-reported assertion.</summary>
    public string ClaimType { get; set; } = "fact";

    /// <summary>Gets or sets the claim lifecycle status, such as active or stopped.</summary>
    public string ClaimStatus { get; set; } = "active";

    /// <summary>Gets or sets the source identifier or description.</summary>
    public string Source { get; set; } = "";

    /// <summary>Gets or sets when the source asserted the value.</summary>
    public DateTimeOffset AssertedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets the person who entered or corrected the claim, when known.</summary>
    public Guid? ActorSubjectId { get; set; }

    /// <summary>Gets or sets the linked source document, when one exists.</summary>
    public Guid? SourceDocumentId { get; set; }

    /// <summary>Gets or sets whether this claim currently provides the effective value.</summary>
    public bool IsEffective { get; set; }

    /// <summary>Gets or sets the earlier claim this assertion supersedes.</summary>
    public Guid? SupersedesId { get; set; }
}

/// <summary>An unresolved disagreement between claims, retained until a household member resolves it.</summary>
public class FactConflict
{
    /// <summary>Gets or sets the unique conflict identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the household that owns the conflict.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>Gets or sets the subject whose claims disagree.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>Gets or sets the Lens that owns the fact.</summary>
    public string Lens { get; set; } = "";

    /// <summary>Gets or sets the key identifying the disagreeing fact.</summary>
    public string FactKey { get; set; } = "";

    /// <summary>Gets or sets the retained existing claim identifier.</summary>
    public Guid ExistingClaimId { get; set; }

    /// <summary>Gets or sets the newly received competing claim identifier.</summary>
    public Guid IncomingClaimId { get; set; }

    /// <summary>Gets or sets when the conflict was recorded.</summary>
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets when the conflict was resolved, or null while it is open.</summary>
    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>Gets or sets the recorded resolution decision.</summary>
    public string? Resolution { get; set; }

    /// <summary>Gets or sets the claim selected as effective after resolution.</summary>
    public Guid? ResolvedClaimId { get; set; }

    /// <summary>Gets or sets the person who resolved the conflict.</summary>
    public Guid? ResolvedBy { get; set; }
}
