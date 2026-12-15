using GuardianEye.Core.Auditing;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Data;

/// <summary>Shared append-only claim and conflict operations used by all Lenses (ADR-0015).</summary>
public static class FactClaims
{
    /// <summary>Records a sourced fact. Replays of the same source value are no-ops; disagreements remain visible.</summary>
    public static async Task<(FactClaim Claim, FactConflict? Conflict)> AssertAsync(
        CoreDbContext db,
        Guid householdId,
        Guid subjectId,
        string lens,
        string factKey,
        string jsonValue,
        string sourceKind,
        string source,
        Guid? actorSubjectId = null,
        CancellationToken cancellationToken = default,
        string claimType = "fact",
        DateTimeOffset? assertedAt = null,
        Guid? sourceDocumentId = null
    )
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrWhiteSpace(lens) || lens.Length > 50)
            throw new ArgumentException("Lens must contain 1 to 50 characters.", nameof(lens));
        if (string.IsNullOrWhiteSpace(factKey) || factKey.Length > 500)
            throw new ArgumentException(
                "Fact key must contain 1 to 500 characters.",
                nameof(factKey)
            );
        if (string.IsNullOrWhiteSpace(source) || source.Length > 500)
            throw new ArgumentException(
                "Claim source must contain 1 to 500 characters.",
                nameof(source)
            );
        if (sourceKind is not ("portal" or "document" or "user"))
            throw new ArgumentException(
                "Source kind must be portal, document, or user.",
                nameof(sourceKind)
            );
        if (claimType is not ("fact" or "correction" or "self_reported"))
            throw new ArgumentException(
                "Claim type must be fact, correction, or self_reported.",
                nameof(claimType)
            );
        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(jsonValue);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ArgumentException(
                $"Claim value is not valid JSON ({ex.Message}); provide a JSON value.",
                nameof(jsonValue),
                ex
            );
        }

        if (
            !await db.DataSubjects.AnyAsync(
                s => s.Id == subjectId && s.HouseholdId == householdId,
                cancellationToken
            )
        )
            throw new ArgumentException(
                $"Subject '{subjectId}' does not belong to household '{householdId}'; select the subject from this household.",
                nameof(subjectId)
            );
        if (
            sourceDocumentId is { } documentId
            && !await db.SourceDocuments.AnyAsync(
                d =>
                    d.Id == documentId
                    && d.HouseholdId == householdId
                    && (d.SubjectId == null || d.SubjectId == subjectId),
                cancellationToken
            )
        )
            throw new ArgumentException(
                $"Source document '{documentId}' is not linked to this household and subject; select a document for the same person.",
                nameof(sourceDocumentId)
            );
        var replayCandidates = await db
            .FactClaims.Where(c =>
                c.HouseholdId == householdId
                && c.SubjectId == subjectId
                && c.Lens == lens
                && c.FactKey == factKey
                && c.Source == source
                && c.SourceDocumentId == sourceDocumentId
                && c.IsEffective
                && !db.FactClaims.Any(stopped =>
                    stopped.SupersedesId == c.Id && stopped.ClaimStatus == "stopped"
                )
            )
            .ToListAsync(cancellationToken);
        var replay = replayCandidates.FirstOrDefault(c =>
            ValuesEquivalent(lens, c.Value, jsonValue)
        );
        if (replay is not null)
            return (replay, null);
        var competingReplayCandidates = await db
            .FactClaims.Where(c =>
                c.HouseholdId == householdId
                && c.SubjectId == subjectId
                && c.Lens == lens
                && c.FactKey == factKey
                && c.Source == source
                && c.SourceDocumentId == sourceDocumentId
                && !c.IsEffective
                && db.FactConflicts.Any(f => f.IncomingClaimId == c.Id && f.ResolvedAt == null)
                && !db.FactClaims.Any(later =>
                    later.HouseholdId == c.HouseholdId
                    && later.SubjectId == c.SubjectId
                    && later.Lens == c.Lens
                    && later.FactKey == c.FactKey
                    && later.Source == c.Source
                    && later.SourceDocumentId == c.SourceDocumentId
                    && later.AssertedAt > c.AssertedAt
                )
            )
            .ToListAsync(cancellationToken);
        var competingReplay = competingReplayCandidates.FirstOrDefault(c =>
            ValuesEquivalent(lens, c.Value, jsonValue)
        );
        if (competingReplay is not null)
        {
            var replayConflict = await db.FactConflicts.FirstAsync(
                f => f.IncomingClaimId == competingReplay.Id && f.ResolvedAt == null,
                cancellationToken
            );
            return (competingReplay, replayConflict);
        }
        var current = await db.FactClaims.FirstOrDefaultAsync(
            c =>
                c.HouseholdId == householdId
                && c.SubjectId == subjectId
                && c.Lens == lens
                && c.FactKey == factKey
                && c.IsEffective,
            cancellationToken
        );
        var sameSource =
            current is not null && current.SourceKind == sourceKind && current.Source == source;
        var disagreesWithCurrent =
            current is not null && !ValuesEquivalent(lens, current.Value, jsonValue);
        var reactivating = current?.ClaimStatus == "stopped" && claimType == "self_reported";
        var assertionTime = assertedAt ?? DateTimeOffset.UtcNow;
        var newerImport =
            current is not null
            && sourceKind != "user"
            && current.SourceKind != "user"
            && !disagreesWithCurrent
            && assertionTime >= current.AssertedAt;
        var incoming = new FactClaim
        {
            HouseholdId = householdId,
            SubjectId = subjectId,
            Lens = lens,
            FactKey = factKey,
            Value = jsonValue,
            SourceKind = sourceKind,
            ClaimType = claimType,
            Source = source,
            ActorSubjectId = actorSubjectId,
            SourceDocumentId = sourceDocumentId,
            AssertedAt = assertionTime,
            IsEffective =
                current is null
                || sameSource
                || reactivating
                || newerImport
                || claimType == "correction",
            SupersedesId = current?.Id,
        };
        if (disagreesWithCurrent && !sameSource && claimType != "correction")
            incoming.IsEffective = false;
        db.FactClaims.Add(incoming);
        FactConflict? conflict = null;
        if (current is not null)
        {
            if (incoming.IsEffective)
                current.IsEffective = false;
            else if (disagreesWithCurrent && !sameSource)
            {
                conflict = new FactConflict
                {
                    HouseholdId = householdId,
                    SubjectId = subjectId,
                    Lens = lens,
                    FactKey = factKey,
                    ExistingClaimId = current.Id,
                    IncomingClaimId = incoming.Id,
                };
                db.FactConflicts.Add(conflict);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        var audit = AuditContext.Current;
        db.AccessLog.Add(
            new AccessLogEntry
            {
                CallerPersonId = actorSubjectId,
                Actor = audit.Actor,
                SubjectId = subjectId,
                Domain = lens,
                Tool = "assert_fact_claim",
                Outcome = "allowed",
                Count = 1,
                Origin = audit.Origin,
                RequestId = audit.RequestId,
            }
        );
        await db.SaveChangesAsync(cancellationToken);
        return (incoming, conflict);
    }

    /// <summary>Compares sourced JSON values after excluding metadata that does not define the asserted fact.</summary>
    /// <param name="lens">The Lens that owns the fact.</param>
    /// <param name="existingJson">The retained JSON value.</param>
    /// <param name="incomingJson">The incoming JSON value.</param>
    /// <returns>True when the values are semantically equivalent for the Lens.</returns>
    public static bool ValuesEquivalent(string lens, string existingJson, string incomingJson)
    {
        if (lens == "health")
            return string.Equals(
                NormalizeHealthValue(existingJson),
                NormalizeHealthValue(incomingJson),
                StringComparison.Ordinal
            );
        var existingNode = System.Text.Json.Nodes.JsonNode.Parse(existingJson);
        var incomingNode = System.Text.Json.Nodes.JsonNode.Parse(incomingJson);
        return System.Text.Json.Nodes.JsonNode.DeepEquals(existingNode, incomingNode);
    }

    /// <summary>Returns canonical JSON for a Health FHIR resource without removing its source metadata.</summary>
    /// <param name="resourceJson">A Health FHIR resource encoded as a JSON object.</param>
    /// <returns>Canonical JSON with object properties sorted recursively.</returns>
    /// <exception cref="ArgumentException">The value is malformed JSON or is not a JSON object.</exception>
    public static string CanonicalizeHealthResourceJson(string resourceJson) =>
        CanonicalizeHealthJson(ParseHealthResourceObject(resourceJson))?.ToJsonString() ?? "{}";

    /// <summary>Returns canonical clinical JSON for a Health resource, excluding source-specific FHIR metadata.</summary>
    /// <param name="resourceJson">A Health FHIR resource encoded as a JSON object.</param>
    /// <returns>Canonical JSON containing only the clinical value.</returns>
    /// <exception cref="ArgumentException">The value is malformed JSON or is not a JSON object.</exception>
    public static string NormalizeHealthValue(string resourceJson)
    {
        var value = ParseHealthResourceObject(resourceJson);
        StripHealthSourceMetadata(value);
        return CanonicalizeHealthJson(value)?.ToJsonString() ?? "{}";
    }

    private static System.Text.Json.Nodes.JsonObject ParseHealthResourceObject(string resourceJson)
    {
        System.Text.Json.Nodes.JsonObject value;
        try
        {
            value =
                System.Text.Json.Nodes.JsonNode.Parse(resourceJson)
                    as System.Text.Json.Nodes.JsonObject
                ?? throw new ArgumentException(
                    "Health claim value must be a FHIR JSON object; provide a resource object.",
                    nameof(resourceJson)
                );
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ArgumentException(
                $"Health claim value is not valid JSON ({ex.Message}); provide a FHIR JSON object.",
                nameof(resourceJson),
                ex
            );
        }
        return value;
    }

    private static void StripHealthSourceMetadata(System.Text.Json.Nodes.JsonNode? value)
    {
        if (value is not System.Text.Json.Nodes.JsonObject resource)
            return;
        foreach (
            var property in new[]
            {
                "id",
                "meta",
                "subject",
                "patient",
                "informationSource",
                "asserter",
                "dateAsserted",
                "recordedDate",
                "reportOrigin",
                "primarySource",
            }
        )
            resource.Remove(property);
    }

    private static System.Text.Json.Nodes.JsonNode? CanonicalizeHealthJson(
        System.Text.Json.Nodes.JsonNode? value
    ) =>
        value switch
        {
            System.Text.Json.Nodes.JsonObject jsonObject => new System.Text.Json.Nodes.JsonObject(
                jsonObject
                    .OrderBy(property => property.Key, StringComparer.Ordinal)
                    .Select(property => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(
                        property.Key,
                        CanonicalizeHealthJson(property.Value)
                    ))
            ),
            System.Text.Json.Nodes.JsonArray jsonArray => new System.Text.Json.Nodes.JsonArray(
                jsonArray.Select(CanonicalizeHealthJson).ToArray()
            ),
            _ => value?.DeepClone(),
        };

    /// <summary>Stops one sourced claim by appending a lifecycle assertion and clearing its effective state.</summary>
    /// <param name="db">The core database context holding the claim.</param>
    /// <param name="claimId">The active claim to stop.</param>
    /// <param name="source">The source event that stopped the claim.</param>
    /// <param name="actorSubjectId">The person who recorded the stop, when known.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The appended stopped claim.</returns>
    /// <exception cref="InvalidOperationException">The claim is absent or already stopped.</exception>
    public static async Task<FactClaim> StopClaimAsync(
        CoreDbContext db,
        Guid claimId,
        string source,
        Guid? actorSubjectId = null,
        CancellationToken cancellationToken = default
    )
    {
        var current = await db.FactClaims.FirstOrDefaultAsync(
            c =>
                c.Id == claimId
                && c.ClaimStatus == "active"
                && !db.FactClaims.Any(stopped =>
                    stopped.SupersedesId == c.Id && stopped.ClaimStatus == "stopped"
                ),
            cancellationToken
        )
            ?? throw new InvalidOperationException(
                $"Active fact claim '{claimId}' was not found; refresh the claim and retry."
            );
        if (string.IsNullOrWhiteSpace(source) || source.Length > 500)
            throw new ArgumentException(
                "Stop source must contain 1 to 500 characters.",
                nameof(source)
            );
        current.IsEffective = false;
        var stopped = new FactClaim
        {
            HouseholdId = current.HouseholdId,
            SubjectId = current.SubjectId,
            Lens = current.Lens,
            FactKey = current.FactKey,
            Value = current.Value,
            SourceKind = current.SourceKind,
            ClaimType = current.ClaimType,
            ClaimStatus = "stopped",
            Source = source,
            ActorSubjectId = actorSubjectId,
            AssertedAt = DateTimeOffset.UtcNow,
            IsEffective = false,
            SupersedesId = current.Id,
        };
        db.FactClaims.Add(stopped);
        await db.SaveChangesAsync(cancellationToken);
        var audit = AuditContext.Current;
        db.AccessLog.Add(
            new AccessLogEntry
            {
                CallerPersonId = actorSubjectId,
                Actor = audit.Actor,
                SubjectId = current.SubjectId,
                Domain = current.Lens,
                Tool = "stop_fact_claim",
                Outcome = "allowed",
                Count = 1,
                Origin = audit.Origin,
                RequestId = audit.RequestId,
            }
        );
        await db.SaveChangesAsync(cancellationToken);
        return stopped;
    }

    /// <summary>Resolves an open conflict to one of its claims or a newly asserted correction.</summary>
    public static async Task ResolveAsync(
        CoreDbContext db,
        Guid conflictId,
        Guid selectedClaimId,
        Guid actorId,
        CancellationToken cancellationToken = default
    )
    {
        var conflict = await db.FactConflicts.FirstOrDefaultAsync(
            x => x.Id == conflictId && x.ResolvedAt == null,
            cancellationToken
        )
            ?? throw new InvalidOperationException(
                $"Open conflict '{conflictId}' was not found; list open conflicts and retry."
            );
        var selected = await db.FactClaims.FirstOrDefaultAsync(
            c =>
                c.Id == selectedClaimId
                && c.SubjectId == conflict.SubjectId
                && c.Lens == conflict.Lens
                && c.FactKey == conflict.FactKey
                && (c.Id == conflict.ExistingClaimId || c.Id == conflict.IncomingClaimId),
            cancellationToken
        )
            ?? throw new ArgumentException(
                "selectedClaimId must identify one of the two claims in this conflict.",
                nameof(selectedClaimId)
            );
        if (
            await db.FactClaims.AnyAsync(
                c => c.SupersedesId == selected.Id && c.ClaimStatus == "stopped",
                cancellationToken
            )
        )
            throw new ArgumentException(
                "The selected claim was stopped; choose the other source or enter a new value.",
                nameof(selectedClaimId)
            );
        var claims = await db
            .FactClaims.Where(c =>
                c.SubjectId == conflict.SubjectId
                && c.Lens == conflict.Lens
                && c.FactKey == conflict.FactKey
                && c.IsEffective
            )
            .ToListAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var claim in claims)
            claim.IsEffective = false;
        await db.SaveChangesAsync(cancellationToken);
        selected.IsEffective = true;
        selected.ClaimStatus = "active";
        conflict.ResolvedAt = DateTimeOffset.UtcNow;
        conflict.ResolvedBy = actorId;
        conflict.ResolvedClaimId = selected.Id;
        conflict.Resolution =
            selected.ClaimType == "correction" ? "keep-correction" : "accept-source";
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Resolves a conflict by recording a new household correction as the effective claim.</summary>
    public static async Task<FactClaim> ResolveWithCorrectionAsync(
        CoreDbContext db,
        Guid conflictId,
        string jsonValue,
        Guid actorId,
        CancellationToken cancellationToken = default
    )
    {
        var conflict = await db.FactConflicts.FirstOrDefaultAsync(
            x => x.Id == conflictId && x.ResolvedAt == null,
            cancellationToken
        )
            ?? throw new InvalidOperationException(
                $"Open conflict '{conflictId}' was not found; list open conflicts and retry."
            );
        var source = $"user-correction:{actorId}:{conflict.Id}:{Guid.NewGuid():N}";
        var asserted = await AssertAsync(
            db,
            conflict.HouseholdId,
            conflict.SubjectId,
            conflict.Lens,
            conflict.FactKey,
            jsonValue,
            "user",
            source,
            actorId,
            cancellationToken,
            "correction"
        );
        var effective = await db.FactClaims.FirstAsync(
            c => c.Id == asserted.Claim.Id,
            cancellationToken
        );
        conflict.ResolvedAt = DateTimeOffset.UtcNow;
        conflict.ResolvedBy = actorId;
        conflict.ResolvedClaimId = effective.Id;
        conflict.Resolution = "new-value";
        await db.SaveChangesAsync(cancellationToken);
        return effective;
    }

    /// <summary>
    /// Points claims at a renamed source identity so later assertions from the new identity count as the same source
    /// (an update) instead of a competing one (a conflict). Values, status and history are untouched; only the source
    /// text changes, as when two providers are merged and the old one stops existing.
    /// </summary>
    /// <param name="db">The core context; the caller owns its transaction.</param>
    /// <param name="householdId">The household that owns the claims.</param>
    /// <param name="lens">The Lens that owns the facts.</param>
    /// <param name="oldPrefix">The current start of the claim source identities to move.</param>
    /// <param name="newPrefix">The start the identities should have afterwards.</param>
    /// <param name="apply">True to rewrite the sources, false to only count the claims.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>How many claims had a source under the old prefix.</returns>
    public static async Task<int> RekeySourcesAsync(
        CoreDbContext db,
        Guid householdId,
        string lens,
        string oldPrefix,
        string newPrefix,
        bool apply,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrEmpty(oldPrefix) || string.IsNullOrEmpty(newPrefix))
            throw new ArgumentException(
                "Both source prefixes must be non-empty; pass the prefix that identifies the source being renamed.",
                nameof(oldPrefix)
            );
        var moving = db.FactClaims.Where(c =>
            c.HouseholdId == householdId && c.Lens == lens && c.Source.StartsWith(oldPrefix)
        );
        var matching = await moving.CountAsync(cancellationToken);
        if (apply && matching > 0)
            await moving.ExecuteUpdateAsync(
                u =>
                    u.SetProperty(
                        c => c.Source,
                        c => newPrefix + c.Source.Substring(oldPrefix.Length)
                    ),
                cancellationToken
            );
        return matching;
    }

    /// <summary>Appends a stopped status for a self-reported claim or user correction while retaining its assertion.</summary>
    public static async Task<FactClaim> StopSelfReportAsync(
        CoreDbContext db,
        Guid claimId,
        Guid actorId,
        CancellationToken cancellationToken = default
    )
    {
        var current = await db.FactClaims.FirstOrDefaultAsync(
            c =>
                c.Id == claimId
                && c.SourceKind == "user"
                && (c.ClaimType == "self_reported" || c.ClaimType == "correction")
                && c.ClaimStatus == "active",
            cancellationToken
        )
            ?? throw new InvalidOperationException(
                $"Current self-reported claim '{claimId}' was not found; search current claims and retry."
            );
        return await StopClaimAsync(
            db,
            current.Id,
            $"user-stop:{actorId}:{current.Id}:{Guid.NewGuid():N}",
            actorId,
            cancellationToken
        );
    }
}
