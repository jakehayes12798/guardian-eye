using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Import;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using Hl7.Fhir.Serialization;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

public sealed record ImportResult(
    Guid DocumentId,
    bool DocumentAlreadyImported,
    Guid IngestRunId,
    int Added,
    int Updated,
    int Skipped,
    int Unsupported,
    IReadOnlyList<string> Warnings
);

/// <summary>
/// Imports a file from the Pending folder (ADR-0018). A FHIR R4 Bundle is parsed into versioned resources;
/// every other file type is stored as a source document with a DocumentReference and no extracted facts.
/// The caller must already have authorized the import for the subject.
/// </summary>
public class HealthImporter(
    IDbContextFactory<HealthDbContext> dbFactory,
    IDbContextFactory<CoreDbContext> coreFactory,
    string root,
    DocumentFiles? documentFiles = null
)
{
    private readonly DocumentFiles _files = documentFiles ?? new();

    internal static int Supersede(HealthResource current, DateTimeOffset at)
    {
        current.IsCurrent = false;
        current.SupersededAt = at;
        return current.Version + 1;
    }

    public const string MapperVersion = "fhir-r4-firely-1+ccda-1";

    private static readonly Dictionary<string, string> AllowedTypes = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [".json"] = "application/json",
        [".xml"] = "application/xml",
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".txt"] = "text/plain",
    };

    private static readonly HashSet<string> SupportedTypes =
    [
        "Observation",
        "DiagnosticReport",
        "Condition",
        "AllergyIntolerance",
        "MedicationRequest",
        "MedicationStatement",
        "MedicationAdministration",
        "Encounter",
        "Procedure",
        "Immunization",
        "DocumentReference",
        "Appointment",
        "Coverage",
        "ExplanationOfBenefit",
        "List",
        "Provenance",
    ];

    /// <summary>
    /// Raises existing medication records to the sensitive tier when their name matches the list. Only ever raises,
    /// never lowers; each change is written to the append-only health change log.
    /// </summary>
    public async Task<int> ReflagMedicationsAsync()
    {
        var actor = AuditContext.Current;
        await using var db = await dbFactory.CreateDbContextAsync();
        var rows = await db
            .Resources.Where(r =>
                FhirFields.MedicationTypes.Contains(r.ResourceType)
                && r.Sensitivity == Sensitivity.Standard
            )
            .ToListAsync();
        var changed = 0;
        foreach (
            var r in rows.Where(r => FhirFields.LooksSensitiveMedication(r.ResourceType, r.Display))
        )
        {
            r.Sensitivity = Sensitivity.Sensitive;
            db.ChangeLog.Add(
                new HealthChangeLogEntry
                {
                    Action = "reflag",
                    Kind = "resource",
                    RecordId = r.Id,
                    SubjectId = r.SubjectId,
                    Before = JsonSerializer.Serialize(new { sensitivity = Sensitivity.Standard }),
                    After = JsonSerializer.Serialize(new { sensitivity = Sensitivity.Sensitive }),
                    Actor = actor.Actor,
                    Origin = actor.Origin,
                    RequestId = actor.RequestId,
                }
            );
            changed++;
        }
        await db.SaveChangesAsync();
        return changed;
    }

    /// <summary>
    /// Runs every stored XML document through the importer again (after a mapper change). Facts already stored are
    /// skipped by content hash; only what the newer mapper adds is stored. Each file is copied into Pending first,
    /// because the importer only ever reads from there.
    /// </summary>
    public async Task<(int Documents, int Added, int Updated)> ReimportStoredXmlAsync()
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var docs = await db
            .SourceDocuments.AsNoTracking()
            .Where(d =>
                d.Domain == "health" && d.ContentType == "application/xml" && d.SubjectId != null
            )
            .ToListAsync();
        int n = 0,
            added = 0,
            updated = 0;
        foreach (var d in docs)
        {
            var run = await db
                .IngestRuns.AsNoTracking()
                .Where(r => r.SourceDocumentId == d.Id && r.ProviderId != null)
                .OrderByDescending(r => r.StartedAt)
                .FirstOrDefaultAsync();
            var provider = run?.ProviderId is { } pid
                ? await db.Providers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid)
                : null;
            if (provider is null)
                continue;
            var stored = DocumentFiles.ResolveStoredPath(root, d.StoragePath);
            if (!File.Exists(stored))
                continue;
            var name = "reimport-" + d.Id.ToString("N")[..12] + ".xml";
            await File.WriteAllBytesAsync(
                Path.Combine(root, "Pending", name),
                await _files.ReadAsync(stored, d.Sha256)
            );
            var result = await ImportAsync(
                d.HouseholdId,
                d.SubjectId!.Value,
                provider,
                Sensitivity.Standard,
                name,
                null
            );
            n++;
            added += result.Added;
            updated += result.Updated;
        }
        return (n, added, updated);
    }

    private async Task MarkRunFailedAsync(
        Guid runId,
        int added,
        int updated,
        int skipped,
        int unsupported,
        List<string> warnings,
        Exception ex
    )
    {
        try
        {
            // Only the exception type is recorded: its message can carry record content.
            var warningsJson = JsonSerializer.Serialize(
                warnings.Append("Import stopped: " + ex.GetType().Name)
            );
            await using var db = await dbFactory.CreateDbContextAsync();
            await db
                .IngestRuns.Where(r => r.Id == runId)
                .ExecuteUpdateAsync(u =>
                    u.SetProperty(r => r.Outcome, "failed")
                        .SetProperty(r => r.FinishedAt, DateTimeOffset.UtcNow)
                        .SetProperty(r => r.Added, added)
                        .SetProperty(r => r.Updated, updated)
                        .SetProperty(r => r.Skipped, skipped)
                        .SetProperty(r => r.Unsupported, unsupported)
                        .SetProperty(r => r.Warnings, warningsJson)
                );
        }
        catch (Exception)
        {
            // Recording the failure must never hide the original error.
        }
    }

    public async Task<ImportResult> ImportAsync(
        Guid householdId,
        Guid subjectId,
        Provider provider,
        string requestedSensitivity,
        string fileName,
        string? notes,
        string sourceKind = "document"
    )
    {
        if (sourceKind is not ("portal" or "document" or "user"))
            throw new ArgumentException(
                "sourceKind must be portal, document, or user.",
                nameof(sourceKind)
            );
        var file = await PendingFolder.ReadAsync(root, fileName, AllowedTypes);
        var baseSensitivity = Sensitivity.Max(provider.DefaultSensitivity, requestedSensitivity);
        var actor = AuditContext.Current;
        var warnings = new List<string>();

        await using var db = await dbFactory.CreateDbContextAsync();
        await using var claimDb = await coreFactory.CreateDbContextAsync();

        // --== Source document (deduplicated per household; never shared across people) ==-- //
        var doc = await db.SourceDocuments.FirstOrDefaultAsync(d =>
            d.HouseholdId == householdId && d.Sha256 == file.Sha256
        );
        var alreadyImported = doc is not null;
        if (doc is not null && doc.SubjectId != subjectId)
            throw new ToolException(
                "This exact file was already imported for a different person. It was not imported again. Next step: import it for the person it was first imported for, or use a different export."
            );
        if (doc is not null && _files.EncryptionEnabled)
            await _files.VerifyOrRestoreAsync(root, doc.StoragePath, file.Bytes, file.Sha256);
        if (doc is null)
        {
            var relative = Path.Combine("health", file.Sha256[..2], file.Sha256 + file.Extension);
            var destination = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await _files.WriteAsync(destination, file.Bytes, file.Sha256);
            doc = new SourceDocument
            {
                HouseholdId = householdId,
                SubjectId = subjectId,
                Domain = AccessService.Domain,
                FileName = file.FileName,
                ContentType = file.ContentType,
                Sha256 = file.Sha256,
                SizeBytes = file.Bytes.LongLength,
                StoragePath = relative.Replace('\\', '/'),
                Notes = notes,
            };
            db.SourceDocuments.Add(doc);
        }

        var run = new IngestRun
        {
            HouseholdId = householdId,
            SubjectId = subjectId,
            ProviderId = provider.Id,
            SourceDocumentId = doc.Id,
            MapperVersion = MapperVersion,
            Actor = actor.Actor,
        };
        db.IngestRuns.Add(run);
        await db.SaveChangesAsync(); // document and run exist before resources reference them

        int added = 0,
            updated = 0,
            skipped = 0,
            unsupported = 0;
        var seen = new HashSet<string>();

        async Task Upsert(
            JsonElement resource,
            string type,
            bool sensitiveHint = false,
            bool attachSelectedSubject = false
        )
        {
            var raw = resource.GetRawText();
            var modeled = FhirR4.Parse(raw);
            if (modeled.TypeName != type)
            {
                unsupported++;
                return;
            }
            if (attachSelectedSubject)
            {
                FhirR4.AssignSubjectIfMissing(modeled, subjectId.ToString("N"));
                raw = FhirJsonSerializer.Default.SerializeToString(modeled);
                using var canonical = JsonDocument.Parse(raw);
                resource = canonical.RootElement.Clone();
            }
            var validation = FhirR4.Validate(modeled);
            if (!validation.Success)
                warnings.Add(
                    $"FHIR R4 validation reported {validation.Errors} errors and {validation.Warnings} warnings for a {type} resource. The imported record was retained."
                );
            var hash = Convert
                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))
                .ToLowerInvariant();
            if (
                !seen.Add(hash)
                || await db.Resources.AnyAsync(r =>
                    r.SubjectId == subjectId && r.ContentHash == hash
                )
            )
            {
                skipped++;
                return;
            }

            var fhirId =
                resource.TryGetProperty("id", out var idEl)
                && idEl.ValueKind == JsonValueKind.String
                && idEl.GetString() is { Length: > 0 } s
                    ? s
                    : "h-" + hash[..16];
            var (system, code, display) = FhirFields.Coding(resource, type);
            var sensitivity = FhirFields.ClassifySensitivity(
                type,
                system,
                code,
                display,
                sensitiveHint ? Sensitivity.Sensitive : Sensitivity.Standard
            );
            var current = await db.Resources.FirstOrDefaultAsync(r =>
                r.SubjectId == subjectId
                && r.ProviderId == provider.Id
                && r.FhirId == fhirId
                && r.IsCurrent
                && r.ResourceType == type
            );
            var version = 1;
            var isUpdate = false;
            var effectiveAt = FhirFields.Effective(resource, type);
            if (current is not null)
            {
                version = Supersede(current, DateTimeOffset.UtcNow);
                sensitivity = Sensitivity.Max(sensitivity, current.Sensitivity);
                isUpdate = true;
            }

            var healthResource = new HealthResource
            {
                HouseholdId = householdId,
                SubjectId = subjectId,
                ResourceType = type,
                FhirId = fhirId,
                Version = version,
                Resource = raw,
                EffectiveAt = effectiveAt,
                CodeSystem = system,
                Code = code,
                Display = display,
                Sensitivity = Sensitivity.Max(baseSensitivity, sensitivity),
                ProviderId = provider.Id,
                SourceKind = "provider",
                SourceType = sourceKind,
                AssertedAt = doc.ImportedAt,
                SourceDocumentId = doc.Id,
                IngestRunId = run.Id,
                SourceRecordId = fhirId,
                ContentHash = hash,
                MappingVersion = MapperVersion,
            };
            var effectiveFactKey =
                type == "Observation" && effectiveAt is { } observationTime
                    ? observationTime.UtcDateTime.ToString(
                        "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",
                        CultureInfo.InvariantCulture
                    )
                    : effectiveAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
            var factKey = string.Join(
                '|',
                type,
                system ?? "",
                code ?? display ?? "",
                effectiveFactKey
            );
            var claimSource = ProviderIdentities.ClaimSource(sourceKind, provider.Id, fhirId);
            if (type is not ("Provenance" or "List" or "DocumentReference"))
            {
                if (current?.FactClaimId is { } previousClaimId)
                {
                    var previousClaim = await claimDb.FactClaims.FirstOrDefaultAsync(c =>
                        c.Id == previousClaimId
                    );
                    if (previousClaim is { IsEffective: true } && previousClaim.FactKey != factKey)
                        await FactClaims.StopClaimAsync(
                            claimDb,
                            previousClaim.Id,
                            $"provider-update:{provider.Id}:{fhirId}:{run.Id}"
                        );
                }
                var assertion = await FactClaims.AssertAsync(
                    claimDb,
                    householdId,
                    subjectId,
                    "health",
                    factKey,
                    FactClaims.NormalizeHealthValue(raw),
                    sourceKind,
                    claimSource,
                    assertedAt: doc.ImportedAt,
                    sourceDocumentId: doc.Id
                );
                var replayedResource = await db.Resources.FirstOrDefaultAsync(r =>
                    r.FactClaimId == assertion.Claim.Id
                );
                if (replayedResource is null)
                {
                    healthResource.FactClaimId = assertion.Claim.Id;
                }
                else
                {
                    replayedResource.Resource = healthResource.Resource;
                    replayedResource.EffectiveAt = healthResource.EffectiveAt;
                    replayedResource.CodeSystem = healthResource.CodeSystem;
                    replayedResource.Code = healthResource.Code;
                    replayedResource.Display = healthResource.Display;
                    replayedResource.Sensitivity = Sensitivity.Max(
                        replayedResource.Sensitivity,
                        healthResource.Sensitivity
                    );
                    replayedResource.AssertedAt = healthResource.AssertedAt;
                    replayedResource.SourceType = healthResource.SourceType;
                    replayedResource.SourceDocumentId = healthResource.SourceDocumentId;
                    replayedResource.IngestRunId = healthResource.IngestRunId;
                    replayedResource.SourceRecordId = healthResource.SourceRecordId;
                    replayedResource.ContentHash = healthResource.ContentHash;
                    replayedResource.MappingVersion = healthResource.MappingVersion;
                    replayedResource.ClaimStatus = "current";
                    replayedResource.IsCurrent = true;
                    replayedResource.SupersededAt = null;
                    replayedResource.Version =
                        current == replayedResource
                            ? version
                            : Math.Max(replayedResource.Version + 1, version);
                    healthResource = replayedResource;
                }
            }
            if (db.Entry(healthResource).State == EntityState.Detached)
                db.Resources.Add(healthResource);
            await db.SaveChangesAsync();
            // Count only after the save succeeds, so a failed run reports what was actually kept.
            if (isUpdate)
                updated++;
            else
                added++;

            // A separate FHIR Provenance resource points at the exact source document and
            // resource version. The source payload above remains byte-for-byte unchanged.
            if (type is not ("Provenance" or "DocumentReference"))
            {
                var provenance = FhirR4.ProvenanceFor(
                    type,
                    fhirId,
                    doc.Id.ToString(),
                    hash,
                    doc.ImportedAt
                );
                using var parsed = JsonDocument.Parse(provenance);
                await Upsert(parsed.RootElement, "Provenance");
            }
        }

        try
        {
            if (file.Extension == ".json")
            {
                try
                {
                    using var json = JsonDocument.Parse(file.Bytes);
                    var rootEl = json.RootElement;
                    if (
                        rootEl.ValueKind == JsonValueKind.Object
                        && rootEl.TryGetProperty("resourceType", out var rt)
                        && rt.GetString() == "Bundle"
                    )
                    {
                        var patients = 0;
                        if (
                            rootEl.TryGetProperty("entry", out var entries)
                            && entries.ValueKind == JsonValueKind.Array
                        )
                        {
                            foreach (var entry in entries.EnumerateArray())
                            {
                                if (
                                    !entry.TryGetProperty("resource", out var res)
                                    || res.ValueKind != JsonValueKind.Object
                                    || !res.TryGetProperty("resourceType", out var t)
                                    || t.GetString() is not { Length: > 0 } type
                                )
                                {
                                    unsupported++;
                                    continue;
                                }
                                if (type == "Patient")
                                {
                                    patients++;
                                    unsupported++;
                                    continue;
                                }
                                if (!SupportedTypes.Contains(type))
                                {
                                    unsupported++;
                                    continue;
                                }
                                // Upsert deserializes and validates with Firely before storage.
                                await Upsert(res, type);
                            }
                        }
                        if (patients > 1)
                            warnings.Add(
                                $"The bundle contains {patients} Patient resources; everything was filed under the chosen person. Check that the file is for them."
                            );
                        if (unsupported > 0)
                            warnings.Add(
                                $"{unsupported} entries were not stored (Patient, practitioner, organization or other types outside the supported set)."
                            );
                    }
                    else
                        warnings.Add(
                            "The JSON file is not a FHIR Bundle, so it was kept as a document only."
                        );
                }
                catch (JsonException)
                {
                    warnings.Add("The file is not valid JSON, so it was kept as a document only.");
                }
            }
            else if (file.Extension == ".xml")
            {
                try
                {
                    if (CcdaConverter.IsClinicalDocument(file.Bytes))
                    {
                        var converted = CcdaConverter.Convert(file.Bytes);
                        foreach (var r in converted.Resources)
                        {
                            using var parsed = JsonDocument.Parse(r.Json);
                            await Upsert(
                                parsed.RootElement.Clone(),
                                r.Type,
                                r.Sensitive,
                                attachSelectedSubject: true
                            );
                        }
                        unsupported += converted.SkippedEntries;
                        if (converted.SkippedEntries > 0)
                            warnings.Add(
                                $"{converted.SkippedEntries} entries (notes, care team, insurance, plan of treatment or unrecognised codes) were left in the source document."
                            );
                    }
                    else
                        warnings.Add(
                            "The XML file is not a C-CDA document, so it was kept as a document only."
                        );
                }
                catch (System.Xml.XmlException)
                {
                    warnings.Add("The file is not valid XML, so it was kept as a document only.");
                }
            }

            // A DocumentReference makes the original discoverable for every file type,
            // including a native FHIR Bundle. Its stable hash avoids duplicate rows.
            {
                var title = JsonSerializer.Serialize(file.FileName);
                var docRef =
                    $"{{\"resourceType\":\"DocumentReference\",\"id\":\"{doc.Id}\",\"status\":\"current\",\"description\":{title},\"date\":\"{DateTimeOffset.UtcNow:O}\",\"content\":[{{\"attachment\":{{\"contentType\":\"{file.ContentType}\",\"title\":{title}}}}}]}}";
                using var parsed = JsonDocument.Parse(docRef);
                await UpsertDocRef(parsed.RootElement.Clone());
            }

            async Task UpsertDocRef(JsonElement el)
            {
                var validation = FhirR4.Validate(FhirR4.Parse(el.GetRawText()));
                if (!validation.Success)
                    warnings.Add(
                        $"FHIR R4 validation reported {validation.Errors} errors and {validation.Warnings} warnings for a DocumentReference resource. The imported record was retained."
                    );
                var hash = Convert
                    .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(doc.Sha256 + ":docref")))
                    .ToLowerInvariant();
                if (
                    await db.Resources.AnyAsync(r =>
                        r.SubjectId == subjectId && r.ContentHash == hash
                    )
                )
                {
                    skipped++;
                    return;
                }
                db.Resources.Add(
                    new HealthResource
                    {
                        HouseholdId = householdId,
                        SubjectId = subjectId,
                        ResourceType = "DocumentReference",
                        FhirId = doc.Id.ToString(),
                        Resource = el.GetRawText(),
                        EffectiveAt = DateTimeOffset.UtcNow,
                        Display = file.FileName,
                        Sensitivity = baseSensitivity,
                        ProviderId = provider.Id,
                        SourceKind = sourceKind,
                        AssertedAt = doc.ImportedAt,
                        SourceDocumentId = doc.Id,
                        IngestRunId = run.Id,
                        SourceRecordId = doc.Id.ToString(),
                        ContentHash = hash,
                        MappingVersion = MapperVersion,
                    }
                );
                await db.SaveChangesAsync();
                added++;
            }
        }
        catch (Exception ex)
        {
            // The run must not stay "running" forever. Records saved before the failure stay (a failed sync never erases the last good snapshot).
            await MarkRunFailedAsync(run.Id, added, updated, skipped, unsupported, warnings, ex);
            throw;
        }

        run.FinishedAt = DateTimeOffset.UtcNow;
        run.Outcome = "completed";
        run.Added = added;
        run.Updated = updated;
        run.Skipped = skipped;
        run.Unsupported = unsupported;
        run.Warnings = JsonSerializer.Serialize(warnings);
        db.ChangeLog.Add(
            new HealthChangeLogEntry
            {
                Action = "import",
                Kind = "ingest_run",
                RecordId = run.Id,
                SubjectId = subjectId,
                After = JsonSerializer.Serialize(
                    new
                    {
                        run.Id,
                        document = doc.Id,
                        file = file.FileName,
                        sha256 = file.Sha256,
                        added,
                        updated,
                        skipped,
                        unsupported,
                    }
                ),
                Actor = actor.Actor,
                Origin = actor.Origin,
                RequestId = actor.RequestId,
            }
        );
        await db.SaveChangesAsync();
        if (_files.EncryptionEnabled)
            File.Delete(file.SourcePath);
        else
            PendingFolder.MoveToProcessed(file);
        return new ImportResult(
            doc.Id,
            alreadyImported,
            run.Id,
            added,
            updated,
            skipped,
            unsupported,
            warnings
        );
    }
}

