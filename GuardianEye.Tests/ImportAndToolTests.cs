using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Models;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Health.Tools;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>ADR-0018: file import, versioning, sensitivity, and tool-level visibility.</summary>
[Collection("db")]
public class ImportAndToolTests(DbFixture fx)
{
    private HealthTools Tools => fx.Get<HealthTools>();
    private HealthImporter Importer => fx.Get<HealthImporter>();

    private async Task<Provider> NewProvider(string sensitivity = Sensitivity.Standard)
    {
        await using var db = fx.Health();
        var p = new Provider
        {
            HouseholdId = fx.HouseholdId,
            Name = "Provider-" + Guid.NewGuid().ToString("N")[..8],
            DefaultSensitivity = sensitivity,
        };
        db.Providers.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    private string Pending(string name, string content)
    {
        var path = Path.Combine(fx.DocumentRoot, "Pending", name);
        File.WriteAllText(path, content);
        return name;
    }

    private static string Uid(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..10];

    private static string Bundle(
        string conditionDisplay,
        string icd = "I10",
        string? obsId = null,
        decimal value = 120
    )
    {
        obsId ??= Uid("obs");
        var obs =
            $"{{\"resourceType\":\"Observation\",\"id\":\"{obsId}\",\"status\":\"final\",\"code\":{{\"coding\":[{{\"system\":\"http://loinc.org\",\"code\":\"8480-6\",\"display\":\"Systolic blood pressure\"}}]}},\"effectiveDateTime\":\"2026-03-04\",\"valueQuantity\":{{\"value\":{value},\"unit\":\"mmHg\"}}}}";
        var cond =
            $"{{\"resourceType\":\"Condition\",\"id\":\"c-1\",\"code\":{{\"coding\":[{{\"system\":\"http://hl7.org/fhir/sid/icd-10-cm\",\"code\":\"{icd}\",\"display\":\"{conditionDisplay}\"}}]}},\"onsetDateTime\":\"2025\"}}";
        var patient = "{\"resourceType\":\"Patient\",\"id\":\"p1\"}";
        return $"{{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[{{\"resource\":{patient}}},{{\"resource\":{obs}}},{{\"resource\":{cond}}}]}}";
    }

    [DbFact]
    public async Task A_bundle_imports_deduplicates_and_versions_changes()
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        var id = Uid("obs");
        var first = await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            Pending("a.json", Bundle("Hypertension", obsId: id)),
            null
        );
        Assert.Equal(5, first.Added); // two source resources, their Provenance records, and the DocumentReference
        Assert.Equal(1, first.Unsupported); // the Patient entry
        Assert.Equal(0, first.Skipped);

