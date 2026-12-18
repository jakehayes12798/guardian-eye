using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Gateway;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using Hl7.Fhir.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using Claim = System.Security.Claims.Claim;
using Task = System.Threading.Tasks.Task;

namespace GuardianEye.Tests;

/// <summary>Verifies the phone summary boundary and the versioned Health Lens write path.</summary>
[Collection("db")]
public sealed class HealthConnectTests(DbFixture fx)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static HealthConnectItem Steps =>
        new(
            "steps",
            "example-day",
            "example.synthetic.tracker",
            "2025-01-01T00:00:00+05:30",
            "2025-01-02T00:00:00+05:30",
            new HealthConnectQuantity(225, "steps"),
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );

    private static HealthConnectBatch Batch(params HealthConnectItem[] items) =>
        new("health_connect", "test-1", Guid.NewGuid(), null, items);

    private static DefaultHttpContext Request(
        string json = "{}",
        string access = "write",
        string subject = "test"
    )
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("iss", "https://test.example/"),
                        new Claim("sub", subject),
                        new Claim("native_session", "test-" + Guid.NewGuid().ToString("N")),
                        new Claim(GatewayPolicy.AccessClaim, access),
                    ],
                    "test"
                )
            ),
        };
        context.Request.Scheme = "https";
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        context.Request.ContentLength = context.Request.Body.Length;
        return context;
    }

    /// <summary>All four supported summaries validate against base FHIR R4 and preserve source coding and offsets.</summary>
    [Fact]
    public void Summary_mapping_produces_valid_r4_observations()
    {
        var samples = new[]
        {
            Steps,
            Steps with
            {
                Kind = "sleep",
                Total = new(420, "min"),
            },
            Steps with
            {
                Kind = "heart_rate",
                Total = null,
                Mean = new(71, "bpm"),
                Resting = new(60, "bpm"),
            },
            Steps with
            {
                Kind = "workout",
                Total = new(30, "min"),
                Distance = new(2, "km"),
                Activity = new("urn:example:activity", "synthetic-walk", "Example activity"),
            },
        };
        foreach (var item in samples)
        {
            var mapped = HealthConnectMapping.Map(item, 0, Guid.NewGuid());
            var observation = Assert.IsType<Observation>(FhirR4.Parse(mapped.Raw));
            var validation = FhirR4.Validate(observation);
            Assert.True(
                validation.Success,
                string.Join(" | ", validation.Issue.Select(i => i.Diagnostics))
            );
            Assert.Equal(item.Start, Assert.IsType<Period>(observation.Effective).Start);
            Assert.Equal(item.End, Assert.IsType<Period>(observation.Effective).End);
            Assert.Equal(item.DataOrigin, observation.Identifier[1].Value);
        }
        var workout = Assert.IsType<Observation>(
            FhirR4.Parse(HealthConnectMapping.Map(samples[3], 0, Guid.NewGuid()).Raw)
        );
        Assert.DoesNotContain(workout.Component, c => c.Code.Text == "energy");
        Assert.Contains(workout.Component, c =>
            c.Value is CodeableConcept concept && concept.Coding.Single().Code == "synthetic-walk"
        );
    }

    /// <summary>Malformed measurements and fields are rejected with the indexed cause and a retry step.</summary>
    [Fact]
    public void Invalid_summary_reports_the_item_and_cause()
    {
        foreach (
            var (item, text) in new (HealthConnectItem?, string)[]
            {
                (null, "item is null"),
                (Steps with { Kind = "raw" }, "kind"),
                (Steps with { SourceKey = "" }, "sourceKey"),
                (Steps with { DataOrigin = "not a package" }, "dataOrigin"),
                (Steps with { Start = "2025-01-01T00:00:00" }, "explicit offsets"),
                (Steps with { End = Steps.Start }, "ordered"),
                (Steps with { Total = null }, "require a total"),
                (Steps with { Minimum = new(60, "bpm") }, "heart_rate"),
                (Steps with { Kind = "heart_rate", Total = null }, "at least one"),
                (Steps with { Distance = new(1, "km") }, "only workouts"),
                (Steps with { Kind = "workout" }, "activity system"),
                (Steps with { Total = new(-1, "steps") }, "nonnegative"),
                (Steps with { Total = new(1, "km") }, "unit"),
                (Steps with { Total = new(1.2m, "steps") }, "whole number"),
            }
        )
        {
            var error = Assert.Throws<ToolException>(() =>
                HealthConnectMapping.Map(item, 2, Guid.NewGuid())
            );
            Assert.Contains("item 3", error.Message);
            Assert.Contains(text, error.Message);
            Assert.Contains("resend", error.Message);
        }
    }

    /// <summary>The HTTP handler requires HTTPS, an active native write session, and bounded known JSON fields.</summary>
    [Fact]
    public async Task Endpoint_rejects_invalid_requests_before_import()
    {
        var http = Request();
        var session = new MobileSession(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        async Task Check(int status)
        {
            var result = await HealthConnectEndpoint.ImportAsync(http, null!);
            Assert.Equal(status, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        }
        await Check(401);
        http.Features.Set(session);
        http.Request.Scheme = "http";
        await Check(400);
        http = Request(access: "read");
        http.Features.Set(session);
        await Check(403);
        http = Request("""{"items":[{"routes":[{}]}]}""");
        http.Features.Set(session);
        await Check(400);
        http.Request.ContentType = "text/plain";
        await Check(415);
        http.Request.ContentType = "application/json";
        http.Request.ContentLength = HealthConnectImporter.MaximumBytes + 1L;
        await Check(413);
    }

    /// <summary>Retrying a batch is idempotent and a changed observation keeps its earlier version and audit trail.</summary>
    [DbFact]
    public async Task Retry_and_correction_preserve_the_original_observation_and_run()
    {
        var owner = fx.NewPerson();
        var importer = fx.Get<HealthConnectImporter>();
        var batch = Batch(Steps);
        using var _ = DbFixture.As(owner.Login);
        var results = await Task.WhenAll(
            importer.ImportAsync(owner.Id, batch),
            importer.ImportAsync(owner.Id, batch)
        );
        Assert.Equal(1, results.Sum(r => r.Added));
        Assert.Equal(1, results.Sum(r => r.Skipped));
        Assert.Equal(results[0].IngestRunId, results[1].IngestRunId);
        var repeated = await importer.ImportAsync(
            owner.Id,
            Batch(Steps with { SourceKey = "restored-id" })
        );
        Assert.Equal(1, repeated.Skipped);
        var changed = Steps with { Total = new HealthConnectQuantity(250, "steps") };
        await Assert.ThrowsAsync<ToolException>(() =>
            importer.ImportAsync(owner.Id, batch with { Items = [changed] })
        );
        var correction = await importer.ImportAsync(owner.Id, Batch(changed));
        Assert.Equal(1, correction.Updated);
        var oldRetry = await importer.ImportAsync(owner.Id, batch);
        Assert.Equal(1, oldRetry.Skipped);

        await using var db = fx.Health();
        var rows = await db
            .Resources.Where(r => r.SubjectId == owner.Id)
            .OrderBy(r => r.Version)
            .ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.False(rows[0].IsCurrent);
        Assert.True(rows[1].IsCurrent);
        Assert.Equal(
            225m,
            Assert
                .IsType<Quantity>(Assert.IsType<Observation>(FhirR4.Parse(rows[0].Resource)).Value)
                .Value
        );
        Assert.Equal(
            250m,
            Assert
                .IsType<Quantity>(Assert.IsType<Observation>(FhirR4.Parse(rows[1].Resource)).Value)
                .Value
        );
        Assert.Equal(Steps.SourceKey, rows[1].SourceRecordId);
        Assert.Equal(correction.IngestRunId, rows[1].IngestRunId);
        Assert.True(rows[1].IngestedAt > rows[1].EffectiveAt);
        Assert.Equal(3, await db.IngestRuns.CountAsync(r => r.SubjectId == owner.Id));
        Assert.Equal(
            2,
            await db.ChangeLog.CountAsync(r => r.SubjectId == owner.Id && r.Kind == "Observation")
        );
    }

    /// <summary>Only self or an active guardian can write, and a Health share grants only read access.</summary>
    [DbFact]
    public async Task Guardian_can_upload_for_ward_but_unrelated_or_shared_member_cannot()
    {
        var owner = fx.NewPerson();
        var guardian = fx.NewPerson();
        var viewer = fx.NewPerson();
        var importer = fx.Get<HealthConnectImporter>();
        var tools = fx.Get<HealthTools>();
        var batch = Batch(Steps) with { SubjectId = owner.Id };
        await using (var core = fx.Core())
        {
            core.Guardianships.Add(
                new GuardianEye.Data.Guardianship
                {
                    HouseholdId = fx.HouseholdId,
                    GuardianId = guardian.Id,
                    ChildId = owner.Id,
                    StartsOn = DateOnly.FromDateTime(DateTime.UtcNow),
                }
            );
            await core.SaveChangesAsync();
        }
        using (DbFixture.As(guardian.Login))
        {
            Assert.Equal(1, (await importer.ImportAsync(guardian.Id, batch)).Added);
            Assert.Contains("Daily steps", await tools.SearchHealthRecords(owner.Name));
        }
        using (DbFixture.As(viewer.Login))
        {
            await Assert.ThrowsAsync<McpException>(() => tools.SearchHealthRecords(owner.Name));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                importer.ImportAsync(viewer.Id, batch)
            );
        }
        using (DbFixture.As(owner.Login))
            await tools.ShareHealthData(viewer.Name);
        using (DbFixture.As(viewer.Login))
        {
            Assert.Contains("Daily steps", await tools.SearchHealthRecords(owner.Name));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                importer.ImportAsync(viewer.Id, batch)
            );
        }
    }

    /// <summary>The endpoint uses the session result and refuses a revoked native session before reading any data.</summary>
    [DbFact]
    public async Task Revoked_session_cannot_upload()
    {
        var owner = fx.NewPerson();
        var http = Request(
            JsonSerializer.Serialize(Batch(Steps), Json),
            subject: owner.Login["https://test.example/|".Length..]
        );
        await using var core = fx.Core();
        var session = Assert.IsType<MobileSession>(
            await MobileSession.CheckAsync(core, http.User, "native_session", "android", default)
        );
        http.Features.Set(session);
        var importer = fx.Get<HealthConnectImporter>();
        var accepted = await HealthConnectEndpoint.ImportAsync(http, importer);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(accepted).StatusCode);
        await new MobileDevices(
            fx.Get<IDbContextFactory<CoreDbContext>>(),
            new HttpContextAccessor { HttpContext = http }
        ).RevokeDevice(session.Id, default);
        http.Features.Set(
            await MobileSession.CheckAsync(core, http.User, "native_session", "android", default)
        );
        var rejected = await HealthConnectEndpoint.ImportAsync(
            http,
            fx.Get<HealthConnectImporter>()
        );
        Assert.Equal(401, Assert.IsAssignableFrom<IStatusCodeHttpResult>(rejected).StatusCode);
    }

    /// <summary>Count and size limits reject the entire batch, including summaries from a different year.</summary>
    [DbFact]
    public async Task Annual_quota_rejects_whole_batch()
    {
        foreach (var bytes in new[] { false, true })
        {
            var owner = fx.NewPerson();
            await using var db = fx.Health();
            // The source year is 2025 even though the start instant in UTC is in 2024.
            var raw = HealthConnectMapping.Map(Steps, 0, owner.Id).Raw;
            if (bytes)
                raw =
                    raw[..^1]
                    + ",\"text\":\""
                    + new string('x', HealthConnectImporter.MaximumBytes)
                    + "\"}";
            var count = bytes ? 1 : HealthConnectImporter.AnnualLimit;
            db.Resources.AddRange(
                Enumerable
                    .Range(0, count)
                    .Select(i => new HealthResource
                    {
                        HouseholdId = fx.HouseholdId,
                        SubjectId = owner.Id,
                        ResourceType = "Observation",
                        SourceType = "tracker",
                        Resource = raw,
                        FhirId = "seed-" + i,
                        EffectiveAt = DateTimeOffset.Parse(Steps.Start!).ToUniversalTime(),
                        ContentHash = HealthConnectMapping.Hash("test-seed-" + i),
                    })
            );
            await db.SaveChangesAsync();
            using var _ = DbFixture.As(owner.Login);
            var acrossYears = Steps with
            {
                SourceKey = "next-year",
                Start = "2026-01-01T00:00:00Z",
                End = "2026-01-02T00:00:00Z",
            };
            var error = await Assert.ThrowsAsync<ToolException>(() =>
                fx.Get<HealthConnectImporter>().ImportAsync(owner.Id, Batch(acrossYears, Steps))
            );
            Assert.Contains($"2025 annual limit. Stored: {count} observations", error.Message);
            Assert.Contains(HealthConnectImporter.MaximumBytes.ToString(), error.Message);
            Assert.Contains("retry", error.Message);
            Assert.Equal(count, await db.Resources.CountAsync(r => r.SubjectId == owner.Id));
            Assert.False(await db.IngestRuns.AnyAsync(r => r.SubjectId == owner.Id));
            Assert.False(await db.ChangeLog.AnyAsync(r => r.SubjectId == owner.Id));
        }
    }
}