/// <summary>Field extraction from FHIR R4 JSON for the indexed columns. The full resource is always kept unchanged.</summary>
public static class FhirFields
{
    /// <summary>Returns the strongest sensitivity required by a provider hint and the coded resource content.</summary>
    /// <param name="type">FHIR resource type.</param>
    /// <param name="system">Coding system, when present.</param>
    /// <param name="code">Coded value, when present.</param>
    /// <param name="display">Human-readable coded value, when present.</param>
    /// <param name="minimum">Existing or provider-imposed sensitivity tier.</param>
    /// <returns>The stronger of the supplied tier and automatic classification.</returns>
    public static string ClassifySensitivity(
        string type,
        string? system,
        string? code,
        string? display,
        string minimum = Sensitivity.Standard
    )
    {
        var automatic =
            LooksSensitive(system, code) || LooksSensitiveMedication(type, display)
                ? Sensitivity.Sensitive
                : Sensitivity.Standard;
        return Sensitivity.Max(minimum, automatic);
    }

    public static (string? System, string? Code, string? Display) Coding(JsonElement r, string type)
    {
        var path = type switch
        {
            "MedicationRequest" or "MedicationStatement" or "MedicationAdministration" =>
                "medicationCodeableConcept",
            "Immunization" => "vaccineCode",
            "Encounter" or "Coverage" or "ExplanationOfBenefit" => "type",
            "Appointment" => "serviceType",
            _ => "code",
        };
        if (!r.TryGetProperty(path, out var concept))
        {
            // A medication order from a live feed often names the medication by reference instead of an inline code; keep its display name.
            if (
                path == "medicationCodeableConcept"
                && r.TryGetProperty("medicationReference", out var reference)
                && reference.ValueKind == JsonValueKind.Object
                && reference.TryGetProperty("display", out var display)
                && display.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(display.GetString())
            )
                return (null, null, display.GetString());
            return (null, null, null);
        }
        if (concept.ValueKind == JsonValueKind.Array)
            concept = concept.GetArrayLength() > 0 ? concept[0] : default;
        if (concept.ValueKind != JsonValueKind.Object)
            return (null, null, null);
        string? text =
            concept.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()
                : null;
        if (
            concept.TryGetProperty("coding", out var codings)
            && codings.ValueKind == JsonValueKind.Array
            && codings.GetArrayLength() > 0
        )
        {
            var c = codings[0];
            string? Get(string n) =>
                c.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString()
                    : null;
            return (Get("system"), Get("code"), text ?? Get("display"));
        }
        return (null, null, text);
    }

