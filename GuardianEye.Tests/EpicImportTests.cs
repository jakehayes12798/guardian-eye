using System.Text;
using System.Text.Json;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>The Epic sync's stored path: fetched resources become a bundle the file importer reads. Fixtures are synthetic.</summary>
[Collection("db")]
public class EpicImportTests(DbFixture fx)
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private async Task<Provider> NewProvider()
    {
        await using var db = fx.Health();
        var prov = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = "EpicProv-" + Guid.NewGuid().ToString("N")[..8],
            DefaultSensitivity = Sensitivity.Standard,
        };
        db.Providers.Add(prov);
        await db.SaveChangesAsync();
        return prov;
    }

    private static List<JsonElement> EpicResources(string tag) =>
        [
            J(
                "{\"resourceType\":\"Condition\",\"id\":\"c-"
                    + tag
                    + "\",\"category\":[{\"coding\":[{\"code\":\"problem-list-item\"}]}],\"clinicalStatus\":{\"coding\":[{\"code\":\"active\"}]},\"code\":{\"text\":\"Hypertension\"},\"onsetDateTime\":\"2022-01-05\"}"
            ),
            J(
                "{\"resourceType\":\"AllergyIntolerance\",\"id\":\"a-"
                    + tag
                    + "\",\"clinicalStatus\":{\"coding\":[{\"code\":\"active\"}]},\"code\":{\"text\":\"Penicillin\"},\"recordedDate\":\"2020-03-01\"}"
            ),
            J(
                "{\"resourceType\":\"MedicationRequest\",\"id\":\"m-"
                    + tag
                    + "\",\"status\":\"active\",\"intent\":\"order\",\"medicationCodeableConcept\":{\"text\":\"Amlodipine 5 MG\"},\"authoredOn\":\"2024-01-01\"}"
            ),
            J(
                "{\"resourceType\":\"Observation\",\"id\":\"o-"
                    + tag
                    + "\",\"status\":\"final\",\"code\":{\"text\":\"Glucose\"},\"effectiveDateTime\":\"2024-03-15T10:30:00Z\",\"valueQuantity\":{\"value\":95,\"unit\":\"mg/dL\"}}"
            ),
        ];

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
