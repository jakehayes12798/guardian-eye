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
        var replay = await db.FactClaims.FirstOrDefaultAsync(
            c =>
                c.HouseholdId == householdId
                && c.SubjectId == subjectId
                && c.Lens == lens
                && c.FactKey == factKey
                && c.Source == source
                && c.SourceDocumentId == sourceDocumentId
                && c.Value == jsonValue
                && !db.FactClaims.Any(stopped =>
                    stopped.SupersedesId == c.Id && stopped.ClaimStatus == "stopped"
                ),
            cancellationToken
        );
        if (replay is not null)
            return (replay, null);
        var current = await db.FactClaims.FirstOrDefaultAsync(
            c =>
                c.HouseholdId == householdId
                && c.SubjectId == subjectId
                && c.Lens == lens
                && c.FactKey == factKey
                && c.IsEffective,
            cancellationToken
        );
        var competingUser =
            sourceKind == "user"
                ? null
                : await db.FactClaims.FirstOrDefaultAsync(
                    c =>
                        c.HouseholdId == householdId
                        && c.SubjectId == subjectId
                        && c.Lens == lens
                        && c.FactKey == factKey
                        && c.SourceKind == "user"
                        && c.ClaimType == "self_reported"
                        && c.ClaimStatus == "active"
                        && c.Value != jsonValue
                        && !db.FactClaims.Any(stopped =>
                            stopped.SupersedesId == c.Id && stopped.ClaimStatus == "stopped"
                        ),
                    cancellationToken
                );
        var sameSource =
            current is not null && current.SourceKind == sourceKind && current.Source == source;
        var reactivating = current?.ClaimStatus == "stopped" && claimType == "self_reported";
        var assertionTime = assertedAt ?? DateTimeOffset.UtcNow;
        var newerImport =
            current is not null
            && sourceKind != "user"
            && current.SourceKind != "user"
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
        if (competingUser is not null)
            incoming.IsEffective = false;
        db.FactClaims.Add(incoming);
        FactConflict? conflict = null;
        if (current is not null)
        {
            if (incoming.IsEffective)
                current.IsEffective = false;
            else if (competingUser is not null || current.Value != incoming.Value)
            {
                conflict = new FactConflict
                {
                    HouseholdId = householdId,
                    SubjectId = subjectId,
                    Lens = lens,
                    FactKey = factKey,
                    ExistingClaimId = (competingUser ?? current).Id,
                    IncomingClaimId = incoming.Id,
                };
                db.FactConflicts.Add(conflict);
            }
        }
        else if (competingUser is not null)
        {
            conflict = new FactConflict
            {
                HouseholdId = householdId,
                SubjectId = subjectId,
                Lens = lens,
                FactKey = factKey,
                ExistingClaimId = competingUser.Id,
                IncomingClaimId = incoming.Id,
            };
            db.FactConflicts.Add(conflict);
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

    /// <summary>Resolves an open conflict to one of its claims or a newly asserted correction.</summary>
    public static async Task ResolveAsync(
        CoreDbContext db,
        Guid conflictId,
        Guid selectedClaimId,
        Guid actorId,
        CancellationToken cancellationToken = default
    )
    {
        var conflict =
            await db.FactConflicts.FirstOrDefaultAsync(
                x => x.Id == conflictId && x.ResolvedAt == null,
                cancellationToken
            )
            ?? throw new InvalidOperationException(
                $"Open conflict '{conflictId}' was not found; list open conflicts and retry."
            );
        var selected =
            await db.FactClaims.FirstOrDefaultAsync(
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
        foreach (var claim in claims)
            claim.IsEffective = false;
        selected.IsEffective = true;
        conflict.ResolvedAt = DateTimeOffset.UtcNow;
        conflict.ResolvedBy = actorId;
        conflict.ResolvedClaimId = selected.Id;
        conflict.Resolution =
            selected.ClaimType == "correction" ? "keep-correction" : "accept-source";
        await db.SaveChangesAsync(cancellationToken);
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
        var conflict =
            await db.FactConflicts.FirstOrDefaultAsync(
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

    /// <summary>Appends a stopped status for a self-reported claim while retaining the original assertion.</summary>
    public static async Task<FactClaim> StopSelfReportAsync(
        CoreDbContext db,
        Guid claimId,
        Guid actorId,
        CancellationToken cancellationToken = default
    )
    {
        var current =
            await db.FactClaims.FirstOrDefaultAsync(
                c =>
                    c.Id == claimId
                    && c.SourceKind == "user"
                    && c.ClaimType == "self_reported"
                    && c.ClaimStatus == "active",
                cancellationToken
            )
            ?? throw new InvalidOperationException(
                $"Current self-reported claim '{claimId}' was not found; search current claims and retry."
            );
        current.IsEffective = false;
        var stopped = new FactClaim
        {
            HouseholdId = current.HouseholdId,
            SubjectId = current.SubjectId,
            Lens = current.Lens,
            FactKey = current.FactKey,
            Value = current.Value,
            SourceKind = "user",
            ClaimType = "self_reported",
            ClaimStatus = "stopped",
            Source = $"user-stop:{actorId}:{current.Id}:{Guid.NewGuid():N}",
            ActorSubjectId = actorId,
            IsEffective = false,
            SupersedesId = current.Id,
        };
        db.FactClaims.Add(stopped);
        await db.SaveChangesAsync(cancellationToken);
        return stopped;
    }
}
