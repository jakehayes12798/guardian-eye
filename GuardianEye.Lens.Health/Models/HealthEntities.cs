namespace GuardianEye.Lens.Health.Models;

public static class Sensitivity
{
    public const string Standard = "standard";
    public const string Sensitive = "sensitive";
    public static bool IsValid(string? s) => s is Standard or Sensitive;
    /// <summary>The more sensitive of two tiers, so a record is never silently downgraded.</summary>
    public static string Max(string a, string b) => a == Sensitive || b == Sensitive ? Sensitive : Standard;
}

/// <summary>An organization that produced records. Its default sensitivity applies to what it supplies.</summary>
public class Provider
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public string Name { get; set; } = "";
    public string? Kind { get; set; }
    public string DefaultSensitivity { get; set; } = Sensitivity.Standard;
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One FHIR R4 resource version with its provenance (ADR-0018).</summary>
public class HealthResource
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid SubjectId { get; set; }
    public string ResourceType { get; set; } = "";
    public string FhirId { get; set; } = "";
    public int Version { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    /// <summary>The resource exactly as the source sent it (jsonb).</summary>
    public string Resource { get; set; } = "{}";
    public DateTimeOffset? EffectiveAt { get; set; }
    public string? CodeSystem { get; set; }
    public string? Code { get; set; }
    public string? Display { get; set; }
    public string Sensitivity { get; set; } = Models.Sensitivity.Standard;
    public Guid? ProviderId { get; set; }
    public Guid? SourceDocumentId { get; set; }
    public Guid? IngestRunId { get; set; }
    public string? SourceRecordId { get; set; }
    public string ContentHash { get; set; } = "";
    public string MappingVersion { get; set; } = "";
    public DateTimeOffset IngestedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SupersededAt { get; set; }
}

public class IngestRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid SubjectId { get; set; }
    public Guid? ProviderId { get; set; }
    public Guid? SourceDocumentId { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    public string Outcome { get; set; } = "running";
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
    public int Unsupported { get; set; }
    /// <summary>JSON array of warning strings.</summary>
    public string Warnings { get; set; } = "[]";
    public string MapperVersion { get; set; } = "";
    public string Actor { get; set; } = "";
}

/// <summary>Append-only audit of health writes (a database trigger rejects update and delete).</summary>
public class HealthChangeLogEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Action { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid RecordId { get; set; }
    public Guid? SubjectId { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    public string Actor { get; set; } = "local";
    public string Origin { get; set; } = "local";
    public string RequestId { get; set; } = "";
}
