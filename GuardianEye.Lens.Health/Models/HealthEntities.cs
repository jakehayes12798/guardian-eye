namespace GuardianEye.Lens.Health.Models;

public static class Sensitivity
{
    public const string Standard = "standard";
    public const string Sensitive = "sensitive";

    public static bool IsValid(string? s) => s is Standard or Sensitive;

    /// <summary>The more sensitive of two tiers, so a record is never silently downgraded.</summary>
    public static string Max(string a, string b) =>
        a == Sensitive || b == Sensitive ? Sensitive : Standard;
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

/// <summary>
/// A person's standing sign-in to one health system's patient portal, so their record can be refreshed without signing in
/// again. The refresh token itself is not stored here: it lives in Secrets Manager and this row holds only that secret's id.
/// </summary>
public class EpicConnection
{
    public const string Active = "active";
    public const string NeedsReconnect = "needs-reconnect";

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid SubjectId { get; set; }
    public Guid ProviderId { get; set; }
    public string FhirBase { get; set; } = "";
    public string PatientFhirId { get; set; } = "";
    public string RefreshTokenSecretId { get; set; } = "";

    /// <summary>The Secrets Manager id of this health system's client secret (Epic issues one per organization and environment). Null means the default one in configuration.</summary>
    public string? ClientSecretId { get; set; }

    /// <summary>The public OAuth client id used for this connection; null uses the configured default.</summary>
    public string? ClientId { get; set; }

    /// <summary>True when this connection uses a public PKCE client and must never send a client secret.</summary>
    public bool PublicClient { get; set; }

    /// <summary>An explicitly trusted OAuth host for servers whose SMART endpoints are hosted separately from FHIR.</summary>
    public string? TrustedAuthorizationHost { get; set; }
    public string Status { get; set; } = Active;
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastSyncedAt { get; set; }
    public string? LastError { get; set; }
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

    /// <summary>Provider or self_reported, for Health Lens interpretation.</summary>
    public string SourceKind { get; set; } = "provider";

    /// <summary>Portal, document or user, for shared provenance across Lenses.</summary>
    public string SourceType { get; set; } = "document";

    /// <summary>Person who made the assertion; distinct from <see cref="SubjectId"/> for guardian reports.</summary>
    public Guid? ReporterId { get; set; }

    /// <summary>When this source asserted the resource, independent of clinical effective time.</summary>
    public DateTimeOffset AssertedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Current or stopped; stopping creates a new version and keeps prior assertions.</summary>
    public string ClaimStatus { get; set; } = "current";

    /// <summary>Shared core claim row for this assertion.</summary>
    public Guid? FactClaimId { get; set; }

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

    /// <summary>The owning household, supplied by the scoped database session.</summary>
    public Guid HouseholdId { get; set; }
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
