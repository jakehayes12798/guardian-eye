using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;
using Bundle = Hl7.Fhir.Model.Bundle;
using Resource = Hl7.Fhir.Model.Resource;

namespace GuardianEye.Tests;

/// <summary>The Epic sync's stored path: fetched resources become a bundle the file importer reads. Fixtures are synthetic.</summary>
[Collection("db")]
public class EpicImportTests(DbFixture fx)
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private async Task<Provider> NewProvider(string? healthSystem = null)
    {
        await using var db = fx.Health();
        var prov = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = (healthSystem ?? "Epic") + "-" + Guid.NewGuid().ToString("N")[..8],
            DefaultSensitivity = Sensitivity.Standard,
        };
        db.Providers.Add(prov);
        await db.SaveChangesAsync();
        return prov;
    }

    private async Task AssertProviderMapping(string healthSystem)
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider(healthSystem);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var result = await ImportBundle(owner.Id, prov, $"epic-{tag}.json", EpicResources(tag));

        Assert.Equal(9, result.Added); // four Epic resources, four Provenance resources and the source DocumentReference
        await using var db = fx.Health();
        var records = await db
            .Resources.Where(r => r.SubjectId == owner.Id && r.ProviderId == prov.Id && r.IsCurrent)
            .ToListAsync();
        Assert.Equal(
            4,
            records.Count(r => r.ResourceType is not ("Provenance" or "DocumentReference"))
        );
        var condition = Assert.Single(records, r => r.ResourceType == "Condition");
        Assert.Contains("Hypertension", condition.Resource);
        var provenance = Assert.Single(
            records,
            r =>
                r.ResourceType == "Provenance"
                && r.Resource.Contains("Condition/" + condition.FhirId)
        );
        Assert.Contains("DocumentReference/", provenance.Resource);
    }

    [DbFact]
    public async Task Cleveland_Clinic_Epic_resources_keep_their_mapping_and_provenance()
    {
        await AssertProviderMapping("Cleveland Clinic");
    }

    [DbFact]
    public async Task Summa_Health_Epic_resources_keep_their_mapping_and_provenance()
    {
        await AssertProviderMapping("Summa Health");
    }

    private static List<JsonElement> EpicResources(string tag) =>
        [
            J(
                "{\"resourceType\":\"Condition\",\"id\":\"c-"
                    + tag
                    + "\",\"subject\":{\"reference\":\"Patient/p-"
                    + tag
                    + "\"},\"category\":[{\"coding\":[{\"code\":\"problem-list-item\"}]}],\"clinicalStatus\":{\"coding\":[{\"code\":\"active\"}]},\"code\":{\"text\":\"Hypertension\"},\"onsetDateTime\":\"2022-01-05\"}"
            ),
            J(
                "{\"resourceType\":\"AllergyIntolerance\",\"id\":\"a-"
                    + tag
                    + "\",\"patient\":{\"reference\":\"Patient/p-"
                    + tag
                    + "\"},\"clinicalStatus\":{\"coding\":[{\"code\":\"active\"}]},\"code\":{\"text\":\"Penicillin\"},\"recordedDate\":\"2020-03-01\"}"
            ),
            J(
                "{\"resourceType\":\"MedicationRequest\",\"id\":\"m-"
                    + tag
                    + "\",\"subject\":{\"reference\":\"Patient/p-"
                    + tag
                    + "\"},\"status\":\"active\",\"intent\":\"order\",\"medicationCodeableConcept\":{\"text\":\"Amlodipine 5 MG\"},\"authoredOn\":\"2024-01-01\"}"
            ),
            J(
                "{\"resourceType\":\"Observation\",\"id\":\"o-"
                    + tag
                    + "\",\"subject\":{\"reference\":\"Patient/p-"
                    + tag
                    + "\"},\"status\":\"final\",\"code\":{\"text\":\"Glucose\"},\"effectiveDateTime\":\"2024-03-15T10:30:00Z\",\"valueQuantity\":{\"value\":95,\"unit\":\"mg/dL\"}}"
            ),
        ];

    [Theory]
    [InlineData("Cleveland Clinic")]
    [InlineData("Summa Health")]
    public void Epic_system_bundle_mapping_is_valid_R4(string healthSystem)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var bundle = Assert.IsType<Bundle>(FhirR4.Parse(EpicSync.ToBundle(EpicResources(tag))));

        Assert.Equal(4, bundle.Entry.Count);
        foreach (var entry in bundle.Entry)
        {
            var outcome = FhirR4.Validate(Assert.IsAssignableFrom<Resource>(entry.Resource));
            Assert.True(
                outcome.Success,
                $"{healthSystem} {entry.Resource?.TypeName}: {string.Join("; ", outcome.Issue.Select(i => i.Details?.Text ?? i.Diagnostics))}"
            );
        }
    }

    private async Task<ImportResult> ImportBundle(
        Guid subject,
        Provider prov,
        string name,
        IEnumerable<JsonElement> resources
    )
    {
        File.WriteAllText(
            Path.Combine(fx.DocumentRoot, "Pending", name),
            EpicSync.ToBundle(resources)
        );
        return await fx.Get<HealthImporter>()
            .ImportAsync(fx.HouseholdId, subject, prov, "standard", name, "Epic FHIR sync");
    }

    /// <summary>Two observations with the same code and day remain separate facts when their effective times differ.</summary>
    [DbFact]
    public async Task SameDayObservationsWithDifferentTimesHaveDistinctClaims()
    {
        var owner = fx.NewPerson();
        var provider = await NewProvider();
        var tag = Guid.NewGuid().ToString("N")[..8];
        JsonElement Observation(string id, string effectiveAt) =>
            J(
                "{\"resourceType\":\"Observation\",\"id\":\""
                    + id
                    + "\",\"subject\":{\"reference\":\"Patient/synthetic-person\"},\"status\":\"final\",\"code\":{\"coding\":[{\"system\":\"http://loinc.org\",\"code\":\"8480-6\",\"display\":\"Synthetic systolic pressure\"}]},\"effectiveDateTime\":\""
                    + effectiveAt
                    + "\",\"valueQuantity\":{\"value\":120,\"unit\":\"mmHg\",\"system\":\"http://unitsofmeasure.org\",\"code\":\"mm[Hg]\"}}"
            );

        await ImportBundle(
            owner.Id,
            provider,
            $"same-day-observations-{tag}.json",
            [
                Observation("observation-morning-" + tag, "2026-06-02T08:00:00Z"),
                Observation("observation-evening-" + tag, "2026-06-02T20:00:00Z"),
            ]
        );

        await using var health = fx.Health();
        var observations = await health
            .Resources.Where(r => r.SubjectId == owner.Id && r.ResourceType == "Observation")
            .ToListAsync();
        Assert.Equal(2, observations.Count);
        await using var core = fx.Core();
        var claims = await core
            .FactClaims.Where(c => c.SubjectId == owner.Id && c.Lens == "health")
            .ToListAsync();
        Assert.Equal(2, claims.Count);
        Assert.Equal(2, claims.Select(c => c.FactKey).Distinct().Count());
        Assert.All(claims, c => Assert.True(c.IsEffective));
        Assert.Empty(await core.FactConflicts.Where(c => c.SubjectId == owner.Id).ToListAsync());
    }

    /// <summary>Equivalent provider data ignores FHIR source metadata and a claim replay updates its linked resource instead of duplicating it.</summary>
    [DbFact]
    public async Task ClinicallyEquivalentProviderVersionsShareNormalizedClaimValues()
    {
        var owner = fx.NewPerson();
        var firstProvider = await NewProvider();
        var secondProvider = await NewProvider();
        static JsonElement Condition(
            string id,
            string patient,
            string reporter,
            string recordedDate
        ) =>
            J(
                "{\"resourceType\":\"Condition\",\"id\":\""
                    + id
                    + "\",\"subject\":{\"reference\":\"Patient/"
                    + patient
                    + "\"},\"clinicalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-clinical\",\"code\":\"active\"}]},\"verificationStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-ver-status\",\"code\":\"confirmed\"}]},\"code\":{\"coding\":[{\"system\":\"http://loinc.org\",\"code\":\"synthetic-condition\",\"display\":\"Synthetic condition\"}]},\"onsetDateTime\":\"2024-01-01\",\"asserter\":{\"reference\":\"Organization/"
                    + reporter
                    + "\"},\"recordedDate\":\""
                    + recordedDate
                    + "\"}"
            );

        var repeatedId = "condition-" + Guid.NewGuid().ToString("N")[..8];
        await ImportBundle(
            owner.Id,
            firstProvider,
            "equivalent-a-" + Guid.NewGuid().ToString("N") + ".json",
            [
                Condition(repeatedId, "patient-a", "provider-a", "2026-01-01"),
                Condition(repeatedId, "patient-b", "provider-b", "2026-02-01"),
                J(
                    "{\"resourceType\":\"List\",\"id\":\"problem-list-"
                        + Guid.NewGuid().ToString("N")
                        + "\",\"status\":\"current\",\"mode\":\"snapshot\",\"title\":\"Synthetic problem list\",\"code\":{\"coding\":[{\"system\":\"http://loinc.org\",\"code\":\"11450-4\"}]},\"date\":\"2026-01-01\",\"entry\":[{\"item\":{\"reference\":\"Condition/"
                        + repeatedId
                        + "\"}}]}"
                ),
            ]
        );
        await ImportBundle(
            owner.Id,
            secondProvider,
            "equivalent-b-" + Guid.NewGuid().ToString("N") + ".json",
            [
                Condition(
                    "condition-" + Guid.NewGuid().ToString("N")[..8],
                    "patient-c",
                    "provider-c",
                    "2026-03-01"
                ),
            ]
        );

        await using var health = fx.Health();
        var resources = await health
            .Resources.Where(r => r.SubjectId == owner.Id && r.ResourceType == "Condition")
            .ToListAsync();
        Assert.Equal(2, resources.Count);
        var replayed = Assert.Single(resources, r => r.ProviderId == firstProvider.Id);
        Assert.Equal(repeatedId, replayed.FhirId);
        Assert.Contains("patient-b", replayed.Resource, StringComparison.Ordinal);
        Assert.True(replayed.IsCurrent);

        await using var core = fx.Core();
        var claims = await core.FactClaims.Where(c => c.SubjectId == owner.Id).ToListAsync();
        Assert.Equal(2, claims.Count);
        Assert.Empty(await core.FactConflicts.Where(c => c.SubjectId == owner.Id).ToListAsync());
        Assert.All(
            claims,
            claim =>
            {
                Assert.DoesNotContain("subject", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("asserter", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("recordedDate", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain(repeatedId, claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("patient-a", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("patient-b", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("patient-c", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("provider-a", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("provider-b", claim.Value, StringComparison.Ordinal);
                Assert.DoesNotContain("provider-c", claim.Value, StringComparison.Ordinal);
            }
        );
        using (DbFixture.As(owner.Login))
        using (
            var currentList = JsonDocument.Parse(
                await fx.Get<HealthTools>().GetCurrentHealthList("problems")
            )
        )
            Assert.Contains(
                "Synthetic condition",
                currentList.RootElement.GetRawText(),
                StringComparison.Ordinal
            );
    }

    /// <summary>A provider update that changes a resource fact key retires its prior effective claim.</summary>
    [DbFact]
    public async Task UpdatingResourceFactKeyRetiresItsPreviousClaim()
    {
        var owner = fx.NewPerson();
        var provider = await NewProvider();
        var resourceId = "condition-" + Guid.NewGuid().ToString("N")[..8];
        var firstResource = J(
            "{\"resourceType\":\"Condition\",\"id\":\""
                + resourceId
                + "\",\"subject\":{\"reference\":\"Patient/synthetic-person\"},\"clinicalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-clinical\",\"code\":\"active\"}]},\"code\":{\"coding\":[{\"system\":\"http://loinc.org\",\"code\":\"synthetic-old-condition\",\"display\":\"Synthetic old condition\"}]},\"onsetDateTime\":\"2024-01-01\"}"
        );
        var replacementResource = J(
            "{\"resourceType\":\"Condition\",\"id\":\""
                + resourceId
                + "\",\"subject\":{\"reference\":\"Patient/synthetic-person\"},\"clinicalStatus\":{\"coding\":[{\"system\":\"http://terminology.hl7.org/CodeSystem/condition-clinical\",\"code\":\"active\"}]},\"code\":{\"coding\":[{\"system\":\"http://loinc.org\",\"code\":\"synthetic-new-condition\",\"display\":\"Synthetic new condition\"}]},\"onsetDateTime\":\"2024-01-01\"}"
        );
        await ImportBundle(
            owner.Id,
            provider,
            "old-condition-" + Guid.NewGuid().ToString("N") + ".json",
            [firstResource]
        );
        await ImportBundle(
            owner.Id,
            provider,
            "new-condition-" + Guid.NewGuid().ToString("N") + ".json",
            [replacementResource]
        );

        await using var health = fx.Health();
        var versions = await health
            .Resources.Where(r =>
                r.SubjectId == owner.Id && r.ProviderId == provider.Id && r.FhirId == resourceId
            )
            .ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.Single(versions, r => r.IsCurrent && r.Display == "Synthetic new condition");
        Assert.Single(versions, r => !r.IsCurrent && r.Display == "Synthetic old condition");

        await using var core = fx.Core();
        var claims = await core
            .FactClaims.Where(c =>
                c.SubjectId == owner.Id && c.Lens == "health" && c.Source.Contains(resourceId)
            )
            .ToListAsync();
        Assert.Equal(3, claims.Count);
        var oldClaim = Assert.Single(
            claims,
            c => c.FactKey.Contains("synthetic-old-condition") && c.ClaimStatus == "active"
        );
        var newClaim = Assert.Single(claims, c => c.FactKey.Contains("synthetic-new-condition"));
        Assert.False(oldClaim.IsEffective);
        Assert.Contains(claims, c => c.ClaimStatus == "stopped" && c.SupersedesId == oldClaim.Id);
        Assert.True(newClaim.IsEffective);
        Assert.Empty(await core.FactConflicts.Where(c => c.SubjectId == owner.Id).ToListAsync());
    }

    [DbFact]
    public async Task A_synced_record_imports_with_current_lists_and_a_second_sync_adds_nothing()
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        var tag = Guid.NewGuid().ToString("N")[..8];
        // Lists built by the sync, as for an app that cannot read Epic's List resource (all three List searches failed).
        var fetched = EpicSync.WithCurrentLists(
            EpicResources(tag),
            [
                "List?code=problems: HTTP 403",
                "List?code=allergies: HTTP 403",
                "List?code=medications: HTTP 403",
            ],
            DateTimeOffset.UtcNow
        );
        var first = await ImportBundle(owner.Id, prov, $"epic-a-{tag}.json", fetched);
        Assert.True(first.Added >= 7, $"expected 4 facts + 3 lists, added {first.Added}");

        await using (var db = fx.Health())
        {
            var lists = await db
                .Resources.Where(r =>
                    r.SubjectId == owner.Id && r.ResourceType == "List" && r.IsCurrent
                )
                .ToListAsync();
            Assert.Equal(3, lists.Count);
            Assert.Contains(lists, l => l.Resource.Contains("Condition/c-" + tag));
            Assert.Contains(lists, l => l.Resource.Contains("AllergyIntolerance/a-" + tag));
            Assert.Contains(lists, l => l.Resource.Contains("MedicationRequest/m-" + tag));
        }

        // Syncing again later: facts are unchanged, and the lists differ by their snapshot date, so only they get new versions.
        var again = EpicSync.WithCurrentLists(
            EpicResources(tag),
            [
                "List?code=problems: HTTP 403",
                "List?code=allergies: HTTP 403",
                "List?code=medications: HTTP 403",
            ],
            DateTimeOffset.UtcNow.AddDays(1)
        );
        var second = await ImportBundle(owner.Id, prov, $"epic-b-{tag}.json", again);
        Assert.Equal(3, second.Updated); // only the three dated list snapshots get a new version
        Assert.True(
            second.Skipped >= 4,
            $"the four facts should be unchanged, skipped {second.Skipped}"
        );
        await using var check = fx.Health();
        Assert.Equal(
            1,
            await check.Resources.CountAsync(r =>
                r.SubjectId == owner.Id && r.ResourceType == "Condition"
            )
        );
    }

    [DbFact]
    public async Task Epic_documents_imported_oldest_first_leave_the_newest_state_current()
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        var id = Guid.NewGuid().ToString("N")[..10];
        static string Doc(string status) =>
            "<?xml version=\"1.0\"?><ClinicalDocument xmlns=\"urn:hl7-org:v3\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><component><structuredBody><component><section><code code=\"11450-4\"/>"
            + "<entry><act><statusCode code=\""
            + status
            + "\"/><entryRelationship><observation><id root=\"1.2.3\" extension=\"EPICDOC\"/><effectiveTime><low value=\"20240315\"/></effectiveTime>"
            + "<value xsi:type=\"CD\" code=\"X1\" codeSystem=\"2.16.840.1.113883.6.96\" displayName=\"Hypertension\"/></observation></entryRelationship></act></entry></section></component></structuredBody></component></ClinicalDocument>";
        var importer = fx.Get<HealthImporter>();
        foreach (
            var (name, status) in new[]
            {
                ($"epic-doc-old-{id}.xml", "active"),
                ($"epic-doc-new-{id}.xml", "completed"),
            }
        )
        {
            File.WriteAllText(
                Path.Combine(fx.DocumentRoot, "Pending", name),
                Doc(status).Replace("EPICDOC", "p-" + id)
            );
            await importer.ImportAsync(
                fx.HouseholdId,
                owner.Id,
                prov,
                "standard",
                name,
                "Epic FHIR sync (C-CDA document)"
            );
        }
        await using var db = fx.Health();
        var conditions = await db
            .Resources.Where(r => r.SubjectId == owner.Id && r.ResourceType == "Condition")
            .ToListAsync();
        Assert.Equal(2, conditions.Count); // two versions of the same entry
        var current = Assert.Single(conditions, c => c.IsCurrent);
        Assert.Contains("completed", current.Resource.Replace("\"resolved\"", "completed"));
    }

    /// <summary>Optional: set GUARDIANEYE_EPIC_SAMPLE to a bundle saved by `--epic-sync --dry-run --save-sample` (sandbox only) to import real Epic output into the scratch database. Does nothing when unset.</summary>
    [DbFact]
    public async Task A_saved_sandbox_sample_imports_and_a_second_import_changes_nothing()
    {
        if (
            Environment.GetEnvironmentVariable("GUARDIANEYE_EPIC_SAMPLE")
            is not { Length: > 0 } path
        )
            return;
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        var resources = JsonDocument
            .Parse(File.ReadAllText(path))
            .RootElement.GetProperty("entry")
            .EnumerateArray()
            .Select(e => e.GetProperty("resource").Clone())
            .ToList();
        // The importer refuses an identical file for a second person, and the scratch database persists between runs, so make each run's file unique.
        resources.Add(
            J(
                "{\"resourceType\":\"Observation\",\"id\":\"run-"
                    + Guid.NewGuid().ToString("N")
                    + "\",\"status\":\"final\",\"code\":{\"text\":\"Run marker\"},\"effectiveDateTime\":\"2024-01-01T00:00:00Z\",\"valueString\":\"x\"}"
            )
        );
        var first = await ImportBundle(owner.Id, prov, "epic-sample-1.json", resources);
        Assert.True(first.Added > 0);
        Assert.DoesNotContain(
            first.Warnings,
            w => w.Contains("fail", StringComparison.OrdinalIgnoreCase)
        );
        var second = await ImportBundle(owner.Id, prov, "epic-sample-2.json", resources);
        Assert.Equal(0, second.Added);
        Assert.Equal(0, second.Updated);
        Console.WriteLine(
            $"sandbox sample: {resources.Count} resources, first import added {first.Added}, skipped {first.Skipped}, warnings {first.Warnings.Count}"
        );
    }
}
