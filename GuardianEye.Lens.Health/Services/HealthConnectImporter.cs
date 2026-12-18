using System.Text;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Lens.Health.Services;

/// <summary>The result of committing a Health Connect batch.</summary>
/// <param name="IngestRunId">The Health Lens import run.</param>
/// <param name="Added">New observations.</param>
/// <param name="Updated">New versions of observations.</param>
/// <param name="Skipped">Observations already stored.</param>
public sealed record HealthConnectImportResult(
    Guid IngestRunId,
    int Added,
    int Updated,
    int Skipped
);

/// <summary>Validates and atomically writes phone summaries to the versioned Health Lens store.</summary>
/// <param name="healthFactory">The household Health Lens store.</param>
/// <param name="coreFactory">The household accounts and access rules.</param>
public sealed class HealthConnectImporter(
    IDbContextFactory<HealthDbContext> healthFactory,
    IDbContextFactory<CoreDbContext> coreFactory
)
{
    /// <summary>The audit tool and rate-limit policy name.</summary>
    public const string ImportName = "health-connect-import";

    /// <summary>The annual observation payload and request size ceiling in bytes.</summary>
    public const int MaximumBytes = 10 * 1024 * 1024;

    /// <summary>The maximum summaries accepted in one batch.</summary>
    public const int BatchLimit = 500;

    /// <summary>The maximum distinct stored versions per person per source calendar year.</summary>
    public const int AnnualLimit = 2500;
    private const string TrackerSource = "tracker";

    /// <summary>Commits a batch for the signed-in person or their active ward.</summary>
    /// <param name="sessionPerson">The person mapped to the authenticated session.</param>
    /// <param name="batch">The request body.</param>
    /// <param name="ct">The request cancellation token.</param>
    /// <returns>The committed import counters.</returns>
    /// <exception cref="ToolException">The batch is invalid or would exceed the annual limit.</exception>
    /// <exception cref="UnauthorizedAccessException">The caller cannot manage the selected person.</exception>
    public async Task<HealthConnectImportResult> ImportAsync(
        Guid sessionPerson,
        HealthConnectBatch batch,
        CancellationToken ct = default
    )
    {
        await using var core = await coreFactory.CreateDbContextAsync(ct);
        var caller = await HouseholdAccess.ResolveCallerAsync(core);
        var subjectId = batch.SubjectId ?? sessionPerson;
        var person = await core
            .DataSubjects.AsNoTracking()
            .SingleOrDefaultAsync(
                p => p.Id == sessionPerson && p.Kind == DataSubjectKind.Person,
                ct
            );
        if (
            caller.PersonId != sessionPerson
            || person is null
            || !await HouseholdAccess.CanManageAsync(core, sessionPerson, subjectId)
            || !await core.DataSubjects.AnyAsync(
                p =>
                    p.Id == subjectId
                    && p.HouseholdId == person.HouseholdId
                    && p.Kind == DataSubjectKind.Person,
                ct
            )
        )
        {
            await HouseholdAccess.WriteAccessLogAsync(
                core,
                caller,
                null,
                AccessService.Domain,
                ImportName,
                "denied",
                0
            );
            throw new UnauthorizedAccessException(
                "Health Connect upload was denied because the session cannot manage the selected person. Sign in as that person or their active guardian, then retry."
            );
        }

        if (
            batch.SourceSystem != "health_connect"
            || batch.BatchId == Guid.Empty
            || !HealthConnectMapping.ValidText(batch.CollectorVersion, 80)
        )
            throw new ToolException(
                "Health Connect requires sourceSystem health_connect, a nonempty UUID batchId, and a collectorVersion of 1–80 characters. Correct the batch metadata and retry."
            );
        if (batch.Items is not { Length: > 0 and <= BatchLimit } items)
            throw new ToolException(
                $"Health Connect batch has {batch.Items?.Length ?? 0} items. Send between 1 and {BatchLimit} summaries in each batch."
            );
        var proposed = items
            .Select((item, index) => HealthConnectMapping.Map(item, index, subjectId))
            .ToArray();
        var keys = proposed.Select(x => x.Id).ToArray();
        if (keys.Distinct().Count() != keys.Length)
            throw new ToolException(
                "Health Connect batch repeats a source key for the same kind and origin. Send one summary per source key and retry."
            );

        var batchHash = HealthConnectMapping.Hash(
            JsonSerializer.Serialize(new { batch.CollectorVersion, items })
        );
        var runKey = HealthConnectMapping.Hash($"health_connect:{subjectId:N}:{batch.BatchId:N}");
        var runId = new Guid(Convert.FromHexString(runKey[..32]));
        await using var db = await healthFactory.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize tracker writes and quota accounting, including the first provider creation.
        var lockKey = $"guardian-eye:tracker:{person.HouseholdId:N}";
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            ct
        );

        if (await db.IngestRuns.AnyAsync(r => r.Id == runId && r.SubjectId == subjectId, ct))
        {
            var previous = await db
                .ChangeLog.Where(r => r.RecordId == runId && r.Kind == "ingest_run")
                .Select(r => r.After)
                .SingleAsync(ct);
            using var log = JsonDocument.Parse(previous!);
            if (log.RootElement.GetProperty("batchHash").GetString() != batchHash)
                throw new ToolException(
                    "This Health Connect batch ID was already used for different summaries. Use a new batchId for changed content and retry."
                );
            return new HealthConnectImportResult(runId, 0, 0, items.Length);
        }

        var firstYear = Math.Max(1, proposed.Min(x => x.Start.Year) - 1);
        var lastYear = Math.Min(9999, proposed.Max(x => x.Start.Year) + 1);
        var first = new DateTimeOffset(firstYear, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var last = new DateTimeOffset(lastYear, 12, 31, 23, 59, 59, TimeSpan.Zero);
        var existing = await db
            .Resources.Where(r =>
                r.SubjectId == subjectId
                && r.SourceType == TrackerSource
                && r.ResourceType == "Observation"
                && (keys.Contains(r.FhirId) || (r.EffectiveAt >= first && r.EffectiveAt <= last))
            )
            .ToListAsync(ct);
        var usage = existing
            .GroupBy(SourceYear)
            .ToDictionary(
                g => g.Key,
                g =>
                    (
                        Count: g.Count(),
                        Bytes: g.Sum(r =>
                            (long)
                                Encoding.UTF8.GetByteCount(HealthConnectMapping.Compact(r.Resource))
                        )
                    )
            );
        var current = existing.Where(r => r.IsCurrent).ToDictionary(r => r.FhirId);
        var currentHashes = current.Values.Select(r => r.ContentHash).ToHashSet();
        var work = proposed
            .DistinctBy(item => item.ContentHash)
            .Select(item => (Item: item, Prior: current.GetValueOrDefault(item.Id)))
            .Where(x =>
                !currentHashes.Contains(x.Item.ContentHash)
                && !SameObservation(x.Prior?.Resource, x.Item.Raw)
            )
            .ToList();

        foreach (var additions in work.GroupBy(x => x.Item.Start.Year))
        {
            var (count, bytes) = usage.GetValueOrDefault(additions.Key);
            var incomingBytes = additions.Sum(x => (long)Encoding.UTF8.GetByteCount(x.Item.Raw));
            if (count + additions.Count() > AnnualLimit || bytes + incomingBytes > MaximumBytes)
                throw new ToolException(
                    $"Health Connect batch would exceed the {additions.Key} annual limit. Stored: {count} observations and {bytes} bytes. "
                        + $"This batch adds {additions.Count()} observations and {incomingBytes} bytes. Limits: {AnnualLimit} observations and {MaximumBytes} bytes. "
                        + "Select fewer summaries or a different source year and retry."
                );
        }

        var now = DateTimeOffset.UtcNow;
        var provider = await db.Providers.SingleOrDefaultAsync(
            p => p.HouseholdId == person.HouseholdId && p.Name == "Health Connect",
            ct
        );
        if (provider is null)
        {
            provider = new Provider
            {
                HouseholdId = person.HouseholdId,
                Name = "Health Connect",
                Kind = "Phone tracker",
            };
            db.Providers.Add(provider);
        }
        var updated = work.Count(x => x.Prior is not null);
        var run = new IngestRun
        {
            Id = runId,
            HouseholdId = person.HouseholdId,
            SubjectId = subjectId,
            ProviderId = provider.Id,
            Actor = caller.Login,
            MapperVersion = HealthConnectMapping.Mapper,
            StartedAt = now,
            FinishedAt = now,
            Outcome = "completed",
            Added = work.Count - updated,
            Updated = updated,
            Skipped = items.Length - work.Count,
        };
        db.IngestRuns.Add(run);
        var hashes = existing.Select(r => r.ContentHash).ToHashSet();
        foreach (var (item, prior) in work)
        {
            var resource = new HealthResource
            {
                HouseholdId = person.HouseholdId,
                SubjectId = subjectId,
                ProviderId = provider.Id,
                IngestRunId = run.Id,
                ResourceType = "Observation",
                FhirId = item.Id,
                Resource = item.Raw,
                SourceKind = "provider",
                SourceType = TrackerSource,
                SourceRecordId = item.SourceKey,
                Code = item.Kind,
                CodeSystem = HealthConnectMapping.System,
                Display = item.Display,
                EffectiveAt = item.Start.ToUniversalTime(),
                AssertedAt = item.End.ToUniversalTime(),
                IngestedAt = now,
                Sensitivity = provider.DefaultSensitivity,
                MappingVersion = HealthConnectMapping.Mapper,
            };
            if (prior is not null)
            {
                resource.Version = HealthImporter.Supersede(prior, now);
                resource.Sensitivity = Sensitivity.Max(prior.Sensitivity, resource.Sensitivity);
            }
            // A new correction may return to an earlier value while retaining that earlier version.
            resource.ContentHash = hashes.Add(item.ContentHash)
                ? item.ContentHash
                : HealthConnectMapping.Hash($"{item.ContentHash}:{runId:N}");
            db.Resources.Add(resource);
            AddAudit(
                db,
                person.HouseholdId,
                subjectId,
                resource.Id,
                "Observation",
                JsonSerializer.Serialize(new { run.Id, resource.Version })
            );
        }
        AddAudit(
            db,
            person.HouseholdId,
            subjectId,
            run.Id,
            "ingest_run",
            JsonSerializer.Serialize(
                new
                {
                    batchHash,
                    batch.CollectorVersion,
                    run.Added,
                    run.Updated,
                    run.Skipped,
                }
            )
        );
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new HealthConnectImportResult(run.Id, run.Added, run.Updated, run.Skipped);
    }

    private static int SourceYear(HealthResource row)
    {
        using var doc = JsonDocument.Parse(row.Resource);
        return doc
            .RootElement.GetProperty("effectivePeriod")
            .GetProperty("start")
            .GetDateTimeOffset()
            .Year;
    }

    private static bool SameObservation(string? previous, string next)
    {
        if (previous is null)
            return false;
        using var old = JsonDocument.Parse(previous);
        using var replacement = JsonDocument.Parse(next);
        return JsonElement.DeepEquals(old.RootElement, replacement.RootElement);
    }

    private static void AddAudit(
        HealthDbContext db,
        Guid household,
        Guid subject,
        Guid record,
        string kind,
        string summary
    )
    {
        var identity = AuditContext.Current;
        db.ChangeLog.Add(
            new HealthChangeLogEntry
            {
                HouseholdId = household,
                SubjectId = subject,
                RecordId = record,
                Kind = kind,
                Action = "import",
                Actor = identity.Actor,
                Origin = identity.Origin,
                RequestId = identity.RequestId,
                After = summary,
            }
        );
    }
}