        // The same content again (a different file name, same bytes) adds nothing.
        var again = await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            Pending("b.json", Bundle("Hypertension", obsId: id)),
            null
        );
        Assert.True(again.DocumentAlreadyImported);
        Assert.Equal(0, again.Added);
        Assert.Equal(3, again.Skipped); // two source resources and the DocumentReference

        // A changed observation with the same id is a new version; the old one is superseded, not overwritten.
        var changed = await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            Pending("c.json", Bundle("Hypertension", obsId: id, value: 135)),
            null
        );
        Assert.Equal(1, changed.Updated);
        await using var db = fx.Health();
        var versions = await db
            .Resources.Where(r => r.SubjectId == owner.Id && r.FhirId == id)
            .OrderBy(r => r.Version)
            .ToListAsync();
        Assert.Equal(new[] { 1, 2 }, versions.Select(v => v.Version));
        Assert.False(versions[0].IsCurrent);
        Assert.True(versions[1].IsCurrent);
        Assert.NotNull(versions[0].SupersededAt);
    }

    [DbFact]
    public async Task A_failed_import_is_recorded_as_failed_and_keeps_what_was_saved()
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        var good = Uid("obs");
        // The second entry cannot be stored (its id is longer than the 200-character column), so the import fails after the first was saved.
        var bad =
            "{\"resourceType\":\"Observation\",\"id\":\""
            + new string('x', 300)
            + "\",\"status\":\"final\",\"code\":{\"text\":\"too long\"}}";
        var first =
            "{\"resourceType\":\"Observation\",\"id\":\""
            + good
            + "\",\"status\":\"final\",\"code\":{\"text\":\"ok\"}}";
        var bundle =
            "{\"resourceType\":\"Bundle\",\"type\":\"collection\",\"entry\":[{\"resource\":"
            + first
            + "},{\"resource\":"
            + bad
            + "}]}";

        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await Importer.ImportAsync(
                fx.HouseholdId,
                owner.Id,
                prov,
                "standard",
                Pending("fail.json", bundle),
                null
            )
        );

        await using var db = fx.Health();
        var run = await db.IngestRuns.SingleAsync(r => r.ProviderId == prov.Id);
        Assert.Equal("failed", run.Outcome);
        Assert.NotNull(run.FinishedAt);
        Assert.Equal(2, run.Added); // the saved Observation and its Provenance
        Assert.Contains("Import stopped", run.Warnings);
        Assert.True(await db.Resources.AnyAsync(r => r.SubjectId == owner.Id && r.FhirId == good));
    }

    [DbFact]
    public async Task Mental_health_codes_and_sensitive_providers_are_marked_sensitive()
    {
        var owner = fx.NewPerson();
        var standard = await NewProvider();
        await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            standard,
            "standard",
            Pending("d.json", Bundle("Major depressive disorder", icd: "F32.9", obsId: Uid("o-d"))),
            null
        );
        var psych = await NewProvider(Sensitivity.Sensitive);
        await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            psych,
            "standard",
            Pending("e.json", Bundle("Hypertension", obsId: Uid("o-e"), value: 118)),
            null
        );

        await using var db = fx.Health();
        var rows = await db.Resources.Where(r => r.SubjectId == owner.Id).ToListAsync();
        Assert.Equal(
            Sensitivity.Sensitive,
            rows.Single(r =>
                r.ProviderId == standard.Id && r.ResourceType == "Condition"
            ).Sensitivity
        );
        Assert.Equal(
            Sensitivity.Standard,
            rows.Single(r =>
                r.ProviderId == standard.Id && r.ResourceType == "Observation"
            ).Sensitivity
        );
        Assert.All(
            rows.Where(r => r.ProviderId == psych.Id),
            r => Assert.Equal(Sensitivity.Sensitive, r.Sensitivity)
        );
    }

    [DbFact]
    public async Task A_pdf_is_kept_as_a_document_with_a_DocumentReference_and_no_facts()
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        var result = await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            Pending("report.txt", "plain text stand-in " + Guid.NewGuid()),
            null
        );
        Assert.Equal(1, result.Added);
        await using var db = fx.Health();
        var r = await db.Resources.SingleAsync(x => x.SubjectId == owner.Id);
        Assert.Equal("DocumentReference", r.ResourceType);
        Assert.NotNull(r.SourceDocumentId);
    }

    [DbFact]
    public async Task The_same_file_cannot_be_imported_for_two_people()
    {
        var a = fx.NewPerson();
        var b = fx.NewPerson();
        var prov = await NewProvider();
        var content = Bundle("Hypertension", obsId: "shared-" + Guid.NewGuid().ToString("N")[..6]);
        await Importer.ImportAsync(
            fx.HouseholdId,
            a.Id,
            prov,
            "standard",
            Pending("f.json", content),
            null
        );
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Importer.ImportAsync(
                fx.HouseholdId,
                b.Id,
                prov,
                "standard",
                Pending("g.json", content),
                null
            )
        );
    }

    [DbFact]
    public async Task Import_refuses_paths_and_unknown_types()
    {
        var owner = fx.NewPerson();
        var prov = await NewProvider();
        foreach (var bad in new[] { "..\\x.json", "../x.json", "C:\\x.json", "sub/x.json", "" })
            await Assert.ThrowsAsync<ArgumentException>(async () =>
                await Importer.ImportAsync(fx.HouseholdId, owner.Id, prov, "standard", bad, null)
            );
        Pending("x.exe", "nope");
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Importer.ImportAsync(fx.HouseholdId, owner.Id, prov, "standard", "x.exe", null)
        );
    }

    [DbFact]
    public async Task Search_returns_only_what_the_reader_may_see()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var stranger = fx.NewPerson();
        var prov = await NewProvider();
        await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            Pending("h.json", Bundle("Major depressive disorder", icd: "F32.9", obsId: Uid("o-h"))),
            null
        );

        var access = fx.Get<AccessService>();
        using (DbFixture.As(owner.Login))
            await access.CreateGrantAsync(
                await access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                includeSensitive: false,
                null,
                null
            );

        string Names(string json) => json;
        using (DbFixture.As(owner.Login))
        {
            var mine = Names(await Tools.SearchHealthRecords("me"));
            Assert.Contains("Major depressive", mine);
        }
        using (DbFixture.As(friend.Login))
        {
            var shared = Names(await Tools.SearchHealthRecords(owner.Name));
            Assert.Contains("Systolic", shared); // standard record visible
            Assert.DoesNotContain("Major depressive", shared); // sensitive one withheld
        }
        using (DbFixture.As(stranger.Login))
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
                await Tools.SearchHealthRecords(owner.Name)
            );

        // The owner can see in the access log that the friend looked.
        using (DbFixture.As(owner.Login))
        {
            var log = JsonDocument.Parse(await Tools.GetHealthAccessLog());
            Assert.Contains(
                log.RootElement.EnumerateArray(),
                e => e.GetProperty("outcome").GetString() == "allowed"
            );
            Assert.Contains(
                log.RootElement.EnumerateArray(),
                e => e.GetProperty("outcome").GetString() == "denied"
            );
        }
    }

    [DbFact]
    public async Task A_record_id_does_not_leak_a_withheld_record()
    {
        var owner = fx.NewPerson();
        var friend = fx.NewPerson();
        var prov = await NewProvider(Sensitivity.Sensitive);
        await Importer.ImportAsync(
            fx.HouseholdId,
            owner.Id,
            prov,
            "standard",
            Pending("i.json", Bundle("Hypertension", obsId: Uid("o-i"))),
            null
        );
        var access = fx.Get<AccessService>();
        using (DbFixture.As(owner.Login))
            await access.CreateGrantAsync(
                await access.GetCallerAsync(),
                owner.Id,
                friend.Id,
                includeSensitive: false,
                null,
                null
            );
        Guid id;
        await using (var db = fx.Health())
            id = (
                await db.Resources.FirstAsync(r =>
                    r.SubjectId == owner.Id && r.ResourceType == "Observation"
                )
            ).Id;
        using (DbFixture.As(friend.Login))
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await Tools.GetHealthRecord(id.ToString())
            );
    }
}
