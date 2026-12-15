using System.Text.Json;
using GuardianEye.Lens.Health;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace GuardianEye.Tests;

/// <summary>Adding, merging and deleting providers through the local tools. Fixtures are synthetic.</summary>
[Collection("db")]
public class ProviderMaintenanceTests(DbFixture fx)
{
    private HealthTools Tools => fx.Get<HealthTools>();

    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<Provider> NewProvider(
        string label,
        string sensitivity = Sensitivity.Standard
    )
    {
        await using var db = fx.Health();
        var p = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = $"{label} {Tag()}",
            Kind = "Health system (test fixture)",
            DefaultSensitivity = sensitivity,
        };
        db.Providers.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    private async Task Use(
        Guid person,
        Provider provider,
        bool connect = true,
        string? resourceId = null
    )
    {
        await using var db = fx.Health();
        var fhirId = resourceId ?? Guid.NewGuid().ToString("N");
        db.Resources.Add(
            new HealthResource
            {
                HouseholdId = fx.HouseholdId,
                SubjectId = person,
                ProviderId = provider.Id,
                ResourceType = "Observation",
                FhirId = fhirId,
                Resource = JsonSerializer.Serialize(
                    new { resourceType = "Observation", id = fhirId }
                ),
                Display = "Synthetic observation",
                ContentHash = Guid.NewGuid().ToString("N"),
                MappingVersion = "test-v1",
            }
        );
        db.IngestRuns.Add(
            new IngestRun
            {
                HouseholdId = fx.HouseholdId,
                SubjectId = person,
                ProviderId = provider.Id,
            }
        );
        if (connect)
            db.HealthConnections.Add(
                new HealthConnection
                {
                    HouseholdId = fx.HouseholdId,
                    SubjectId = person,
                    ProviderId = provider.Id,
                    FhirBase = "https://fhir.example.org/R4",
                    PatientFhirId = "p",
                    RefreshTokenSecretId = "secret-" + Guid.NewGuid(),
                }
            );
        await db.SaveChangesAsync();
    }

    private async Task<(int Resources, int Runs, int Connections)> CountsFor(Provider provider)
    {
        await using var db = fx.Health();
        return (
            await db.Resources.CountAsync(r => r.ProviderId == provider.Id),
            await db.IngestRuns.CountAsync(r => r.ProviderId == provider.Id),
            await db.HealthConnections.CountAsync(c => c.ProviderId == provider.Id)
        );
    }

    private async Task<bool> Exists(Provider provider)
    {
        await using var db = fx.Health();
        return await db.Providers.AnyAsync(p => p.Id == provider.Id);
    }

    [DbFact]
    public async Task A_merge_reports_the_plan_and_changes_nothing_until_confirmed()
    {
        var me = fx.NewPerson();
        var duplicate = await NewProvider("Merge duplicate");
        var keep = await NewProvider("Merge keeper");
        await Use(me.Id, duplicate);
        using var _ = DbFixture.As(me.Login);

        using var plan = JsonDocument.Parse(
            await Tools.MergeHealthProviders(duplicate.Name, keep.Name)
        );

        Assert.False(plan.RootElement.GetProperty("merged").GetBoolean());
        Assert.Equal(1, plan.RootElement.GetProperty("records").GetInt32());
        Assert.Equal(1, plan.RootElement.GetProperty("syncRuns").GetInt32());
        Assert.Equal(1, plan.RootElement.GetProperty("connections").GetInt32());
        Assert.True(await Exists(duplicate));
        Assert.Equal((1, 1, 1), await CountsFor(duplicate));
        Assert.Equal((0, 0, 0), await CountsFor(keep));
    }

    [DbFact]
    public async Task A_confirmed_merge_moves_everything_removes_the_duplicate_and_never_lowers_sensitivity()
    {
        var me = fx.NewPerson();
        var duplicate = await NewProvider("Merge sensitive duplicate", Sensitivity.Sensitive);
        var keep = await NewProvider("Merge standard keeper");
        await Use(me.Id, duplicate);
        using var _ = DbFixture.As(me.Login);

        using var done = JsonDocument.Parse(
            await Tools.MergeHealthProviders(duplicate.Id.ToString(), keep.Name, confirm: true)
        );

        Assert.True(done.RootElement.GetProperty("merged").GetBoolean());
        Assert.False(await Exists(duplicate));
        Assert.Equal((1, 1, 1), await CountsFor(keep));
        await using var db = fx.Health();
        Assert.Equal(
            Sensitivity.Sensitive,
            (await db.Providers.AsNoTracking().SingleAsync(p => p.Id == keep.Id)).DefaultSensitivity
        );
    }