    public static DateTimeOffset? Effective(JsonElement r, string type)
    {
        string[] names = type switch
        {
            "Observation" => ["effectiveDateTime", "effectivePeriod", "issued"],
            "Condition" => ["onsetDateTime", "recordedDate"],
            "AllergyIntolerance" => ["onsetDateTime", "recordedDate"],
            "MedicationRequest" => ["authoredOn"],
            "MedicationStatement" => ["effectiveDateTime", "effectivePeriod", "dateAsserted"],
            "MedicationAdministration" => ["effectiveDateTime", "effectivePeriod"],
            "Immunization" => ["occurrenceDateTime", "recorded"],
            "Encounter" => ["period"],
            "Procedure" => ["performedDateTime", "performedPeriod"],
            "DiagnosticReport" => ["effectiveDateTime", "effectivePeriod", "issued"],
            "DocumentReference" or "List" => ["date"],
            "Appointment" => ["start", "created"],
            "Coverage" => ["period"],
            "ExplanationOfBenefit" => ["billablePeriod", "created"],
            _ => [],
        };
        foreach (var n in names)
        {
            if (!r.TryGetProperty(n, out var v))
                continue;
            if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("start", out var start))
                v = start;
            if (v.ValueKind == JsonValueKind.String && ParseFhirDate(v.GetString()) is { } d)
                return d;
        }
        return null;
    }

    public static DateTimeOffset? ParseFhirDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        if (s.Length == 4)
            s += "-01-01";
        else if (s.Length == 7)
            s += "-01";
        return DateTimeOffset.TryParse(
            s,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var d
        )
            ? d.ToUniversalTime()
            : null;
    }

    internal static readonly string[] MedicationTypes =
    [
        "MedicationStatement",
        "MedicationRequest",
        "MedicationAdministration",
    ];

    // Generic and brand names of drugs used mainly for mental health, ADHD, sleep and addiction. A starting point to
    // review, not a clinical classification: the match is on the medication's display text, so a drug missing here
    // stays standard. Hydroxyzine is included because it is commonly prescribed for anxiety.
    private static readonly string[] SensitiveMedications =
    [
        "citalopram",
        "escitalopram",
        "lexapro",
        "celexa",
        "sertraline",
        "zoloft",
        "fluoxetine",
        "prozac",
        "paroxetine",
        "paxil",
        "fluvoxamine",
        "venlafaxine",
        "effexor",
        "desvenlafaxine",
        "pristiq",
        "duloxetine",
        "cymbalta",
        "bupropion",
        "wellbutrin",
        "mirtazapine",
        "remeron",
        "trazodone",
        "vilazodone",
        "vortioxetine",
        "amitriptyline",
        "nortriptyline",
        "buspirone",
        "hydroxyzine",
        "atarax",
        "vistaril",
        "amphetamine",
        "adderall",
        "dextroamphetamine",
        "lisdexamfetamine",
        "vyvanse",
        "methylphenidate",
        "ritalin",
        "concerta",
        "atomoxetine",
        "strattera",
        "guanfacine",
        "lithium",
        "lamotrigine",
        "lamictal",
        "quetiapine",
        "seroquel",
        "aripiprazole",
        "abilify",
        "olanzapine",
        "zyprexa",
        "risperidone",
        "risperdal",
        "ziprasidone",
        "lurasidone",
        "latuda",
        "clozapine",
        "haloperidol",
        "alprazolam",
        "xanax",
        "lorazepam",
        "ativan",
        "clonazepam",
        "klonopin",
        "diazepam",
        "valium",
        "zolpidem",
        "ambien",
        "eszopiclone",
        "lunesta",
        "naltrexone",
        "buprenorphine",
        "suboxone",
        "disulfiram",
        "acamprosate",
    ];

    public static bool LooksSensitiveMedication(string type, string? display) =>
        MedicationTypes.Contains(type)
        && display is { Length: > 0 }
        && SensitiveMedications.Any(m => display.Contains(m, StringComparison.OrdinalIgnoreCase));

    /// <summary>A conservative automatic flag: ICD-10 chapter F (mental and behavioural disorders). Providers can carry a broader default.</summary>
    public static bool LooksSensitive(string? system, string? code) =>
        system is not null
        && system.Contains("icd-10", StringComparison.OrdinalIgnoreCase)
        && code is { Length: > 0 }
        && (code[0] == 'F' || code[0] == 'f');
}
