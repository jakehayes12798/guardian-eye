using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Serilog;

namespace GuardianEye.Lens.Health.Tools;

/// <summary>
/// Health tools. Every call resolves the caller to a person and applies the ADR-0017 rules in <see cref="AccessService"/>:
/// own records, a child's records (active guardian), or records another person has shared. Tool descriptions are
/// guidance for the assistant, not a security boundary.
/// </summary>
[McpServerToolType]
public partial class HealthTools(
    IDbContextFactory<HealthDbContext> dbFactory,
    IDbContextFactory<CoreDbContext> coreFactory,
    AccessService access,
    HealthImporter importer,
    ProviderDirectory directory,
    HealthSystemSignIn? healthSignIn = null,
    CareReminderService? reminders = null
)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static string Ser(object o) => JsonSerializer.Serialize(o, Json);

    private static bool Allowed(Reach reach, string sensitivity) =>
        reach == Reach.All || (reach == Reach.Standard && sensitivity == Sensitivity.Standard);

    private static void NormalizeSelfReportedResource(
        JsonObject node,
        string type,
        Guid subjectId,
        Guid reporterId,
        DateTimeOffset assertedAt,
        string fhirId
    )
    {
        node["id"] = fhirId;
        JsonObject meta;
        if (node["meta"] is JsonObject existingMeta)
            meta = existingMeta;
        else if (node["meta"] is null)
        {
            meta = new JsonObject();
            node["meta"] = meta;
        }
        else
            throw new ArgumentException(
                "FHIR resource meta must be a JSON object; correct the meta value and retry."
            );
        meta["lastUpdated"] = assertedAt.ToString("O");
        var patientRef = new JsonObject { ["reference"] = "Patient/" + subjectId.ToString("N") };
        if (type is "AllergyIntolerance" or "Immunization")
            node["patient"] = patientRef;
        else
            node["subject"] = patientRef;
        var actorRef = new JsonObject
        {
            ["reference"] =
                (reporterId == subjectId ? "Patient/" : "RelatedPerson/")
                + reporterId.ToString("N"),
        };
        switch (type)
        {
            case "MedicationStatement":
                node["informationSource"] = actorRef;
                node["dateAsserted"] = assertedAt.ToString("O");
                break;
            case "Condition":
                node["asserter"] = actorRef;
                node["recordedDate"] = assertedAt.ToString("O");
                node["verificationStatus"] ??= new JsonObject
                {
                    ["coding"] = new JsonArray(
                        new JsonObject
                        {
                            ["system"] =
                                "http://terminology.hl7.org/CodeSystem/condition-ver-status",
                            ["code"] = "unconfirmed",
                        }
                    ),
                };
                break;
            case "AllergyIntolerance":
                node["asserter"] = actorRef;
                node["recordedDate"] = assertedAt.ToString("O");
                node["verificationStatus"] ??= new JsonObject
                {
                    ["coding"] = new JsonArray(
                        new JsonObject
                        {
                            ["system"] =
                                "http://terminology.hl7.org/CodeSystem/allergyintolerance-verification",
                            ["code"] = "unconfirmed",
                        }
                    ),
                };
                break;
            case "Immunization":
                node["primarySource"] = false;
                node["reportOrigin"] = new JsonObject
                {
                    ["coding"] = new JsonArray(
                        new JsonObject
                        {
                            ["system"] =
                                "http://terminology.hl7.org/CodeSystem/immunization-origin",
                            ["code"] = "recall",
                        }
                    ),
                };
                break;
        }
    }

    private static string ClinicalDedupHash(string resourceJson)
    {
        return Convert
            .ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(FactClaims.NormalizeHealthValue(resourceJson))
                )
            )
            .ToLowerInvariant();
    }

    /// <summary>Adds a self-reported FHIR R4 health fact for the caller or their child.</summary>
    [McpServerTool(Name = "add_self_reported_health_fact")]
    [Description(
        "Adds a self-reported medication, condition, allergy or immunization as a FHIR R4 resource. Provide the fact as JSON and person as 'me' or the child's name. The server supplies reporter, subject and assertion time. Explain the proposed entry and ask the person to confirm before calling. A disagreement with another source is retained as a conflict."
    )]
    public Task<string> AddSelfReportedHealthFact(string resourceJson, string? person = null) =>
        ToolErrors.RunAsync("add_self_reported_health_fact", () =>
            SaveSelfReportAsync(resourceJson, person, null, "add")
        );

    /// <summary>Corrects a prior self-reported health fact by retaining a new version and its reporter.</summary>
    [McpServerTool(Name = "correct_self_reported_health_fact")]
    [Description(
        "Corrects a self-reported health record by id from get_health_record or search_health_records. Supply the replacement FHIR R4 JSON. The previous claim remains in history. Explain the replacement and ask the person to confirm before calling."
    )]
    public Task<string> CorrectSelfReportedHealthFact(
        string recordId,
        string resourceJson,
        string? person = null
    ) =>
        ToolErrors.RunAsync("correct_self_reported_health_fact", () =>
            SaveSelfReportAsync(resourceJson, person, recordId, "correct")
        );

    /// <summary>Stops a self-reported health fact without deleting its history.</summary>
    [McpServerTool(Name = "stop_self_reported_health_fact", Destructive = true)]
    [Description(
        "Stops a current self-reported health record by id from get_health_record or search_health_records. It remains in history with status stopped. State what will be stopped and ask the person to confirm before calling."
    )]
    public Task<string> StopSelfReportedHealthFact(string recordId) =>
        ToolErrors.RunAsync("stop_self_reported_health_fact", async () =>
        {
            if (!Guid.TryParse(recordId, out var id))
                throw new ArgumentException(
                    "recordId must be an id returned by get_health_record or search_health_records."
                );
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is not { } me)
                throw new UnauthorizedAccessException(
                    "This login is not linked to a person and cannot stop a health record."
                );
            await using var db = await dbFactory.CreateDbContextAsync();
            var previous = await db.Resources.FirstOrDefaultAsync(r =>
                r.Id == id
                && r.SourceKind == "self_reported"
                && r.IsCurrent
                && r.ClaimStatus == "current"
            )
                ?? throw new ToolException(
                    $"Current self-reported health record '{recordId}' was not found; use search_health_records and retry with its id."
                );
            await using var core = await coreFactory.CreateDbContextAsync();
            if (!await AccessService.CanManageAsync(core, me, previous.SubjectId))
            {
                await access.LogAsync(
                    caller,
                    previous.SubjectId,
                    "stop_self_reported_health_fact",
                    "denied",
                    0
                );
                throw new UnauthorizedAccessException(
                    "Only the person or an active guardian may stop that health record."
                );
            }
            if (previous.FactClaimId is not { } oldClaimId)
                throw new ToolException(
                    "This health record has no shared claim history yet; refresh the record and retry after it is imported with provenance."
                );
            var stoppedClaim = await FactClaims.StopSelfReportAsync(core, oldClaimId, me);
            var before = JsonSerializer.Serialize(
                new
                {
                    previous.ClaimStatus,
                    previous.FactClaimId,
                    previous.AssertedAt,
                }
            );
            previous.ClaimStatus = "stopped";
            previous.FactClaimId = stoppedClaim.Id;
            previous.AssertedAt = DateTimeOffset.UtcNow;
            previous.ReporterId = me;
            db.ChangeLog.Add(
                new HealthChangeLogEntry
                {
                    Action = "stop",
                    Kind = previous.ResourceType,
                    RecordId = previous.Id,
                    SubjectId = previous.SubjectId,
                    Before = before,
                    After = JsonSerializer.Serialize(
                        new
                        {
                            previous.Id,
                            previous.ClaimStatus,
                            previous.FactClaimId,
                            previous.AssertedAt,
                        }
                    ),
                    Actor = caller.Login,
                    Origin = AuditContext.Current.Origin,
                    RequestId = AuditContext.Current.RequestId,
                }
            );
            await db.SaveChangesAsync();
            await access.LogAsync(
                caller,
                previous.SubjectId,
                "stop_self_reported_health_fact",
                "allowed",
                1
            );
            return Ser(
                new
                {
                    recordId = previous.Id,
                    status = previous.ClaimStatus,
                    assertedAt = previous.AssertedAt,
                }
            );
        });

    private async Task<string> SaveSelfReportAsync(
        string resourceJson,
        string? person,
        string? correctRecordId,
        string action
    )
    {
        if (string.IsNullOrWhiteSpace(resourceJson) || resourceJson.Length > 100_000)
            throw new ArgumentException(
                "resourceJson must contain a FHIR R4 resource under 100,000 characters."
            );
        var caller = await access.GetCallerAsync();
        if (caller.PersonId is not { } me)
            throw new UnauthorizedAccessException(
                "This login is not linked to a person and cannot report a health fact."
            );
        await using var core = await coreFactory.CreateDbContextAsync();
        var subject = await PersonByName(core, person, me);
        if (!await AccessService.CanManageAsync(core, me, subject.Id))
        {
            await access.LogAsync(caller, subject.Id, "add_self_reported_health_fact", "denied", 0);
            throw new UnauthorizedAccessException(
                "Only the person or an active guardian may report that person's health fact."
            );
        }
        var now = DateTimeOffset.UtcNow;
        JsonObject node;
        try
        {
            node = JsonNode.Parse(resourceJson)?.AsObject()
                ?? throw new ArgumentException("resourceJson must be a FHIR R4 JSON object.");
        }
        catch (JsonException ex)
        {
            throw new ArgumentException(
                $"resourceJson is not valid JSON ({ex.Message}); provide a FHIR R4 resource as a JSON object.",
                nameof(resourceJson),
                ex
            );
        }
        var type = node["resourceType"]?.GetValue<string>();
        if (
            type
            is not ("MedicationStatement" or "Condition" or "AllergyIntolerance" or "Immunization")
        )
            throw new ArgumentException(
                "resourceJson resourceType must be MedicationStatement, Condition, AllergyIntolerance, or Immunization."
            );
        NormalizeSelfReportedResource(node, type!, subject.Id, me, now, "dedup");
        var dedupHash = ClinicalDedupHash(node.ToJsonString());
        await using var db = await dbFactory.CreateDbContextAsync();
        HealthResource? previous = null;
        if (action == "add")
        {
            var candidates = await db
                .Resources.Where(r =>
                    r.SubjectId == subject.Id
                    && r.ResourceType == type
                    && r.SourceKind == "self_reported"
                    && r.IsCurrent
                    && r.ClaimStatus == "current"
                )
                .ToListAsync();
            previous = candidates.FirstOrDefault(r => ClinicalDedupHash(r.Resource) == dedupHash);
            if (previous is { ClaimStatus: "current", IsCurrent: true })
                return Ser(
                    new
                    {
                        recordId = previous.Id,
                        duplicate = true,
                        sourceKind = previous.SourceKind,
                        assertedAt = previous.AssertedAt,
                    }
                );
        }
        if (correctRecordId is not null)
        {
            if (!Guid.TryParse(correctRecordId, out var priorId))
                throw new ArgumentException(
                    "recordId must be an id returned by a health record search."
                );
            previous = await db.Resources.FirstOrDefaultAsync(r =>
                r.Id == priorId
                && r.SubjectId == subject.Id
                && r.SourceKind == "self_reported"
                && r.IsCurrent
                && r.ClaimStatus == "current"
            )
                ?? throw new ToolException(
                    $"Current self-reported health record '{correctRecordId}' was not found for that person; search their records and retry."
                );
            if (previous.ResourceType != type)
                throw new ArgumentException(
                    $"Replacement resourceType '{type}' does not match existing record type '{previous.ResourceType}'; submit the matching FHIR R4 resource type."
                );
        }
        NormalizeSelfReportedResource(
            node,
            type!,
            subject.Id,
            me,
            now,
            previous?.FhirId ?? "sr-" + Guid.NewGuid().ToString("N")
        );
        var raw = node.ToJsonString();
        var validation = FhirR4.Validate(FhirR4.Parse(raw));
        if (!validation.Success)
            throw new ArgumentException(
                $"FHIR R4 validation rejected the {type} resource with {validation.Errors} errors; correct its required fields and retry."
            );
        if (
            action == "correct"
            && previous is not null
            && FactClaims.NormalizeHealthValue(previous.Resource)
                == FactClaims.NormalizeHealthValue(raw)
        )
            return Ser(
                new
                {
                    recordId = previous.Id,
                    type,
                    sourceKind = previous.SourceKind,
                    reporter = previous.ReporterId,
                    person = subject.DisplayName,
                    assertedAt = previous.AssertedAt,
                    status = previous.ClaimStatus,
                    duplicate = true,
                }
            );
        if (correctRecordId is not null)
        {
            previous!.IsCurrent = false;
            previous.SupersededAt = now;
        }
        var hash = Convert
            .ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(FactClaims.CanonicalizeHealthResourceJson(raw))
                )
            )
            .ToLowerInvariant();
        string? system;
        string? code;
        string? display;
        string sensitivity;
        using (var parsed = JsonDocument.Parse(raw))
        {
            (system, code, display) = FhirFields.Coding(parsed.RootElement, type!);
            sensitivity = FhirFields.ClassifySensitivity(
                type!,
                system,
                code,
                display,
                previous?.Sensitivity ?? Sensitivity.Standard
            );
        }
        DateTimeOffset? effectiveAt;
        using (var parsedResource = JsonDocument.Parse(raw))
            effectiveAt = FhirFields.Effective(parsedResource.RootElement, type!);
        var resource =
            previous is not null && action == "add"
                ? previous
                : new HealthResource
                {
                    HouseholdId = subject.HouseholdId,
                    SubjectId = subject.Id,
                    ResourceType = type!,
                    FhirId = node["id"]!.GetValue<string>(),
                    Version = (previous?.Version ?? 0) + 1,
                    Resource = raw,
                    EffectiveAt = effectiveAt,
                    CodeSystem = system,
                    Code = code,
                    Display = display,
                    Sensitivity = sensitivity,
                    SourceKind = "self_reported",
                    SourceType = "user",
                    ReporterId = me,
                    AssertedAt = now,
                    ClaimStatus = "current",
                    ContentHash = hash,
                    MappingVersion = "self-reported-fhir-r4-1",
                };
        var key =
            action == "correct" && previous?.FactClaimId is { } previousClaimId
                ? await core
                    .FactClaims.Where(c => c.Id == previousClaimId)
                    .Select(c => c.FactKey)
                    .SingleAsync()
                : string.Join(
                    '|',
                    type,
                    system ?? "",
                    code ?? display ?? "",
                    effectiveAt?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        ?? ""
                );
        var assertion = await FactClaims.AssertAsync(
            core,
            subject.HouseholdId,
            subject.Id,
            "health",
            key,
            FactClaims.NormalizeHealthValue(raw),
            "user",
            $"user:{me}:{resource.FhirId}",
            me,
            claimType: action == "correct" ? "correction" : "self_reported",
            assertedAt: now
        );
        resource.FactClaimId = assertion.Claim.Id;
        if (previous is not null && action == "add")
        {
            resource.Resource = raw;
            resource.EffectiveAt = effectiveAt;
            resource.CodeSystem = system;
            resource.Code = code;
            resource.Display = display;
            resource.Sensitivity = sensitivity;
            resource.ReporterId = me;
            resource.AssertedAt = now;
            resource.ClaimStatus = "current";
            resource.IsCurrent = true;
            resource.Version++;
            resource.SupersededAt = null;
        }
        else
            db.Resources.Add(resource);
        db.ChangeLog.Add(
            new HealthChangeLogEntry
            {
                Action = action,
                Kind = type!,
                RecordId = resource.Id,
                SubjectId = subject.Id,
                Before = previous?.Resource,
                After = raw,
                Actor = caller.Login,
                Origin = AuditContext.Current.Origin,
                RequestId = AuditContext.Current.RequestId,
            }
        );
        await db.SaveChangesAsync();
        return Ser(
            new
            {
                recordId = resource.Id,
                type,
                sourceKind = resource.SourceKind,
                reporter = me,
                person = subject.DisplayName,
                assertedAt = now,
                status = resource.ClaimStatus,
            }
        );
    }

    /// <summary>Lists unresolved health claim disagreements for a person the caller may access.</summary>
    [McpServerTool(Name = "get_conflicts", ReadOnly = true)]
    [Description(
        "Lists unresolved health fact disagreements, showing both claim values, their source kinds, sources and assertion times. person is a name or 'me'. Only records you may see are returned."
    )]
    public Task<string> GetConflicts(string? person = null) =>
        ToolErrors.RunAsync("get_conflicts", async () =>
        {
            var (subject, caller) = await access.ResolveAsync(person, "get_conflicts");
            await using var core = await coreFactory.CreateDbContextAsync();
            var rows = await core
                .FactConflicts.AsNoTracking()
                .Where(c => c.SubjectId == subject.Id && c.Lens == "health" && c.ResolvedAt == null)
                .OrderBy(c => c.OpenedAt)
                .ToListAsync();
            var ids = rows.SelectMany(c => new[] { c.ExistingClaimId, c.IncomingClaimId })
                .Distinct()
                .ToList();
            var claims = await core
                .FactClaims.AsNoTracking()
                .Where(c => ids.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id);
            await using var health = await dbFactory.CreateDbContextAsync();
            var healthRows = await health
                .Resources.AsNoTracking()
                .Where(r => r.SubjectId == subject.Id)
                .ToListAsync();
            var visibleClaimsFromHealth = healthRows
                .Where(r => r.FactClaimId != null && Allowed(subject.Reach, r.Sensitivity))
                .Select(r => r.FactClaimId!.Value)
                .ToHashSet();
            var visibleClaims = claims.Keys.Where(visibleClaimsFromHealth.Contains).ToHashSet();
            var visible = rows.Where(c =>
                    visibleClaims.Contains(c.ExistingClaimId)
                    && visibleClaims.Contains(c.IncomingClaimId)
                )
                .ToList();
            await access.LogReadAsync(caller, subject.Id, "get_conflicts", visible.Count);
            return Ser(
                visible.Select(c => new
                {
                    conflictId = c.Id,
                    fact = c.FactKey,
                    openedAt = c.OpenedAt,
                    claims = new[] { claims[c.ExistingClaimId], claims[c.IncomingClaimId] }.Select(
                        x => new
                        {
                            claimId = x.Id,
                            value = JsonSerializer.Deserialize<JsonElement>(x.Value),
                            sourceKind = x.SourceKind,
                            source = x.Source,
                            assertedAt = x.AssertedAt,
                            claimType = x.ClaimType,
                        }
                    ),
                })
            );
        });

    /// <summary>Resolves a health conflict by selecting one of its two retained claims.</summary>
    [McpServerTool(Name = "resolve_conflict", Destructive = true)]
    [Description(
        "Resolves an open health conflict by choosing one claimId returned by get_conflicts, or by supplying newValueJson as a FHIR R4 resource. Before calling, confirm the chosen value with the person. Only the person or an active guardian may resolve a child's health conflict."
    )]
    public Task<string> ResolveConflict(
        string conflictId,
        string? claimId = null,
        string? newValueJson = null
    ) => ToolErrors.RunAsync("resolve_conflict", async () =>
        {
            if (
                !Guid.TryParse(conflictId, out var conflictKey)
                || (newValueJson is null && !Guid.TryParse(claimId, out _))
                || (newValueJson is not null && claimId is not null)
            )
                throw new ArgumentException(
                    "Provide conflictId and either a claimId returned by get_conflicts or a newValueJson FHIR R4 resource."
                );
            Guid.TryParse(claimId, out var selectedKey);
            var actor = await access.GetCallerAsync();
            if (actor.PersonId is not { } me)
                throw new UnauthorizedAccessException(
                    "This login is not linked to a person, so it cannot resolve health conflicts."
                );
            await using var core = await coreFactory.CreateDbContextAsync();
            var conflict = await core
                .FactConflicts.AsNoTracking()
                .FirstOrDefaultAsync(c =>
                    c.Id == conflictKey && c.Lens == "health" && c.ResolvedAt == null
                )
                ?? throw new ToolException(
                    $"Open health conflict '{conflictId}' was not found; call get_conflicts and retry."
                );
            if (!await AccessService.CanManageAsync(core, me, conflict.SubjectId))
            {
                await access.LogAsync(actor, conflict.SubjectId, "resolve_conflict", "denied", 0);
                throw new UnauthorizedAccessException(
                    "Only the person or an active guardian may resolve that health conflict."
                );
            }
            await using var db = await dbFactory.CreateDbContextAsync();
            Guid resolvedClaimId;
            if (newValueJson is null)
            {
                await FactClaims.ResolveAsync(core, conflictKey, selectedKey, me);
                resolvedClaimId = selectedKey;
                var selectedResource = await db.Resources.FirstOrDefaultAsync(r =>
                    r.FactClaimId == selectedKey && r.SubjectId == conflict.SubjectId
                );
                if (selectedResource is not null)
                {
                    var sameResourceVersions = await db
                        .Resources.Where(r =>
                            r.SubjectId == selectedResource.SubjectId
                            && r.ResourceType == selectedResource.ResourceType
                            && r.FhirId == selectedResource.FhirId
                            && r.ProviderId == selectedResource.ProviderId
                            && r.IsCurrent
                        )
                        .ToListAsync();
                    foreach (var version in sameResourceVersions)
                    {
                        version.IsCurrent = false;
                        version.SupersededAt = DateTimeOffset.UtcNow;
                    }
                    selectedResource.IsCurrent = true;
                    selectedResource.SupersededAt = null;
                    await db.SaveChangesAsync();
                }
            }
            else
            {
                if (newValueJson.Length > 100_000)
                    throw new ArgumentException(
                        "newValueJson must be a FHIR R4 resource under 100,000 characters; shorten it and retry."
                    );
                JsonObject node;
                try
                {
                    node = JsonNode.Parse(newValueJson)?.AsObject()
                        ?? throw new ArgumentException(
                            "newValueJson must be a FHIR R4 JSON object."
                        );
                }
                catch (JsonException ex)
                {
                    throw new ArgumentException(
                        $"newValueJson is not valid JSON ({ex.Message}); provide a FHIR R4 resource object.",
                        nameof(newValueJson),
                        ex
                    );
                }
                var type = node["resourceType"]?.GetValue<string>();
                if (
                    type
                    is not (
                        "MedicationStatement"
                        or "Condition"
                        or "AllergyIntolerance"
                        or "Immunization"
                    )
                )
                    throw new ArgumentException(
                        "newValueJson resourceType must be MedicationStatement, Condition, AllergyIntolerance, or Immunization."
                    );
                var now = DateTimeOffset.UtcNow;
                var fhirId = "sr-" + Guid.NewGuid().ToString("N");
                NormalizeSelfReportedResource(node, type!, conflict.SubjectId, me, now, fhirId);
                var raw = node.ToJsonString();
                var validation = FhirR4.Validate(FhirR4.Parse(raw));
                if (!validation.Success)
                    throw new ArgumentException(
                        $"FHIR R4 validation rejected the {type} value with {validation.Errors} errors; correct its required fields and retry."
                    );
                var previous = await db.Resources.FirstOrDefaultAsync(r =>
                    r.FactClaimId == conflict.ExistingClaimId
                );
                if (previous is not null && previous.ResourceType != type)
                    throw new ArgumentException(
                        $"newValueJson resourceType '{type}' does not match the conflicting fact type '{previous.ResourceType}'."
                    );
                if (previous is not null)
                {
                    fhirId = previous.FhirId;
                    NormalizeSelfReportedResource(node, type!, conflict.SubjectId, me, now, fhirId);
                    raw = node.ToJsonString();
                }
                var selected = await FactClaims.ResolveWithCorrectionAsync(
                    core,
                    conflictKey,
                    FactClaims.NormalizeHealthValue(raw),
                    me
                );
                resolvedClaimId = selected.Id;
                if (previous is not null)
                {
                    previous.IsCurrent = false;
                    previous.SupersededAt = now;
                }
                (string? system, string? code, string? display) coding;
                DateTimeOffset? effective;
                using (var parsed = JsonDocument.Parse(raw))
                {
                    coding = FhirFields.Coding(parsed.RootElement, type!);
                    effective = FhirFields.Effective(parsed.RootElement, type!);
                }
                var hash = Convert
                    .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))
                    .ToLowerInvariant();
                var resource = new HealthResource
                {
                    HouseholdId = conflict.HouseholdId,
                    SubjectId = conflict.SubjectId,
                    ResourceType = type!,
                    FhirId = node["id"]!.GetValue<string>(),
                    Version = (previous?.Version ?? 0) + 1,
                    Resource = raw,
                    EffectiveAt = effective,
                    CodeSystem = coding.system,
                    Code = coding.code,
                    Display = coding.display,
                    Sensitivity = FhirFields.ClassifySensitivity(
                        type!,
                        coding.system,
                        coding.code,
                        coding.display,
                        previous?.Sensitivity ?? Sensitivity.Standard
                    ),
                    SourceKind = "self_reported",
                    SourceType = "user",
                    ReporterId = me,
                    AssertedAt = now,
                    ClaimStatus = "current",
                    FactClaimId = resolvedClaimId,
                    ContentHash = hash,
                    MappingVersion = "self-reported-fhir-r4-1",
                };
                db.Resources.Add(resource);
                db.ChangeLog.Add(
                    new HealthChangeLogEntry
                    {
                        Action = "resolve",
                        Kind = type!,
                        RecordId = resource.Id,
                        SubjectId = conflict.SubjectId,
                        Before = previous?.Resource,
                        After = raw,
                        Actor = actor.Login,
                        Origin = AuditContext.Current.Origin,
                        RequestId = AuditContext.Current.RequestId,
                    }
                );
            }
            db.ChangeLog.Add(
                new HealthChangeLogEntry
                {
                    Action = "resolve",
                    Kind = "fact_conflict",
                    RecordId = conflictKey,
                    SubjectId = conflict.SubjectId,
                    After = JsonSerializer.Serialize(new { selectedClaim = resolvedClaimId }),
                    Actor = actor.Login,
                    Origin = AuditContext.Current.Origin,
                    RequestId = AuditContext.Current.RequestId,
                }
            );
            await db.SaveChangesAsync();
            await access.LogAsync(actor, conflict.SubjectId, "resolve_conflict", "allowed", 1);
            return Ser(
                new
                {
                    resolved = conflictKey,
                    selectedClaim = resolvedClaimId,
                    resolvedAt = DateTimeOffset.UtcNow,
                }
            );
        });

    private static bool IsActiveSelfReportedFact(HealthResource resource)
    {
        using var document = JsonDocument.Parse(resource.Resource);
        var root = document.RootElement;
        if (
            resource.ResourceType is "MedicationStatement" or "MedicationRequest"
            && root.TryGetProperty("status", out var status)
        )
            return status.GetString() == "active";
        if (resource.ResourceType is "Condition" or "AllergyIntolerance")
        {
            if (
                root.TryGetProperty("verificationStatus", out var verification)
                && verification.TryGetProperty("coding", out var verificationCoding)
                && verificationCoding
                    .EnumerateArray()
                    .Any(c =>
                        c.TryGetProperty("code", out var code)
                        && code.GetString() is "entered-in-error" or "refuted"
                    )
            )
                return false;
            return root.TryGetProperty("clinicalStatus", out var clinicalStatus)
                && clinicalStatus.TryGetProperty("coding", out var coding)
                && coding
                    .EnumerateArray()
                    .Any(c =>
                        c.TryGetProperty("code", out var code)
                        && code.GetString() is "active" or "recurrence" or "relapse"
                    );
        }
        return true;
    }

    private static DateTimeOffset? ParseDate(string? s) =>
        string.IsNullOrWhiteSpace(s)
            ? null
            : FhirFields.ParseFhirDate(s)
                ?? throw new ArgumentException($"'{s}' is not a date. Use yyyy-MM-dd.");

    [
        McpServerTool(Name = "list_health_people", ReadOnly = true),
        Description(
            "Use this to find out whose health records the signed-in person may see: themself, their children, and anyone who has shared with them. Say 'me' in other health tools for the signed-in person."
        )
    ]
    public Task<string> ListHealthPeople() => ToolErrors.RunAsync("list_health_people", async () =>
        {
            var caller = await access.GetCallerAsync();
            var people = await access.SubjectsAsync(caller);
            return Ser(
                new
                {
                    signedInAs = caller.Name,
                    linkedToPerson = caller.PersonId is not null,
                    people = people.Select(p => new
                    {
                        name = p.Name,
                        relationship = p.Relationship,
                        includesSensitive = p.Reach == Reach.All,
                    }),
                }
            );
        });

    [
        McpServerTool(Name = "list_health_providers", ReadOnly = true),
        Description(
            "Use this to find out which health systems the household has records from (for example 'which health systems do I have?') and which records refresh on their own: for each connected person and system it gives the status, when it last synced, whether it needs a new sign-in, and any last error with a next step. Each provider has an id that start_health_connection and import_health_file accept in place of its name. Connected providers come first. Machine-made test entries are hidden unless includeTestEntries is true; hiddenTestEntries says how many were left out. Narrow the list with nameContains (ignores case, spacing and punctuation), kind and connectedOnly; page with limit (default 50, at most 200) and offset, and providerTotal says how many match. Report errors and next steps in plain words. When a system needs a new sign-in, or a person has none yet, offer start_health_connection: it returns a link the person opens on any device to sign in to their own patient portal. Only people and systems the signed-in person may see are listed. Never guess; say when nothing is connected."
        )
    ]
    public Task<string> ListHealthProviders(
        string? nameContains = null,
        string? kind = null,
        bool connectedOnly = false,
        bool includeTestEntries = false,
        int limit = ProviderQuery.DefaultLimit,
        int offset = 0
    ) =>
        ToolErrors.RunAsync("list_health_providers", async () =>
            Ser(
                await directory.ListAsync(
                    new ProviderQuery(
                        nameContains,
                        kind,
                        connectedOnly,
                        includeTestEntries,
                        limit,
                        offset
                    )
                )
            )
        );

    /// <summary>Searches accessible health records with filters applied before the result limit.</summary>
    [
        McpServerTool(Name = "search_health_records", ReadOnly = true),
        Description(
            "Use this for any question about a person's health: conditions, medications, allergies, immunizations, lab results and vitals, visits, procedures. person is a name or 'me' (default). Filters: resourceType (Observation, Condition, MedicationRequest, MedicationStatement, Immunization, AllergyIntolerance, Encounter, Procedure, DiagnosticReport, DocumentReference), text matches the name or code, from and to are yyyy-MM-dd. This returns everything ever recorded, including stopped medications and resolved conditions: for what a person has now, use get_current_health_list instead. Returns compact rows; call get_health_record for full detail. Only records the signed-in person is allowed to see are returned. Never guess values that are not in the results, and never read someone's records unless they asked about that person."
        )
    ]
    public Task<string> SearchHealthRecords(
        string? person = null,
        string? resourceType = null,
        string? text = null,
        [Description("yyyy-MM-dd")] string? from = null,
        [Description("yyyy-MM-dd")] string? to = null,
        int limit = 30,
        [Description("Include standalone FHIR Provenance records. Set false for clinical recents.")]
            bool includeProvenance = true
    ) => ToolErrors.RunAsync("search_health_records", async () =>
        {
            var (subject, caller) = await access.ResolveAsync(person, "search_health_records");
            var f = ParseDate(from);
            var t = ParseDate(to);
            await using var db = await dbFactory.CreateDbContextAsync();
            var q = db
                .Resources.AsNoTracking()
                .Where(r => r.SubjectId == subject.Id && r.ResourceType != "List");
            if (subject.Reach == Reach.Standard)
                q = q.Where(r => r.Sensitivity == Sensitivity.Standard);
            if (!includeProvenance)
                q = q.Where(r => r.ResourceType != "Provenance");
            if (!string.IsNullOrWhiteSpace(resourceType))
                q = q.Where(r => r.ResourceType == resourceType.Trim());
            if (!string.IsNullOrWhiteSpace(text))
            {
                var pattern =
                    "%"
                    + text.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")
                    + "%";
                q = q.Where(r =>
                    EF.Functions.ILike(r.Display ?? "", pattern) || r.Code == text.Trim()
                );
            }
            if (f is not null)
                q = q.Where(r => r.EffectiveAt >= f);
            if (t is not null)
                q = q.Where(r => r.EffectiveAt <= t);
            var rows = await q.OrderByDescending(r => r.EffectiveAt)
                .Take(Math.Clamp(limit, 1, 100))
                .ToListAsync();
            var providers = await db
                .Providers.AsNoTracking()
                .ToDictionaryAsync(p => p.Id, p => p.Name);
            await access.LogReadAsync(caller, subject.Id, "search_health_records", rows.Count);
            return Ser(
                new
                {
                    person = subject.Name,
                    count = rows.Count,
                    records = rows.Select(r => new
                    {
                        id = r.Id,
                        type = r.ResourceType,
                        date = r.EffectiveAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        display = r.Display,
                        code = r.Code,
                        codeSystem = r.CodeSystem,
                        sensitivity = r.Sensitivity,
                        provider = r.ProviderId is { } p ? providers.GetValueOrDefault(p) : null,
                        sourceKind = r.SourceKind,
                        sourceType = r.SourceType,
                        reporter = r.ReporterId,
                        assertedAt = r.AssertedAt,
                        status = r.ClaimStatus,
                    }),
                }
            );
        });

    [
        McpServerTool(Name = "get_health_record", ReadOnly = true),
        Description(
            "Returns one health record in full (the FHIR resource as the source sent it, plus where it came from) by id from search_health_records."
        )
    ]
    public Task<string> GetHealthRecord(string id) =>
        ToolErrors.RunAsync("get_health_record", async () =>
        {
            if (!Guid.TryParse(id, out var rid))
                throw new ArgumentException("id must be a record id from search_health_records.");
            var caller = await access.GetCallerAsync();
            await using var db = await dbFactory.CreateDbContextAsync();
            var r = await db.Resources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == rid);
            Reach reach = Reach.None;
            if (r is not null && caller.PersonId is { } me)
            {
                await using var core = await coreFactory.CreateDbContextAsync();
                reach = await AccessService.ReachAsync(core, me, r.SubjectId);
            }
            if (r is null || !Allowed(reach, r.Sensitivity))
            {
                await access.LogAsync(caller, r?.SubjectId, "get_health_record", "denied", 0);
                throw new ToolException(
                    "No health record with that id exists that you may see. Use search_health_records to find a current record id and retry."
                );
            }
            await access.LogReadAsync(caller, r.SubjectId, "get_health_record", 1);
            var provider = r.ProviderId is { } p
                ? await db
                    .Providers.AsNoTracking()
                    .Where(x => x.Id == p)
                    .Select(x => x.Name)
                    .FirstOrDefaultAsync()
                : null;
            using var doc = JsonDocument.Parse(r.Resource);
            return Ser(
                new
                {
                    id = r.Id,
                    type = r.ResourceType,
                    version = r.Version,
                    sensitivity = r.Sensitivity,
                    provider,
                    sourceKind = r.SourceKind,
                    sourceType = r.SourceType,
                    reporter = r.ReporterId,
                    assertedAt = r.AssertedAt,
                    status = r.ClaimStatus,
                    sourceDocumentId = r.SourceDocumentId,
                    importedAt = r.IngestedAt,
                    mapping = r.MappingVersion,
                    resource = doc.RootElement,
                }
            );
        });

    [
        McpServerTool(Name = "list_health_documents", ReadOnly = true),
        Description(
            "Lists imported health document records (FHIR DocumentReference entries, such as clinical PDFs and health-system exports) for a person the signed-in person may see. This is the Health Lens view of person-linked clinical documents; use list_documents for source documents attached to pet records. person is the person's name or 'me'. The caller must have access to that person's health records, and ordinary sharing hides sensitive entries."
        )
    ]
    public Task<string> ListHealthDocuments(string? person = null) =>
        ToolErrors.RunAsync("list_health_documents", async () =>
        {
            var (subject, caller) = await access.ResolveAsync(person, "list_health_documents");
            await using var db = await dbFactory.CreateDbContextAsync();
            var q = db
                .Resources.AsNoTracking()
                .Where(r =>
                    r.SubjectId == subject.Id
                    && r.IsCurrent
                    && r.ResourceType == "DocumentReference"
                );
            if (subject.Reach == Reach.Standard)
                q = q.Where(r => r.Sensitivity == Sensitivity.Standard);
            var rows = await q.OrderByDescending(r => r.IngestedAt).Take(100).ToListAsync();
            var providers = await db
                .Providers.AsNoTracking()
                .ToDictionaryAsync(p => p.Id, p => p.Name);
            await access.LogReadAsync(caller, subject.Id, "list_health_documents", rows.Count);
            return Ser(
                new
                {
                    person = subject.Name,
                    documents = rows.Select(r => new
                    {
                        id = r.Id,
                        name = r.Display,
                        importedAt = r.IngestedAt,
                        provider = r.ProviderId is { } p ? providers.GetValueOrDefault(p) : null,
                        sensitivity = r.Sensitivity,
                    }),
                }
            );
        });

    [
        McpServerTool(Name = "get_current_health_list", ReadOnly = true),
        Description(
            "Use this for what a person has NOW, as opposed to ever: kind is 'medications', 'problems' (conditions) or 'allergies'. It returns the list from each provider's most recent document, with the date that list was current. search_health_records returns everything ever recorded, including stopped medications and resolved conditions, so use this tool, not search, to answer 'what am I on?' or 'what are my current conditions?'. Report the as-of date, because a list is only as current as the last import. Only records the signed-in person may see are returned."
        )
    ]
    public Task<string> GetCurrentHealthList(string kind, string? person = null) =>
        ToolErrors.RunAsync("get_current_health_list", async () =>
        {
            // Medication lists from documents point at MedicationStatement records; lists built from a live feed point at MedicationRequest.
            var (types, loinc) = kind.Trim().ToLowerInvariant() switch
            {
                "medications" or "medication" => (
                    new[] { "MedicationStatement", "MedicationRequest" },
                    "10160-0"
                ),
                "vaccinations" or "immunizations" => (new[] { "Immunization" }, "11369-6"),
                "problems" or "conditions" => (new[] { "Condition" }, "11450-4"),
                "allergies" => (new[] { "AllergyIntolerance" }, "48765-2"),
                _ => throw new ArgumentException(
                    "kind must be medications, problems or allergies."
                ),
            };
            var (subject, caller) = await access.ResolveAsync(person, "get_current_health_list");
            await using var db = await dbFactory.CreateDbContextAsync();
            var lists = await db
                .Resources.AsNoTracking()
                .Where(r =>
                    r.SubjectId == subject.Id
                    && r.IsCurrent
                    && r.ResourceType == "List"
                    && r.Code == loinc
                    && r.EffectiveAt != null
                )
                .ToListAsync();
            var providers = await db
                .Providers.AsNoTracking()
                .ToDictionaryAsync(p => p.Id, p => p.Name);
            await using var core = await coreFactory.CreateDbContextAsync();
            var effectiveClaims = await core
                .FactClaims.AsNoTracking()
                .Where(c =>
                    c.SubjectId == subject.Id
                    && c.Lens == "health"
                    && c.IsEffective
                    && c.ClaimStatus == "active"
                )
                .ToListAsync();
            var effectiveClaimIds = effectiveClaims.Select(c => c.Id).ToList();
            var effectiveResources = await db
                .Resources.AsNoTracking()
                .Where(r =>
                    r.SubjectId == subject.Id
                    && r.IsCurrent
                    && r.ClaimStatus == "current"
                    && r.FactClaimId != null
                    && effectiveClaimIds.Contains(r.FactClaimId.Value)
                    && types.Contains(r.ResourceType)
                )
                .ToListAsync();
            var results = new List<object>();
            foreach (var byProvider in lists.GroupBy(l => l.ProviderId))
            {
                var asOf = byProvider.Max(l => l.EffectiveAt);
                var ids = new HashSet<string>();
                foreach (var l in byProvider.Where(l => l.EffectiveAt == asOf))
                {
                    using var doc = JsonDocument.Parse(l.Resource);
                    if (!doc.RootElement.TryGetProperty("entry", out var entries))
                        continue;
                    foreach (var e in entries.EnumerateArray())
                        if (
                            e.TryGetProperty("item", out var item)
                            && item.TryGetProperty("reference", out var rf)
                            && rf.GetString() is { } s
                            && types.FirstOrDefault(t => s.StartsWith(t + "/")) is { } t
                        )
                            ids.Add(s[(t.Length + 1)..]);
                }
                var rows = await db
                    .Resources.AsNoTracking()
                    .Where(r =>
                        r.SubjectId == subject.Id
                        && r.ProviderId == byProvider.Key
                        && r.IsCurrent
                        && r.ClaimStatus == "current"
                        && r.FactClaimId != null
                        && types.Contains(r.ResourceType)
                        && ids.Contains(r.FhirId)
                    )
                    .ToListAsync();
                var resourceClaimIds = rows.Select(r => r.FactClaimId!.Value).Distinct().ToList();
                var resourceClaims = await core
                    .FactClaims.AsNoTracking()
                    .Where(c => resourceClaimIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id);
                var supportedRows = new List<(HealthResource Resource, string Sensitivity)>();
                foreach (var row in rows)
                {
                    if (!resourceClaims.TryGetValue(row.FactClaimId!.Value, out var resourceClaim))
                        continue;
                    var agreeingClaimIds = effectiveClaims
                        .Where(c =>
                            c.FactKey == resourceClaim.FactKey
                            && FactClaims.ValuesEquivalent("health", c.Value, resourceClaim.Value)
                        )
                        .Select(c => c.Id)
                        .ToHashSet();
                    var agreeingResources = effectiveResources.Where(r =>
                        r.FactClaimId is { } claimId && agreeingClaimIds.Contains(claimId)
                    );
                    var sensitivity = row.Sensitivity;
                    var foundEffectiveResource = false;
                    foreach (var agreeingResource in agreeingResources)
                    {
                        foundEffectiveResource = true;
                        sensitivity = Sensitivity.Max(sensitivity, agreeingResource.Sensitivity);
                    }
                    if (foundEffectiveResource)
                        supportedRows.Add((row, sensitivity));
                }
                var visible = supportedRows
                    .Where(r => Allowed(subject.Reach, r.Sensitivity))
                    .OrderBy(r => r.Resource.Display)
                    .ToList();
                results.Add(
                    new
                    {
                        provider = byProvider.Key is { } p ? providers.GetValueOrDefault(p) : null,
                        asOf = asOf?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        count = visible.Count,
                        withheldAsSensitive = supportedRows.Count - visible.Count,
                        items = visible.Select(x => new
                        {
                            id = x.Resource.Id,
                            display = x.Resource.Display,
                            code = x.Resource.Code,
                            since = x.Resource.EffectiveAt?.ToString(
                                "yyyy-MM-dd",
                                CultureInfo.InvariantCulture
                            ),
                            sensitivity = x.Sensitivity,
                        }),
                    }
                );
            }
            var selfReports = await db
                .Resources.AsNoTracking()
                .Where(r =>
                    r.SubjectId == subject.Id
                    && r.IsCurrent
                    && r.SourceKind == "self_reported"
                    && r.ClaimStatus == "current"
                    && r.FactClaimId != null
                    && effectiveClaimIds.Contains(r.FactClaimId.Value)
                    && types.Contains(r.ResourceType)
                )
                .OrderBy(r => r.Display)
                .ToListAsync();
            selfReports = selfReports.Where(IsActiveSelfReportedFact).ToList();
            if (selfReports.Count > 0)
            {
                var reporters = await core
                    .DataSubjects.AsNoTracking()
                    .Where(s => selfReports.Select(r => r.ReporterId).Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, s => s.DisplayName);
                results.Add(
                    new
                    {
                        provider = (string?)null,
                        source = "self-reported",
                        assertedAt = selfReports.Max(r => r.AssertedAt),
                        count = selfReports.Count,
                        withheldAsSensitive = selfReports.Count(r =>
                            !Allowed(subject.Reach, r.Sensitivity)
                        ),
                        items = selfReports
                            .Where(r => Allowed(subject.Reach, r.Sensitivity))
                            .Select(r => new
                            {
                                id = r.Id,
                                display = r.Display,
                                code = r.Code,
                                since = r.EffectiveAt?.ToString(
                                    "yyyy-MM-dd",
                                    CultureInfo.InvariantCulture
                                ),
                                source = "self-reported",
                                reporter = r.ReporterId is { } reporter
                                    ? reporters.GetValueOrDefault(reporter)
                                    : null,
                                assertedAt = r.AssertedAt,
                            }),
                    }
                );
            }
            await access.LogReadAsync(caller, subject.Id, "get_current_health_list", results.Count);
            return Ser(
                new
                {
                    person = subject.Name,
                    kind = types[0],
                    note = results.Count == 0
                        ? "No current list or self-reported facts are recorded for this person."
                        : "Provider lists are from their latest imported document. Self-reported facts are listed separately with who reported them and when.",
                    sources = results,
                }
            );
        });

    [
        McpServerTool(Name = "list_health_shares", ReadOnly = true),
        Description(
            "Shows who the signed-in person shares their health records with, who shares with them, and any guardian relationships, with each share's id so it can be revoked."
        )
    ]
    public Task<string> ListHealthShares() => ToolErrors.RunAsync("list_health_shares", async () =>
        {
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is not { } me)
                throw new UnauthorizedAccessException("This login is not linked to a person.");
            await using var core = await coreFactory.CreateDbContextAsync();
            var now = DateTimeOffset.UtcNow;
            var names = await core
                .DataSubjects.AsNoTracking()
                .ToDictionaryAsync(s => s.Id, s => s.DisplayName);
            var children = await AccessService
                .ActiveGuardianships(core)
                .Where(g => g.GuardianId == me)
                .Select(g => g.ChildId)
                .ToListAsync();
            var mine = children.Append(me).ToList();
            var grants = (
                await core
                    .AccessGrants.AsNoTracking()
                    .Where(g =>
                        g.Domain == AccessService.Domain
                        && g.RevokedAt == null
                        && (mine.Contains(g.SubjectId) || g.GranteeId == me)
                    )
                    .ToListAsync()
            )
                .Where(g => g.IsActive(now))
                .ToList();
            var guardianships = await AccessService
                .ActiveGuardianships(core)
                .Where(g => g.GuardianId == me || g.ChildId == me)
                .ToListAsync();
            return Ser(
                new
                {
                    sharedByYouOrYourChildren = grants
                        .Where(g => mine.Contains(g.SubjectId))
                        .Select(g => new
                        {
                            shareId = g.Id,
                            records = names[g.SubjectId],
                            with = names[g.GranteeId],
                            includesSensitive = g.IncludesSensitive,
                            expires = g.ExpiresAt,
                            since = g.CreatedAt,
                        }),
                    sharedWithYou = grants
                        .Where(g => g.GranteeId == me)
                        .Select(g => new
                        {
                            shareId = g.Id,
                            records = names[g.SubjectId],
                            includesSensitive = g.IncludesSensitive,
                            expires = g.ExpiresAt,
                        }),
                    guardianships = guardianships.Select(g => new
                    {
                        guardian = names[g.GuardianId],
                        child = names[g.ChildId],
                        active = true,
                    }),
                }
            );
        });

    [
        McpServerTool(Name = "revoke_health_share", Destructive = true),
        Description(
            "Withdraws a share by id (from list_health_shares). The person whose records they are, their guardian, or the person receiving the share can do this. It takes effect immediately and is logged. Confirm with the user first."
        )
    ]
    public Task<string> RevokeHealthShare(string shareId) =>
        ToolErrors.RunAsync("revoke_health_share", async () =>
        {
            if (!Guid.TryParse(shareId, out var gid))
                throw new ArgumentException("shareId must be an id from list_health_shares.");
            var caller = await access.GetCallerAsync();
            var g = await access.RevokeGrantAsync(caller, gid);
            return Ser(new { revoked = g.Id, at = g.RevokedAt });
        });

    [
        McpServerTool(Name = "get_health_access_log", ReadOnly = true),
        Description(
            "Shows who has looked at the signed-in person's health records (and their children's), including refused attempts, newest first."
        )
    ]
    public Task<string> GetHealthAccessLog(int limit = 25) =>
        ToolErrors.RunAsync("get_health_access_log", async () =>
        {
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is not { } me)
                throw new UnauthorizedAccessException("This login is not linked to a person.");
            await using var core = await coreFactory.CreateDbContextAsync();
            var children = await AccessService
                .ActiveGuardianships(core)
                .Where(g => g.GuardianId == me)
                .Select(g => g.ChildId)
                .ToListAsync();
            var mine = children.Append(me).Cast<Guid?>().ToList();
            var names = await core
                .DataSubjects.AsNoTracking()
                .ToDictionaryAsync(s => s.Id, s => s.DisplayName);
            var rows = await core
                .AccessLog.AsNoTracking()
                .Where(l => l.Domain == AccessService.Domain && mine.Contains(l.SubjectId))
                .OrderByDescending(l => l.At)
                .Take(Math.Clamp(limit, 1, 200))
                .ToListAsync();
            return Ser(
                rows.Select(l => new
                {
                    at = l.At,
                    records = l.SubjectId is { } s ? names.GetValueOrDefault(s) : null,
                    viewedBy = l.CallerPersonId is { } c ? names.GetValueOrDefault(c) : l.Actor,
                    tool = l.Tool,
                    outcome = l.Outcome,
                    count = l.Count,
                    origin = l.Origin,
                })
            );
        });

    private const string HealthSystemsNotSetUp =
        "Connecting a health record from chat is not set up. Next step: the household administrator must, in GuardianEye:HealthSystems, configure TokenProjectId, an HTTPS RedirectUri and at least one definition under Systems, and set ClientId or ClientIdSecretId on the definition or as a shared default. See 'Opt in to a health system' in docs/operations.md.";

    /// <summary>Lists configured health systems and the slugs accepted by the connection tool.</summary>
    [
        McpServerTool(Name = "list_connectable_health_systems", ReadOnly = true),
        Description(
            "Use this before start_health_connection, and to answer 'which health systems can I connect?'. It lists the patient-portal health systems (including Epic and Oracle Health) this server is set up to connect, each with its slug, display name and FHIR R4 address. Pass the listed slug to start_health_connection: only a listed system can be connected. If a system the person wants is not listed, say so; the household administrator has to add it."
        )
    ]
    public Task<string> ListConnectableHealthSystems() =>
        ToolErrors.RunAsync("list_connectable_health_systems", () =>
        {
            var web = healthSignIn is { IsConfigured: true }
                ? healthSignIn
                : throw new McpException(HealthSystemsNotSetUp);
            return Task.FromResult(
                Ser(
                    web.ConnectableSystems()
                        .Select(s => new
                        {
                            slug = s.Slug,
                            name = s.Name,
                            fhirBase = s.FhirBase,
                        })
                )
            );
        });

    /// <summary>Starts an authorized portal sign-in and returns a one-use link.</summary>
    /// <param name="provider">The name of the provider record to associate with the connection.</param>
    /// <param name="systemSlug">The configured health system slug returned by discovery.</param>
    /// <param name="person">The person whose record to connect, or the signed-in person when omitted.</param>
    [
        McpServerTool(Name = "start_health_connection"),
        Description(
            "Use this to connect a person's patient-portal health record so it refreshes on its own. person is a name or 'me'; provider is a provider already known to GuardianEye, given by its exact name or its id from list_health_providers (a near-miss name is not guessed: the error lists close matches to confirm with the person); systemSlug is that system's slug, taken from list_connectable_health_systems (it must be one the server is set up for; its display name also works). Only the person themself, or a guardian of a child, can connect. It returns a sign-in link and nothing secret: give the link to the person, who opens it on any device and signs in to their own portal, then sees a confirmation page. The link works once and expires in about 10 minutes. You never see a password, code or token. Afterwards list_health_providers shows the connection."
        )
    ]
    public Task<string> StartHealthConnection(
        string provider,
        string systemSlug,
        string? person = null
    ) => ToolErrors.RunAsync("start_health_connection", async () =>
        {
            var web = healthSignIn is { IsConfigured: true }
                ? healthSignIn
                : throw new ToolException(HealthSystemsNotSetUp);
            var started = await web.StartAsync(person, provider, systemSlug);
            return Ser(
                new
                {
                    person = started.Person,
                    provider = started.Provider,
                    signInLink = started.Url,
                    expires = started.ExpiresAt,
                    next = "Give the person this link. They open it, sign in with their own patient portal login and approve access; a page then says they can close the tab. The link works once.",
                }
            );
        });

    // --== Local-only tools: not on the gateway allow-list ==-- //

    [
        McpServerTool(Name = "share_health_data"),
        Description(
            "LOCAL ONLY. Lets another person see a person's health records. Only that person or their guardian can share. Standard records only unless includeSensitive is true (mental health and similar). expiresOn is optional (yyyy-MM-dd). Always confirm exactly who, which records, and whether sensitive is included before calling."
        )
    ]
    public Task<string> ShareHealthData(
        string with,
        string? person = null,
        bool includeSensitive = false,
        [Description("yyyy-MM-dd")] string? expiresOn = null,
        string? note = null
    ) => ToolErrors.RunAsync("share_health_data", async () =>
        {
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is not { } me)
                throw new UnauthorizedAccessException("This login is not linked to a person.");
            await using var core = await coreFactory.CreateDbContextAsync();
            var subject = await PersonByName(core, person, me);
            var grantee = await PersonByName(core, with, null);
            var grant = await access.CreateGrantAsync(
                caller,
                subject.Id,
                grantee.Id,
                includeSensitive,
                ParseDate(expiresOn),
                note
            );
            return Ser(
                new
                {
                    shareId = grant.Id,
                    records = subject.DisplayName,
                    with = grantee.DisplayName,
                    includesSensitive = grant.IncludesSensitive,
                    expires = grant.ExpiresAt,
                }
            );
        });

    [
        McpServerTool(Name = "add_health_provider"),
        Description(
            "LOCAL ONLY. Registers an organization that produces health records. defaultSensitivity is standard or sensitive; everything imported from a 'sensitive' provider is treated as sensitive (for example a psychiatry practice). A name that differs from an existing provider only in case, spacing or punctuation reuses that provider instead of adding a duplicate. If the new name is close to existing providers, they are listed in similarExisting: check with the person that this is not one of them (merge_health_providers folds a duplicate in). Give a real organization a kind, such as 'Health system (Epic)'."
        )
    ]
    public Task<string> AddHealthProvider(
        string name,
        string? kind = null,
        string defaultSensitivity = "standard",
        string? notes = null
    ) => ToolErrors.RunAsync("add_health_provider", async () =>
        {
            if (!Sensitivity.IsValid(defaultSensitivity))
                throw new ArgumentException(
                    $"defaultSensitivity must be 'standard' or 'sensitive', but '{defaultSensitivity}' was given. Retry with one of those two values."
                );
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException(
                    "A provider needs a name. Retry with the organization's full name, for example 'Example Community Health'."
                );
            var hh = await access.HouseholdIdAsync();
            await using var db = await dbFactory.CreateDbContextAsync();
            var households = await db.Providers.Where(p => p.HouseholdId == hh).ToListAsync();
            var wantedName = ProviderNameMatcher.Normalize(name);
            var existing = households.FirstOrDefault(p =>
                p.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
            )
                ?? (
                    wantedName.Length == 0
                        ? null
                        : households.FirstOrDefault(p =>
                            ProviderNameMatcher.Normalize(p.Name) == wantedName
                        )
                );
            var created = existing is null;
            if (existing is null)
            {
                existing = new Provider
                {
                    HouseholdId = hh,
                    Name = name.Trim(),
                    Kind = kind,
                    DefaultSensitivity = defaultSensitivity,
                    Notes = notes,
                };
                db.Providers.Add(existing);
            }
            else
            {
                existing.Kind = kind ?? existing.Kind;
                existing.Notes = notes ?? existing.Notes;
                existing.DefaultSensitivity = Sensitivity.Max(
                    existing.DefaultSensitivity,
                    defaultSensitivity
                );
            }
            // Close names are shown only for standard, real entries: naming a sensitive provider would reveal that it exists.
            var similar = created
                ? ProviderNameMatcher
                    .Suggest(
                        name,
                        households
                            .Where(p =>
                                p.DefaultSensitivity == Sensitivity.Standard
                                && !ProviderNameMatcher.IsTestEntry(p.Name, p.Kind)
                            )
                            .Select(p => new ProviderCandidate(p.Id, p.Name, p.Kind))
                    )
                    .Select(c => new { id = c.Id, name = c.Name })
                    .ToList()
                : [];
            await db.SaveChangesAsync();
            return Ser(
                new
                {
                    id = existing.Id,
                    provider = existing.Name,
                    created,
                    existing.Kind,
                    existing.DefaultSensitivity,
                    similarExisting = similar,
                }
            );
        });

    /// <summary>Previews or merges providers for subjects the caller can manage, when their resource histories do not overlap.</summary>
    [
        McpServerTool(Name = "merge_health_providers"),
        Description(
            "LOCAL ONLY. Folds a duplicate or leftover provider (from) into the one to keep (into): its records, sync history and connections move to the kept provider and the duplicate is removed. from and into are exact names or ids (see list_health_providers with includeTestEntries to find leftovers). Without confirm=true it only reports what would move, so show that to the person first. Reminders (due dates, opt-in, completion) and the sources of imported facts move with the records. Requires management rights on every affected subject. It refuses overlapping resource histories or duplicate connections, and the kept provider's sensitivity can only go up."
        )
    ]
    public Task<string> MergeHealthProviders(string from, string into, bool confirm = false) =>
        ToolErrors.RunAsync("merge_health_providers", async () =>
        {
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is null)
                throw new UnauthorizedAccessException(
                    "This login is not linked to a person, so it cannot change providers. Sign in as a household member and retry."
                );
            var hh = await access.HouseholdIdAsync();
            await using var db = await dbFactory.CreateDbContextAsync();
            await using var tx = await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.RepeatableRead
            );
            var source = await ProviderLookup.RequireAsync(db, hh, from);
            var target = await ProviderLookup.RequireAsync(db, hh, into);
            if (source.Id == target.Id)
                throw new ToolException(
                    $"'{from}' and '{into}' are the same provider ('{source.Name}', id {source.Id}), so there is nothing to merge. Give two different providers."
                );
            await DemandProviderManagementAsync(
                db,
                caller,
                "merge_health_providers",
                source.Id,
                target.Id
            );
            var usage = await ProviderUsageAsync(db, source.Id);
            var targetPeople = await db
                .HealthConnections.Where(c => c.ProviderId == target.Id)
                .Select(c => c.SubjectId)
                .ToListAsync();
            var clashes = await db.HealthConnections.CountAsync(c =>
                c.ProviderId == source.Id && targetPeople.Contains(c.SubjectId)
            );
            if (clashes > 0)
                throw new ToolException(
                    $"Both '{source.Name}' and '{target.Name}' have a connection for the same {clashes} person(s), and a person can have only one connection per provider. Nothing was changed. Next step: decide which connection to keep and reconnect with start_health_connection once the duplicate is resolved."
                );
            if (
                await db.Resources.AnyAsync(r =>
                    r.ProviderId == source.Id
                    && db.Resources.Any(other =>
                        other.ProviderId == target.Id
                        && other.SubjectId == r.SubjectId
                        && other.ResourceType == r.ResourceType
                        && other.FhirId == r.FhirId
                    )
                )
            )
                throw new ToolException(
                    $"'{source.Name}' and '{target.Name}' have overlapping resource histories for the same person and FHIR record. Nothing was changed. Reconcile the versions on the home server before retrying the provider merge."
                );
            var sensitivity = Sensitivity.Max(target.DefaultSensitivity, source.DefaultSensitivity);
            var movedSubjects = await db
                .Resources.Where(r => r.ProviderId == source.Id)
                .Select(r => r.SubjectId)
                .Distinct()
                .ToListAsync();
            await using var core = await coreFactory.CreateDbContextAsync();
            await using var coreTx = await core.Database.BeginTransactionAsync();
            var carried = await CarryProviderIdentitiesAsync(
                core,
                hh,
                movedSubjects,
                source.Id,
                target.Id,
                apply: false
            );
            if (carried.ReminderClashes > 0)
                throw new ToolException(
                    $"{carried.ReminderClashes} reminder(s) for '{source.Name}' records already exist under '{target.Name}', so moving them would overwrite their due dates or completion state. Nothing was changed. Next step: complete or dismiss the stale reminders for the kept provider, or keep both providers."
                );
            if (confirm)
            {
                await db
                    .Resources.Where(r => r.ProviderId == source.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.ProviderId, target.Id));
                await db
                    .IngestRuns.Where(r => r.ProviderId == source.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.ProviderId, target.Id));
                await db
                    .HealthConnections.Where(c => c.ProviderId == source.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(c => c.ProviderId, target.Id));
                await db
                    .Providers.Where(p => p.Id == target.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(p => p.DefaultSensitivity, sensitivity));
                await db.Providers.Where(p => p.Id == source.Id).ExecuteDeleteAsync();
                // Core first: if this commit fails, nothing has moved and the merge can be retried. If the health
                // commit fails after it, the retry finds the core rows already moved and carries nothing twice.
                await CarryProviderIdentitiesAsync(
                    core,
                    hh,
                    movedSubjects,
                    source.Id,
                    target.Id,
                    apply: true
                );
                await coreTx.CommitAsync();
                await tx.CommitAsync();
                Log.Information(
                    "Merged health provider {From} into {Into}: {Resources} records, {Runs} sync runs, {Connections} connections, {Reminders} reminders and {Claims} claim sources moved",
                    source.Id,
                    target.Id,
                    usage.Resources,
                    usage.IngestRuns,
                    usage.Connections,
                    carried.Reminders,
                    carried.Claims
                );
            }
            return Ser(
                new
                {
                    merged = confirm,
                    from = new { id = source.Id, name = source.Name },
                    into = new { id = target.Id, name = target.Name },
                    records = usage.Resources,
                    syncRuns = usage.IngestRuns,
                    connections = usage.Connections,
                    reminders = carried.Reminders,
                    importedFactSources = carried.Claims,
                    sensitivityAfter = sensitivity,
                    next = confirm
                        ? "The duplicate is gone; its records and connections now belong to the kept provider."
                        : "Nothing was changed. Show this to the person and call again with confirm=true to merge.",
                }
            );
        });

    /// <summary>Previews or deletes an unused provider after checking access to its usage.</summary>
    [
        McpServerTool(Name = "delete_health_provider"),
        Description(
            "LOCAL ONLY. Removes a provider that has no records, sync history or connections, such as a leftover test entry. provider is an exact name or id. It refuses when the provider is in use (use merge_health_providers instead). Without confirm=true it only reports what would be removed."
        )
    ]
    public Task<string> DeleteHealthProvider(string provider, bool confirm = false) =>
        ToolErrors.RunAsync("delete_health_provider", async () =>
        {
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is null)
                throw new UnauthorizedAccessException(
                    "This login is not linked to a person, so it cannot change providers. Sign in as a household member and retry."
                );
            var hh = await access.HouseholdIdAsync();
            await using var db = await dbFactory.CreateDbContextAsync();
            await using var tx = await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.RepeatableRead
            );
            var found = await ProviderLookup.RequireAsync(db, hh, provider);
            await DemandProviderManagementAsync(db, caller, "delete_health_provider", found.Id);
            var usage = await ProviderUsageAsync(db, found.Id);
            if (usage.Resources + usage.IngestRuns + usage.Connections > 0)
                throw new ToolException(
                    $"'{found.Name}' (id {found.Id}) is in use: {usage.Resources} records, {usage.IngestRuns} sync runs and {usage.Connections} connections refer to it, so it was not deleted. Next step: merge it into the provider to keep with merge_health_providers."
                );
            if (confirm)
            {
                await db.Providers.Where(p => p.Id == found.Id).ExecuteDeleteAsync();
                await tx.CommitAsync();
                Log.Information("Deleted unused health provider {Provider}", found.Id);
            }
            return Ser(
                new
                {
                    deleted = confirm,
                    provider = new { id = found.Id, name = found.Name },
                    next = confirm
                        ? "The provider is removed."
                        : "Nothing was changed. Call again with confirm=true to delete it.",
                }
            );
        });

    private async Task DemandProviderManagementAsync(
        HealthDbContext db,
        Caller caller,
        string tool,
        params Guid[] providerIds
    )
    {
        var subjects = await db
            .Resources.Where(r => r.ProviderId.HasValue && providerIds.Contains(r.ProviderId.Value))
            .Select(r => r.SubjectId)
            .Union(
                db.IngestRuns.Where(r =>
                        r.ProviderId.HasValue && providerIds.Contains(r.ProviderId.Value)
                    )
                    .Select(r => r.SubjectId)
            )
            .Union(
                db.HealthConnections.Where(c => providerIds.Contains(c.ProviderId))
                    .Select(c => c.SubjectId)
            )
            .ToArrayAsync();
        await using var core = await coreFactory.CreateDbContextAsync();
        foreach (var subject in subjects)
        {
            if (caller.PersonId is { } me && await AccessService.CanManageAsync(core, me, subject))
                continue;
            await access.LogAsync(caller, subject, tool, "denied", 0);
            throw new UnauthorizedAccessException(
                "Provider maintenance would affect records you cannot manage. Only a person or their active guardian can manage those records. Choose providers used only by people you manage and retry."
            );
        }
        foreach (var subject in subjects)
            await access.LogReadAsync(caller, subject, tool, 0);
    }

    /// <summary>
    /// Moves the identities that embed a provider id (reminder event keys and imported-fact sources) from one provider
    /// to another, so reminders keep their state and later syncs through the kept provider update the same facts
    /// instead of conflicting with them.
    /// </summary>
    private static async Task<(
        int Reminders,
        int ReminderClashes,
        int Claims
    )> CarryProviderIdentitiesAsync(
        CoreDbContext core,
        Guid householdId,
        IEnumerable<Guid> subjects,
        Guid fromProviderId,
        Guid toProviderId,
        bool apply
    )
    {
        var reminders = 0;
        var clashes = 0;
        foreach (var subject in subjects)
        {
            var result = await CareReminderService.RekeyEventsAsync(
                core,
                householdId,
                ReminderDomain,
                ProviderIdentities.ReminderKeyPrefix(subject, fromProviderId),
                ProviderIdentities.ReminderKeyPrefix(subject, toProviderId),
                apply
            );
            reminders += result.Matching;
            clashes += result.Clashes;
        }
        var claims = 0;
        foreach (var kind in ProviderIdentities.ClaimSourceKinds)
            claims += await FactClaims.RekeySourcesAsync(
                core,
                householdId,
                "health",
                ProviderIdentities.ClaimSourcePrefix(kind, fromProviderId),
                ProviderIdentities.ClaimSourcePrefix(kind, toProviderId),
                apply
            );
        return (reminders, clashes, claims);
    }

    private static async Task<(int Resources, int IngestRuns, int Connections)> ProviderUsageAsync(
        HealthDbContext db,
        Guid providerId
    ) =>
        (
            await db.Resources.CountAsync(r => r.ProviderId == providerId),
            await db.IngestRuns.CountAsync(r => r.ProviderId == providerId),
            await db.HealthConnections.CountAsync(c => c.ProviderId == providerId)
        );

    [
        McpServerTool(Name = "import_health_file"),
        Description(
            "LOCAL ONLY. Imports a file from the host PC's health import Pending folder (give the file name only, not a path) for a person: a FHIR R4 Bundle (.json) becomes records; PDFs, XML and other files are kept as documents. Needs the person (yourself or your child) and a provider already added with add_health_provider. sensitivity is standard or sensitive (default standard; a sensitive provider forces sensitive). Does not guess: facts inside a PDF or XML are not extracted automatically."
        )
    ]
    public Task<string> ImportHealthFile(
        string fileName,
        string provider,
        string? person = null,
        string sensitivity = "standard",
        string? notes = null
    ) => ToolErrors.RunAsync("import_health_file", async () =>
        {
            if (!Sensitivity.IsValid(sensitivity))
                throw new ArgumentException("sensitivity must be standard or sensitive.");
            var caller = await access.GetCallerAsync();
            if (caller.PersonId is not { } me)
                throw new UnauthorizedAccessException("This login is not linked to a person.");
            await using var core = await coreFactory.CreateDbContextAsync();
            var subject = await PersonByName(core, person, me);
            var hh = await access.HouseholdIdAsync();
            await using var db = await dbFactory.CreateDbContextAsync();
            Provider prov;
            try
            {
                prov = await ProviderLookup.RequireAsync(db, hh, provider);
            }
            catch (ToolException ex)
            {
                throw new McpException(ex.Message, ex);
            }
            // Importing is writing: the caller must be the person or their active guardian.
            if (!await AccessService.CanManageAsync(core, me, subject.Id))
                throw new UnauthorizedAccessException(
                    "Only a person, or their guardian, can import their records."
                );
            var result = await importer.ImportAsync(
                hh,
                subject.Id,
                prov,
                sensitivity,
                fileName,
                notes
            );
            return Ser(
                new
                {
                    person = subject.DisplayName,
                    provider = prov.Name,
                    result.DocumentId,
                    result.DocumentAlreadyImported,
                    result.Added,
                    result.Updated,
                    result.Skipped,
                    result.Unsupported,
                    result.Warnings,
                }
            );
        });

    private static async Task<DataSubject> PersonByName(
        CoreDbContext core,
        string? name,
        Guid? defaultTo
    )
    {
        if (
            (
                string.IsNullOrWhiteSpace(name)
                || name.Trim().Equals("me", StringComparison.OrdinalIgnoreCase)
            ) && defaultTo is { } id
        )
            return await core.DataSubjects.AsNoTracking().FirstAsync(s => s.Id == id);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name the person.");
        var people = await core
            .DataSubjects.AsNoTracking()
            .Where(s => s.Kind == DataSubjectKind.Person)
            .ToListAsync();
        return people.FirstOrDefault(s =>
            s.DisplayName.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
        )
            ?? people.SingleOrDefault(s =>
                s.DisplayName.StartsWith(name.Trim(), StringComparison.OrdinalIgnoreCase)
            )
            ?? throw new ToolException(
                $"No person named '{name}' is visible to you. Call list_health_people for the exact names you may use and retry."
            );
    }
}