    [DbFact]
    public async Task A_merge_is_refused_when_both_providers_connect_the_same_person()
    {
        var me = fx.NewPerson();
        var duplicate = await NewProvider("Clash duplicate");
        var keep = await NewProvider("Clash keeper");
        await Use(me.Id, duplicate);
        await Use(me.Id, keep);
        using var _ = DbFixture.As(me.Login);

        var error = await Assert.ThrowsAsync<McpException>(() =>
            Tools.MergeHealthProviders(duplicate.Name, keep.Name, confirm: true)
        );

        Assert.Contains("same 1 person(s)", error.Message);
        Assert.Contains("Nothing was changed", error.Message);
        Assert.True(await Exists(duplicate));
        Assert.Equal((1, 1, 1), await CountsFor(duplicate));
    }

    /// <summary>Preview and confirmation require management of everyone affected, including the kept provider's subjects.</summary>
    [DbFact]
    public async Task Merge_hides_usage_and_audits_denials_for_both_providers()
    {
        var caller = fx.NewPerson();
        var other = fx.NewPerson();
        var own = await NewProvider("Caller clinic");
        var foreign = await NewProvider("Other clinic");
        await Use(caller.Id, own, connect: false);
        await Use(other.Id, foreign, connect: false);
        using var _ = DbFixture.As(caller.Login);

        foreach (var (source, target) in new[] { (own, foreign), (foreign, own) })
        foreach (var confirm in new[] { false, true })
        {
            var error = await Assert.ThrowsAsync<McpException>(() =>
                Tools.MergeHealthProviders(source.Id.ToString(), target.Id.ToString(), confirm)
            );
            Assert.Contains("Only a person or their active guardian", error.Message);
            Assert.DoesNotContain(other.Name, error.Message);
            Assert.DoesNotContain(foreign.Name, error.Message);
        }
        var delete = await Assert.ThrowsAsync<McpException>(() =>
            Tools.DeleteHealthProvider(foreign.Id.ToString(), confirm: false)
        );
        Assert.Contains("Only a person or their active guardian", delete.Message);
        Assert.DoesNotContain(foreign.Name, delete.Message);

        await using var core = fx.Core();
        Assert.Equal(
            4,
            await core.AccessLog.CountAsync(entry =>
                entry.CallerPersonId == caller.Id
                && entry.SubjectId == other.Id
                && entry.Tool == "merge_health_providers"
                && entry.Outcome == "denied"
                && entry.Count == 0
            )
        );
        Assert.True(
            await core.AccessLog.AnyAsync(entry =>
                entry.CallerPersonId == caller.Id
                && entry.SubjectId == other.Id
                && entry.Tool == "delete_health_provider"
                && entry.Outcome == "denied"
                && entry.Count == 0
            )
        );
        Assert.Equal((1, 1, 0), await CountsFor(own));
        Assert.Equal((1, 1, 0), await CountsFor(foreign));
    }

    /// <summary>Overlapping resource histories are rejected even for providers without portal connections.</summary>
    [DbFact]
    public async Task Merge_refuses_overlapping_resource_histories_without_moving_records()
    {
        var me = fx.NewPerson();
        var duplicate = await NewProvider("Overlapping duplicate");
        var keep = await NewProvider("Overlapping keeper");
        await Use(me.Id, duplicate, connect: false, resourceId: "synthetic-shared");
        await Use(me.Id, keep, connect: false, resourceId: "synthetic-shared");
        using var _ = DbFixture.As(me.Login);
        foreach (var confirm in new[] { false, true })
        {
            var error = await Assert.ThrowsAsync<McpException>(() =>
                Tools.MergeHealthProviders(duplicate.Name, keep.Name, confirm)
            );
            Assert.Contains("overlapping resource histories", error.Message);
            Assert.Contains("Nothing was changed", error.Message);
        }
        Assert.True(await Exists(duplicate));
        Assert.Equal((1, 1, 0), await CountsFor(duplicate));
        Assert.Equal((1, 1, 0), await CountsFor(keep));
    }

