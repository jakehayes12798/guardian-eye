using System.Text.Json;
using GuardianEye.Lens.Health.Tools;

namespace GuardianEye.Tests;

/// <summary>Database integration checks for the self-reported Health Lens write flow.</summary>
[Collection("db")]
public class SelfReportedHealthTests(DbFixture fixture)
{
    /// <summary>Guardian reports retain the reporter, deduplicate, enforce guardian access and keep stop history.</summary>
    [DbFact]
    public async Task GuardianReportIsAttributedDeduplicatedAndStoppable()
    {
        var guardian = fixture.NewPerson("SyntheticGuardian");
        var child = fixture.NewPerson("SyntheticChild");
        using (var core = fixture.Core())
        {
            core.Guardianships.Add(
                new GuardianEye.Data.Guardianship
                {
                    HouseholdId = fixture.HouseholdId,
                    GuardianId = guardian.Id,
                    ChildId = child.Id,
                    StartsOn = DateOnly.FromDateTime(DateTime.UtcNow),
                }
            );
            core.SaveChanges();
        }
        var tools = fixture.Get<HealthTools>();
        var resource =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}";
        string first;
        using (DbFixture.As(guardian.Login))
            first = await tools.AddSelfReportedHealthFact(resource, child.Name);
        using (DbFixture.As(guardian.Login))
        {
            var duplicate = await tools.AddSelfReportedHealthFact(resource, child.Name);
            Assert.True(
                JsonDocument.Parse(duplicate).RootElement.GetProperty("duplicate").GetBoolean()
            );
        }
        var recordId = JsonDocument.Parse(first).RootElement.GetProperty("recordId").GetGuid();
        using (var db = fixture.Health())
        {
            var stored = db.Resources.Single(r => r.Id == recordId);
            Assert.Equal(child.Id, stored.SubjectId);
            Assert.Equal(guardian.Id, stored.ReporterId);
            Assert.Equal("self_reported", stored.SourceKind);
            Assert.Equal("user", stored.SourceType);
            Assert.NotEqual(default, stored.AssertedAt);
            Assert.Equal("current", stored.ClaimStatus);
        }
        using (DbFixture.As(guardian.Login))
        {
            var list = await tools.GetCurrentHealthList("medications", child.Name);
            Assert.Contains("self-reported", list, StringComparison.Ordinal);
            Assert.Contains(guardian.Name, list, StringComparison.Ordinal);
        }
        var stranger = fixture.NewPerson("SyntheticStranger");
        using (DbFixture.As(stranger.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                tools.AddSelfReportedHealthFact(resource, child.Name)
            );
        using (var core = fixture.Core())
            Assert.Contains(
                core.AccessLog,
                x =>
                    x.SubjectId == child.Id
                    && x.Tool == "add_self_reported_health_fact"
                    && x.Outcome == "denied"
            );
        using (DbFixture.As(guardian.Login))
            await tools.StopSelfReportedHealthFact(recordId.ToString());
        using (var db = fixture.Health())
            Assert.Equal("stopped", db.Resources.Single(r => r.Id == recordId).ClaimStatus);
        using (DbFixture.As(guardian.Login))
            await tools.AddSelfReportedHealthFact(resource, child.Name);
        using (var db = fixture.Health())
            Assert.Equal("current", db.Resources.Single(r => r.Id == recordId).ClaimStatus);
    }

    /// <summary>Rejects malformed JSON, unsupported resource types and incomplete FHIR resources before storing them.</summary>
    [DbFact]
    public async Task InvalidSelfReportedResourcesAreRejectedWithoutWrites()
    {
        var person = fixture.NewPerson("SyntheticHealthUser");
        var tools = fixture.Get<HealthTools>();
        using (DbFixture.As(person.Login))
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.AddSelfReportedHealthFact("{bad")
            );
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.AddSelfReportedHealthFact("{\"resourceType\":\"Observation\"}")
            );
            await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.AddSelfReportedHealthFact("{\"resourceType\":\"MedicationStatement\"}")
            );
        }
        using var db = fixture.Health();
        Assert.Empty(db.Resources.Where(r => r.SubjectId == person.Id && r.SourceType == "user"));
    }
}
