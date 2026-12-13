using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;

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
        var reorderedResource =
            "{\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"},\"status\":\"active\",\"resourceType\":\"MedicationStatement\"}";
        string first;
        using (DbFixture.As(guardian.Login))
            first = await tools.AddSelfReportedHealthFact(resource, child.Name);
        using (DbFixture.As(guardian.Login))
        {
            var duplicate = await tools.AddSelfReportedHealthFact(reorderedResource, child.Name);
            Assert.True(
                JsonDocument.Parse(duplicate).RootElement.GetProperty("duplicate").GetBoolean()
            );
        }
        var recordId = JsonDocument.Parse(first).RootElement.GetProperty("recordId").GetGuid();
        using (var db = fixture.Health())
        {
            var stored = db.Resources.Single(r => r.Id == recordId);
            Assert.Single(
                db.Resources.Where(r => r.SubjectId == child.Id && r.SourceKind == "self_reported")
            );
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
        Guid readdedRecordId;
        using (DbFixture.As(guardian.Login))
            readdedRecordId = JsonDocument
                .Parse(await tools.AddSelfReportedHealthFact(resource, child.Name))
                .RootElement.GetProperty("recordId")
                .GetGuid();
        Assert.NotEqual(recordId, readdedRecordId);
        using (var db = fixture.Health())
        {
            Assert.Equal("stopped", db.Resources.Single(r => r.Id == recordId).ClaimStatus);
            Assert.True(db.Resources.Single(r => r.Id == readdedRecordId).IsCurrent);
            Assert.Equal("current", db.Resources.Single(r => r.Id == readdedRecordId).ClaimStatus);
        }
    }

    /// <summary>Retries with normalized server defaults deduplicate across every supported self-reported resource type.</summary>
    [DbFact]
    public async Task ServerDefaultsAreAppliedBeforeClinicalDeduplication()
    {
        var person = fixture.NewPerson("SyntheticDefaultedHealth");
        var tools = fixture.Get<HealthTools>();
        var resources = new[]
        {
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}",
            "{\"resourceType\":\"Condition\",\"clinicalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-clinical\",\"code\":\"active\"}]},\"code\":{\"text\":\"Synthetic condition\"}}",
            "{\"resourceType\":\"AllergyIntolerance\",\"clinicalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/allergyintolerance-clinical\",\"code\":\"active\"}]},\"code\":{\"text\":\"Synthetic allergen\"}}",
            "{\"resourceType\":\"Immunization\",\"status\":\"completed\",\"vaccineCode\":{\"text\":\"Synthetic vaccine\"},\"occurrenceDateTime\":\"2026-01-01\"}",
        };

        using (DbFixture.As(person.Login))
        {
            foreach (var resource in resources)
            {
                var first = JsonDocument.Parse(await tools.AddSelfReportedHealthFact(resource));
                var second = JsonDocument.Parse(await tools.AddSelfReportedHealthFact(resource));
                Assert.False(first.RootElement.TryGetProperty("duplicate", out _));
                Assert.True(second.RootElement.GetProperty("duplicate").GetBoolean());
                Assert.Equal(
                    first.RootElement.GetProperty("recordId").GetGuid(),
                    second.RootElement.GetProperty("recordId").GetGuid()
                );
            }
        }

        await using var db = fixture.Health();
        Assert.Equal(4, await db.Resources.CountAsync(r => r.SubjectId == person.Id));
    }

    /// <summary>Resolved conditions and stopped medications are absent from the current self-reported list.</summary>
    [DbFact]
    public async Task CurrentListOmitsInactiveSelfReportedFacts()
    {
        var person = fixture.NewPerson("SyntheticInactiveFacts");
        var tools = fixture.Get<HealthTools>();
        using (DbFixture.As(person.Login))
        {
            await tools.AddSelfReportedHealthFact(
                "{\"resourceType\":\"MedicationStatement\",\"status\":\"stopped\",\"medicationCodeableConcept\":{\"text\":\"Synthetic stopped medicine\"}}"
            );
            await tools.AddSelfReportedHealthFact(
                "{\"resourceType\":\"Condition\",\"clinicalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-clinical\",\"code\":\"resolved\"}]},\"code\":{\"text\":\"Synthetic resolved condition\"}}"
            );

            var medications = await tools.GetCurrentHealthList("medications");
            var problems = await tools.GetCurrentHealthList("problems");
            Assert.DoesNotContain(
                "Synthetic stopped medicine",
                medications,
                StringComparison.Ordinal
            );
            Assert.DoesNotContain(
                "Synthetic resolved condition",
                problems,
                StringComparison.Ordinal
            );
        }
    }

    /// <summary>Correcting a resource cannot lower inherited sensitivity or expose it through standard health sharing.</summary>
    [DbFact]
    public async Task CorrectingSelfReportPreservesItsExistingSensitivityTier()
    {
        var owner = fixture.NewPerson("SyntheticSensitiveCorrectionOwner");
        var grantee = fixture.NewPerson("SyntheticSensitiveCorrectionGrantee");
        await using (var core = fixture.Core())
        {
            core.AccessGrants.Add(
                new AccessGrant
                {
                    HouseholdId = fixture.HouseholdId,
                    SubjectId = owner.Id,
                    GranteeId = grantee.Id,
                    Domain = "health",
                    IncludesSensitive = false,
                    CreatedBy = owner.Id,
                }
            );
            await core.SaveChangesAsync();
        }

        var tools = fixture.Get<HealthTools>();
        var original =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic inherited-sensitive item\"}}";
        Guid recordId;
        using (DbFixture.As(owner.Login))
        {
            recordId = JsonDocument
                .Parse(await tools.AddSelfReportedHealthFact(original))
                .RootElement.GetProperty("recordId")
                .GetGuid();
            await using (var health = fixture.Health())
            {
                var stored = await health.Resources.SingleAsync(r => r.Id == recordId);
                stored.Sensitivity = GuardianEye.Lens.Health.Models.Sensitivity.Sensitive;
                await health.SaveChangesAsync();
            }

            await tools.CorrectSelfReportedHealthFact(
                recordId.ToString(),
                "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic corrected item\"}}"
            );
        }

        await using (var health = fixture.Health())
        {
            var corrected = await health.Resources.SingleAsync(r =>
                r.SubjectId == owner.Id && r.IsCurrent
            );
            Assert.Equal(
                GuardianEye.Lens.Health.Models.Sensitivity.Sensitive,
                corrected.Sensitivity
            );
        }

        using (DbFixture.As(grantee.Login))
        {
            var visible = await tools.GetCurrentHealthList("medications", owner.Name);
            Assert.DoesNotContain("Synthetic corrected item", visible, StringComparison.Ordinal);
        }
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

    /// <summary>An unchanged correction succeeds without inserting a second resource or reusing its unique claim link.</summary>
    [DbFact]
    public async Task UnchangedSelfReportCorrectionIsAnIdempotentNoOp()
    {
        var person = fixture.NewPerson("SyntheticUnchangedCorrection");
        var tools = fixture.Get<HealthTools>();
        var original =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}";
        var reordered =
            "{\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"},\"resourceType\":\"MedicationStatement\",\"status\":\"active\"}";
        Guid recordId;
        using (DbFixture.As(person.Login))
        {
            recordId = JsonDocument
                .Parse(await tools.AddSelfReportedHealthFact(original))
                .RootElement.GetProperty("recordId")
                .GetGuid();
            var correction = await tools.CorrectSelfReportedHealthFact(
                recordId.ToString(),
                reordered
            );
            Assert.Equal(
                recordId,
                JsonDocument.Parse(correction).RootElement.GetProperty("recordId").GetGuid()
            );
            Assert.True(
                JsonDocument.Parse(correction).RootElement.GetProperty("duplicate").GetBoolean()
            );
        }

        await using var health = fixture.Health();
        var resource = await health.Resources.SingleAsync(r => r.SubjectId == person.Id);
        Assert.Equal(recordId, resource.Id);
        Assert.True(resource.IsCurrent);
        await using var core = fixture.Core();
        Assert.Single(await core.FactClaims.Where(c => c.SubjectId == person.Id).ToListAsync());
    }

    /// <summary>A correction can return to a historical clinical value without colliding with its retained resource hash.</summary>
    [DbFact]
    public async Task ReturningToAHistoricalSelfReportValueCreatesOneCurrentVersion()
    {
        var person = fixture.NewPerson("SyntheticHistoricalCorrection");
        var tools = fixture.Get<HealthTools>();
        var valueA =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic value A\"}}";
        var valueB =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic value B\"}}";

        Guid recordA;
        using (DbFixture.As(person.Login))
        {
            recordA = JsonDocument
                .Parse(await tools.AddSelfReportedHealthFact(valueA))
                .RootElement.GetProperty("recordId")
                .GetGuid();
            await tools.CorrectSelfReportedHealthFact(recordA.ToString(), valueB);
            var currentB = await FindResourceIdAsync(
                fixture,
                person.Id,
                r => r.Resource.Contains("Synthetic value B")
            );
            await tools.CorrectSelfReportedHealthFact(currentB.ToString(), valueA);
        }

        await using var health = fixture.Health();
        var resources = await health.Resources.Where(r => r.SubjectId == person.Id).ToListAsync();
        Assert.Equal(3, resources.Count);
        Assert.Single(resources, r => r.IsCurrent);
        Assert.Contains(resources, r => r.IsCurrent && r.Resource.Contains("Synthetic value A"));
    }

    /// <summary>Immunization corrections returning to an earlier value receive a distinct version hash.</summary>
    [DbFact]
    public async Task ReturningToHistoricalImmunizationValueCreatesOneCurrentVersion()
    {
        var person = fixture.NewPerson("SyntheticHistoricalImmunizationCorrection");
        var tools = fixture.Get<HealthTools>();
        var valueA =
            "{\"resourceType\":\"Immunization\",\"status\":\"completed\",\"vaccineCode\":{\"text\":\"Synthetic vaccine A\"},\"occurrenceDateTime\":\"2026-01-01\"}";
        var valueB =
            "{\"resourceType\":\"Immunization\",\"status\":\"completed\",\"vaccineCode\":{\"text\":\"Synthetic vaccine B\"},\"occurrenceDateTime\":\"2026-01-01\"}";

        using (DbFixture.As(person.Login))
        {
            var first = await tools.AddSelfReportedHealthFact(valueA);
            var recordA = JsonDocument.Parse(first).RootElement.GetProperty("recordId").GetGuid();
            await tools.CorrectSelfReportedHealthFact(recordA.ToString(), valueB);
            var currentB = await FindResourceIdAsync(
                fixture,
                person.Id,
                r => r.Resource.Contains("Synthetic vaccine B")
            );
            await tools.CorrectSelfReportedHealthFact(currentB.ToString(), valueA);
        }

        await using var health = fixture.Health();
        var resources = await health.Resources.Where(r => r.SubjectId == person.Id).ToListAsync();
        Assert.Equal(3, resources.Count);
        Assert.Single(resources, r => r.IsCurrent);
        Assert.Contains(resources, r => r.IsCurrent && r.Resource.Contains("Synthetic vaccine A"));
    }

    private static async Task<Guid> FindResourceIdAsync(
        DbFixture fixture,
        Guid subjectId,
        Func<GuardianEye.Lens.Health.Models.HealthResource, bool> predicate
    )
    {
        await using var db = fixture.Health();
        return (await db.Resources.Where(r => r.SubjectId == subjectId).ToListAsync())
            .Single(predicate)
            .Id;
    }

    /// <summary>A selected source claim removes the rejected self-report from the current list.</summary>
    [DbFact]
    public async Task ResolvingToAnotherSourceHidesTheRejectedSelfReport()
    {
        var person = fixture.NewPerson("SyntheticConflictUser");
        var tools = fixture.Get<HealthTools>();
        var resource =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}";
        using (DbFixture.As(person.Login))
        {
            var added = await tools.AddSelfReportedHealthFact(resource);
            var recordId = JsonDocument.Parse(added).RootElement.GetProperty("recordId").GetGuid();
            Guid conflictId;
            await using (var health = fixture.Health())
            await using (var core = fixture.Core())
            {
                var healthRecord = await health.Resources.SingleAsync(r => r.Id == recordId);
                var originalClaim = await core.FactClaims.SingleAsync(c =>
                    c.Id == healthRecord.FactClaimId
                );
                var competing = await FactClaims.AssertAsync(
                    core,
                    fixture.HouseholdId,
                    person.Id,
                    "health",
                    originalClaim.FactKey,
                    "{\"value\":\"source assertion\"}",
                    "document",
                    "document:synthetic-conflict"
                );
                conflictId = competing.Conflict!.Id;
                await FactClaims.ResolveAsync(core, conflictId, competing.Claim.Id, person.Id);
            }

            var list = await tools.GetCurrentHealthList("medications");
            Assert.Contains("No current list", list, StringComparison.Ordinal);
        }
    }

    /// <summary>Accepting a retained historical health claim restores its source resource as current.</summary>
    [DbFact]
    public async Task ResolvingToHistoricalClaimRestoresItsHealthResource()
    {
        var person = fixture.NewPerson("SyntheticHistoricalClaimUser");
        var tools = fixture.Get<HealthTools>();
        var resource =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}";
        using (DbFixture.As(person.Login))
        {
            var added = await tools.AddSelfReportedHealthFact(resource);
            var recordId = JsonDocument.Parse(added).RootElement.GetProperty("recordId").GetGuid();
            Guid originalClaimId;
            Guid conflictId;
            await using (var health = fixture.Health())
            await using (var core = fixture.Core())
            {
                var original = await health.Resources.SingleAsync(r => r.Id == recordId);
                originalClaimId = original.FactClaimId!.Value;
                var competing = await FactClaims.AssertAsync(
                    core,
                    fixture.HouseholdId,
                    person.Id,
                    "health",
                    await core
                        .FactClaims.Where(c => c.Id == originalClaimId)
                        .Select(c => c.FactKey)
                        .SingleAsync(),
                    "{\"value\":\"synthetic provider value\"}",
                    "portal",
                    "portal:synthetic-historical-conflict"
                );
                conflictId = competing.Conflict!.Id;

                original.IsCurrent = false;
                original.SupersededAt = DateTimeOffset.UtcNow;
                var otherProvider = new GuardianEye.Lens.Health.Models.Provider
                {
                    HouseholdId = fixture.HouseholdId,
                    Name = "Synthetic other provider",
                };
                health.Providers.Add(otherProvider);
                health.Resources.Add(
                    new GuardianEye.Lens.Health.Models.HealthResource
                    {
                        HouseholdId = fixture.HouseholdId,
                        SubjectId = person.Id,
                        ResourceType = original.ResourceType,
                        FhirId = original.FhirId,
                        Version = original.Version + 1,
                        Resource = original.Resource,
                        ContentHash = Guid.NewGuid().ToString("N"),
                        MappingVersion = "test-historical-version",
                        SourceKind = "provider",
                        ProviderId = otherProvider.Id,
                        FactClaimId = competing.Claim.Id,
                    }
                );
                await health.SaveChangesAsync();
            }

            await tools.ResolveConflict(conflictId.ToString(), originalClaimId.ToString());
            using var current = JsonDocument.Parse(await tools.GetCurrentHealthList("medications"));
            Assert.Contains(
                "Synthetic medicine",
                current.RootElement.GetRawText(),
                StringComparison.Ordinal
            );
        }

        await using var verify = fixture.Health();
        var versions = await verify
            .Resources.Where(r => r.SubjectId == person.Id)
            .OrderBy(r => r.Version)
            .ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.True(versions.Single(r => r.ProviderId == null).IsCurrent);
        Assert.True(versions.Single(r => r.ProviderId != null).IsCurrent);
    }

    /// <summary>A conflict correction inherits historical sensitivity and its resulting self-report can be stopped.</summary>
    [DbFact]
    public async Task SensitiveConflictCorrectionRetainsAutomaticClassification()
    {
        var person = fixture.NewPerson("SyntheticSensitiveUser");
        var tools = fixture.Get<HealthTools>();
        var initial =
            "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}";
        Guid correctedRecordId;
        using (DbFixture.As(person.Login))
        {
            var added = await tools.AddSelfReportedHealthFact(initial);
            var recordId = JsonDocument.Parse(added).RootElement.GetProperty("recordId").GetGuid();
            Guid conflictId;
            Guid competingClaimId;
            await using (var health = fixture.Health())
            await using (var core = fixture.Core())
            {
                var healthRecord = await health.Resources.SingleAsync(r => r.Id == recordId);
                var originalClaim = await core.FactClaims.SingleAsync(c =>
                    c.Id == healthRecord.FactClaimId
                );
                var competing = await FactClaims.AssertAsync(
                    core,
                    fixture.HouseholdId,
                    person.Id,
                    "health",
                    originalClaim.FactKey,
                    "{\"value\":\"source assertion\"}",
                    "document",
                    "document:synthetic-sensitive-conflict"
                );
                conflictId = competing.Conflict!.Id;
                competingClaimId = competing.Claim.Id;
            }

            await using (var health = fixture.Health())
            {
                var healthRecord = await health.Resources.SingleAsync(r => r.Id == recordId);
                healthRecord.Sensitivity = GuardianEye.Lens.Health.Models.Sensitivity.Sensitive;
                healthRecord.IsCurrent = false;
                var provider = new GuardianEye.Lens.Health.Models.Provider
                {
                    HouseholdId = fixture.HouseholdId,
                    Name = "Synthetic updated provider",
                };
                health.Providers.Add(provider);
                health.Resources.Add(
                    new GuardianEye.Lens.Health.Models.HealthResource
                    {
                        HouseholdId = fixture.HouseholdId,
                        SubjectId = person.Id,
                        ResourceType = healthRecord.ResourceType,
                        FhirId = healthRecord.FhirId,
                        Version = healthRecord.Version + 1,
                        Resource = healthRecord.Resource,
                        ContentHash = Guid.NewGuid().ToString("N"),
                        MappingVersion = "test-updated-provider-version",
                        SourceKind = "provider",
                        ProviderId = provider.Id,
                        FactClaimId = competingClaimId,
                    }
                );
                await health.SaveChangesAsync();
            }

            var resolution = JsonDocument.Parse(
                await tools.ResolveConflict(
                    conflictId.ToString(),
                    newValueJson: "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic corrected medicine\"}}"
                )
            );
            var selectedClaim = resolution.RootElement.GetProperty("selectedClaim").GetGuid();
            await using (var health = fixture.Health())
            {
                var storedCorrection = await health.Resources.SingleAsync(r =>
                    r.FactClaimId == selectedClaim
                );
                Assert.Equal(
                    GuardianEye.Lens.Health.Models.Sensitivity.Sensitive,
                    storedCorrection.Sensitivity
                );
                correctedRecordId = storedCorrection.Id;
            }
            await tools.StopSelfReportedHealthFact(correctedRecordId.ToString());
        }

        await using var resultDb = fixture.Health();
        var correctedResource = await resultDb.Resources.SingleAsync(r =>
            r.Id == correctedRecordId
        );
        Assert.Equal(
            GuardianEye.Lens.Health.Models.Sensitivity.Sensitive,
            correctedResource.Sensitivity
        );
        Assert.Equal("stopped", correctedResource.ClaimStatus);
    }

    /// <summary>A different active guardian can correct a report and stop the resulting correction.</summary>
    [DbFact]
    public async Task AnotherGuardianCanCorrectAndStopAReportedFact()
    {
        var firstGuardian = fixture.NewPerson("SyntheticFirstGuardian");
        var secondGuardian = fixture.NewPerson("SyntheticSecondGuardian");
        var child = fixture.NewPerson("SyntheticReportedChild");
        using (var core = fixture.Core())
        {
            foreach (var guardian in new[] { firstGuardian, secondGuardian })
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
        Guid originalRecordId;
        using (DbFixture.As(firstGuardian.Login))
        {
            var result = await tools.AddSelfReportedHealthFact(
                "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic medicine\"}}",
                child.Name
            );
            originalRecordId = JsonDocument
                .Parse(result)
                .RootElement.GetProperty("recordId")
                .GetGuid();
        }

        Guid correctedRecordId;
        using (DbFixture.As(secondGuardian.Login))
        {
            var corrected = await tools.CorrectSelfReportedHealthFact(
                originalRecordId.ToString(),
                "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic corrected medicine\"}}",
                child.Name
            );
            correctedRecordId = JsonDocument
                .Parse(corrected)
                .RootElement.GetProperty("recordId")
                .GetGuid();
            var readded = await tools.AddSelfReportedHealthFact(
                "{\"resourceType\":\"MedicationStatement\",\"status\":\"active\",\"medicationCodeableConcept\":{\"text\":\"Synthetic corrected medicine\"}}",
                child.Name
            );
            Assert.Equal(
                correctedRecordId,
                JsonDocument.Parse(readded).RootElement.GetProperty("recordId").GetGuid()
            );
            Assert.True(
                JsonDocument.Parse(readded).RootElement.GetProperty("duplicate").GetBoolean()
            );
            using var core = fixture.Core();
            Assert.Contains(
                core.FactClaims,
                c => c.SubjectId == child.Id && c.ClaimType == "correction" && c.IsEffective
            );
            await tools.StopSelfReportedHealthFact(correctedRecordId.ToString());
        }

        using var health = fixture.Health();
        Assert.Equal(
            "stopped",
            health.Resources.Single(r => r.Id == correctedRecordId).ClaimStatus
        );
    }
}
