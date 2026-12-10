using System.Text.Json;
using GuardianEye.Lens.Pets.Tools;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>
/// The owner-portal import validates what it is given, never duplicates what the household already recorded,
/// and keeps the snapshot as a private source document. Fixtures are synthetic. Runs against the scratch database.
/// </summary>
[Collection("db")]
public class PetPortalImportTests(DbFixture fx)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(PetsTools Tools, string Pet, IDisposable Scope)> NewPet()
    {
        var tools = fx.Get<PetsTools>();
        var scope = DbFixture.As("https://test.example/|test|portal-" + Tag());
        var name = "Portal-" + Tag();
        await tools.AddPet(name, "Dog");
        return (tools, name, scope);
    }

    private static string Snapshot(
        string clinic = "Synthetic Clinic",
        string date = "2026-02-03"
    ) =>
        $$"""
            {"visits":[{"date":"{{date}}","clinic":"{{clinic}}","reason":"Exam","summary":"Healthy."}],
             "weights":[{"date":"{{date}}","value":55,"unit":"lbs"}],
             "vaccinations":[{"vaccine":"Rabies","date":"{{date}}","nextDueOn":"2027-02-03"}]}
            """;

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [DbFact]
    public async Task A_snapshot_imports_once_and_a_repeat_adds_nothing()
    {
        var (tools, pet, scope) = await NewPet();
        using var _ = scope;

        var json = Snapshot(Tag());
        var first = Parse(await tools.ImportPetPortalRecords(pet, json));
        Assert.Equal(1, first.GetProperty("imported").GetProperty("visits").GetInt32());
        Assert.Equal(1, first.GetProperty("imported").GetProperty("weights").GetInt32());
        Assert.Equal(1, first.GetProperty("imported").GetProperty("vaccinations").GetInt32());
        Assert.False(first.GetProperty("alreadyImported").GetBoolean());

        var again = Parse(await tools.ImportPetPortalRecords(pet, json));
        Assert.True(again.GetProperty("alreadyImported").GetBoolean());
        Assert.Equal(0, again.GetProperty("imported").GetProperty("visits").GetInt32());
        Assert.Equal(1, again.GetProperty("skippedAsDuplicates").GetProperty("weights").GetInt32());
        Assert.Equal(
            first.GetProperty("sourceDocumentId").GetGuid(),
            again.GetProperty("sourceDocumentId").GetGuid()
        );
    }

    [DbFact]
    public async Task The_same_snapshot_can_be_imported_for_two_pets()
    {
        var (tools, first, scope) = await NewPet();
        using var _ = scope;
        var second = "Portal-" + Tag();
        await tools.AddPet(second, "Cat");
        var json = Snapshot(Tag());

        await tools.ImportPetPortalRecords(first, json);
        var result = Parse(await tools.ImportPetPortalRecords(second, json));

        Assert.Equal(1, result.GetProperty("imported").GetProperty("visits").GetInt32());
        Assert.Equal(1, result.GetProperty("imported").GetProperty("vaccinations").GetInt32());
    }

    [DbFact]
    public async Task Hand_entered_records_with_different_casing_units_and_blank_fields_are_not_duplicated()
    {
        var (tools, pet, scope) = await NewPet();
        using var _ = scope;
        await tools.RecordMeasurement(pet, "Weight", 24.9m, "2026-02-03", unit: "kg");
        await tools.RecordVaccination(pet, "rabies", "2026-02-03");
        await tools.RecordVisit(pet, "2026-02-03", reason: "exam");

        var result = Parse(await tools.ImportPetPortalRecords(pet, Snapshot(Tag())));

        Assert.Equal(0, result.GetProperty("imported").GetProperty("weights").GetInt32());
        Assert.Equal(0, result.GetProperty("imported").GetProperty("vaccinations").GetInt32());
        Assert.Equal(0, result.GetProperty("imported").GetProperty("visits").GetInt32());
    }

    [DbFact]
    public async Task A_different_weight_on_the_same_day_is_still_imported()
    {
        var (tools, pet, scope) = await NewPet();
        using var _ = scope;
        await tools.RecordMeasurement(pet, "weight", 30m, "2026-02-03", unit: "kg");

        var result = Parse(await tools.ImportPetPortalRecords(pet, Snapshot(Tag())));

        Assert.Equal(1, result.GetProperty("imported").GetProperty("weights").GetInt32());
    }

    [DbFact]
    public async Task Imported_records_link_to_the_retained_source_document()
    {
        var (tools, pet, scope) = await NewPet();
        using var _ = scope;
        var result = Parse(await tools.ImportPetPortalRecords(pet, Snapshot(Tag())));
        var documentId = result.GetProperty("sourceDocumentId").GetGuid();

        await using var db = fx.Pets();
        var doc = await db.SourceDocuments.SingleAsync(d => d.Id == documentId);
        Assert.Equal("application/json", doc.ContentType);
        Assert.True(File.Exists(Path.Combine(fx.DocumentRoot, doc.StoragePath)));
        Assert.Equal(1, await db.Visits.CountAsync(v => v.SourceDocumentId == documentId));
        Assert.Equal(1, await db.Vaccinations.CountAsync(v => v.SourceDocumentId == documentId));
    }

    [DbFact]
    public async Task Invalid_snapshots_are_refused_with_a_next_step()
    {
        var (tools, pet, scope) = await NewPet();
        using var _ = scope;
        var cases = new (string Json, string Expected)[]
        {
            ("""{"visits":[{"date":"02/03/2026"}]}""", "yyyy-MM-dd"),
            (
                """{"weights":[{"date":"2026-02-03","value":55,"unit":"stone"}]}""",
                "not a supported weight unit"
            ),
            ("""{"weights":[{"date":"2026-02-03","value":-1,"unit":"kg"}]}""", "greater than 0"),
            ("""{"vaccinations":[{"date":"2026-02-03"}]}""", "vaccine is required"),
            (
                """{"visits":[],"weights":[],"vaccinations":[]}""",
                "no visits, weights, or vaccinations"
            ),
            ("not json", "could not be parsed"),
        };

        foreach (var (json, expected) in cases)
        {
            var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
                tools.ImportPetPortalRecords(pet, json)
            );
            Assert.Contains(expected, ex.Message);
        }
    }
}
