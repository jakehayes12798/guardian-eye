using System.Text.Json;
using GuardianEye.Lens.Pets;
using GuardianEye.Lens.Pets.Tools;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>
/// The pets model is species-agnostic (ADR-0014): a dog gets the same record as a cat with no schema change.
/// Fixtures are synthetic. Runs against the scratch database.
/// </summary>
[Collection("db")]
public class PetsSpeciesTests(DbFixture fx)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<JsonElement> RecordFor(string species, string name, string? breed)
    {
        var tools = fx.Get<PetsTools>();
        using var _ = DbFixture.As("https://test.example/|test|pets-" + Tag());
        await tools.AddPet(
            name,
            species,
            breed: breed,
            sex: "Female",
            reproductiveStatus: "Neutered",
            birthDate: "2020-03-01",
            birthDateApproximate: true
        );
        await tools.RecordVisit(
            name,
            "2026-01-10",
            clinic: "Test Clinic",
            reason: "Annual exam",
            summary: "Healthy."
        );
        await tools.RecordVaccination(name, "Rabies", "2026-01-10", nextDueOn: "2027-01-10");
        await tools.RecordMedication(
            name,
            "Test medication",
            dose: "5 mg",
            frequency: "Daily",
            startedOn: "2026-01-10"
        );
        await tools.RecordCondition(
            name,
            "Test condition",
            status: "Chronic",
            onsetOn: "2025-06-01"
        );
        await tools.RecordMeasurement(name, "Weight", 12.5m, "2026-01-10", unit: "kg");
        return JsonDocument.Parse(await tools.GetPetRecord(name)).RootElement.Clone();
    }

    [DbFact]
    public async Task A_dog_gets_the_same_kinds_of_record_as_a_cat()
    {
        var dog = await RecordFor("Dog", "Dog-" + Tag(), "Beagle");
        var cat = await RecordFor("Cat", "Cat-" + Tag(), "Domestic shorthair");

        Assert.Equal("Dog", dog.GetProperty("profile").GetProperty("Species").GetString());
        Assert.Equal("Beagle", dog.GetProperty("profile").GetProperty("Breed").GetString());
        foreach (
            var section in new[]
            {
                "visits",
                "vaccinations",
                "medications",
                "conditions",
                "latestMeasurements",
            }
        )
        {
            Assert.Equal(1, dog.GetProperty(section).GetArrayLength());
            Assert.Equal(
                cat.GetProperty(section).GetArrayLength(),
                dog.GetProperty(section).GetArrayLength()
            );
        }
        Assert.Equal(
            "Rabies",
            dog.GetProperty("vaccinations")[0].GetProperty("Vaccine").GetString()
        );
    }

    [DbFact]
    public async Task Any_species_is_accepted_as_free_text_including_one_with_no_code()
    {
        var name = "Rabbit-" + Tag();
        var record = await RecordFor("Rabbit", name, null);
        Assert.Equal("Rabbit", record.GetProperty("profile").GetProperty("Species").GetString());
        Assert.Equal(
            JsonValueKind.Null,
            record.GetProperty("profile").GetProperty("SpeciesCode").ValueKind
        );
    }

    [DbFact]
    public async Task The_database_schema_needs_no_change_for_a_new_species()
    {
        // Species is a plain string column, so a new species is data. Migrations are also in step with the model.
        await using var db = await fx.Get<IDbContextFactory<PetsDbContext>>()
            .CreateDbContextAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