    [DbFact]
    public async Task A_provider_cannot_be_merged_into_itself_and_an_unknown_one_lists_close_names()
    {
        var me = fx.NewPerson();
        var keep = await NewProvider("Self merge");
        using var _ = DbFixture.As(me.Login);

        var same = await Assert.ThrowsAsync<McpException>(() =>
            Tools.MergeHealthProviders(keep.Name, keep.Id.ToString(), confirm: true)
        );
        Assert.Contains("same provider", same.Message);

        var unknown = await Assert.ThrowsAsync<McpException>(() =>
            Tools.MergeHealthProviders("Zzqxv Nonexistent Organization", keep.Name)
        );
        Assert.Contains("Zzqxv Nonexistent Organization", unknown.Message);
    }

    [DbFact]
    public async Task A_provider_in_use_is_not_deleted_and_an_unused_one_goes_only_on_confirm()
    {
        var me = fx.NewPerson();
        var inUse = await NewProvider("Delete in use");
        var unused = await NewProvider("Delete unused");
        await Use(me.Id, inUse, connect: false);
        using var _ = DbFixture.As(me.Login);

        var refused = await Assert.ThrowsAsync<McpException>(() =>
            Tools.DeleteHealthProvider(inUse.Name, confirm: true)
        );
        Assert.Contains("is in use", refused.Message);
        Assert.Contains("merge_health_providers", refused.Message);
        Assert.True(await Exists(inUse));

        using var preview = JsonDocument.Parse(await Tools.DeleteHealthProvider(unused.Name));
        Assert.False(preview.RootElement.GetProperty("deleted").GetBoolean());
        Assert.True(await Exists(unused));

        using var done = JsonDocument.Parse(
            await Tools.DeleteHealthProvider(unused.Id.ToString(), confirm: true)
        );
        Assert.True(done.RootElement.GetProperty("deleted").GetBoolean());
        Assert.False(await Exists(unused));
    }

    [DbFact]
    public async Task Adding_a_name_that_differs_only_in_punctuation_reuses_the_provider_and_close_names_are_listed()
    {
        var me = fx.NewPerson();
        var tag = Tag();
        using var _ = DbFixture.As(me.Login);

        using var first = JsonDocument.Parse(
            await Tools.AddHealthProvider($"Reuse Clinic, Inc. {tag}", "Clinic")
        );
        using var again = JsonDocument.Parse(
            await Tools.AddHealthProvider($"reuse clinic inc {tag}")
        );
        Assert.True(first.RootElement.GetProperty("created").GetBoolean());
        Assert.False(again.RootElement.GetProperty("created").GetBoolean());
        Assert.Equal(
            first.RootElement.GetProperty("id").GetGuid(),
            again.RootElement.GetProperty("id").GetGuid()
        );

        await Tools.AddHealthProvider($"Beacon Family Medicine {tag}", "Clinic");
        using var close = JsonDocument.Parse(
            await Tools.AddHealthProvider($"Beacon Family Medicine {tag} Associates", "Clinic")
        );
        Assert.True(close.RootElement.GetProperty("created").GetBoolean());
        var similar = close.RootElement.GetProperty("similarExisting").EnumerateArray().ToList();
        Assert.Contains(similar, s =>
            s.GetProperty("name").GetString() == $"Beacon Family Medicine {tag}"
        );
    }

    [DbFact]
    public async Task A_bad_sensitivity_or_empty_name_says_what_to_fix()
    {
        var me = fx.NewPerson();
        using var _ = DbFixture.As(me.Login);

        var sensitivity = await Assert.ThrowsAsync<McpException>(() =>
            Tools.AddHealthProvider("Valid Name", defaultSensitivity: "secret")
        );
        Assert.Contains("'secret'", sensitivity.Message);
        Assert.Contains("'standard' or 'sensitive'", sensitivity.Message);

        var name = await Assert.ThrowsAsync<McpException>(() => Tools.AddHealthProvider("  "));
        Assert.Contains("needs a name", name.Message);
    }
}
