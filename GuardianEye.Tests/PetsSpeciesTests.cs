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
        var name = "Ferret-" + Tag();
        var record = await RecordFor("Ferret", name, null);
        Assert.Equal("Ferret", record.GetProperty("profile").GetProperty("Species").GetString());
        Assert.Equal(
            JsonValueKind.Null,
            record.GetProperty("profile").GetProperty("SpeciesCode").ValueKind
        );
    }

    /// <summary>Checks that add_pet saves verified codes and keeps the original species and breed text.</summary>
    [DbFact]
    public async Task Add_pet_maps_verified_terms_and_preserves_the_entered_displays()
    {
        var tools = fx.Get<PetsTools>();
        var name = "Mapped-Cat-" + Tag();
        using var _ = DbFixture.As("https://test.example/|test|pets-" + Tag());

        await tools.AddPet(name, "Cat", breed: "Siamese cat");
        using var record = JsonDocument.Parse(await tools.GetPetRecord(name));
        var profile = record.RootElement.GetProperty("profile");

        Assert.Equal("Cat", profile.GetProperty("Species").GetString());
        Assert.Equal("448169003", profile.GetProperty("SpeciesCode").GetString());
        Assert.Equal("Siamese cat", profile.GetProperty("Breed").GetString());
        Assert.Equal("65694005", profile.GetProperty("BreedCode").GetString());
    }

    /// <summary>Checks that an explicit breed code survives a casing edit but clears when the breed changes.</summary>
    [DbFact]
    public async Task Update_pet_preserves_explicit_breed_code_until_the_breed_changes()
    {
        var tools = fx.Get<PetsTools>();
        var name = "Explicit-Breed-" + Tag();
        using var _ = DbFixture.As("https://test.example/|test|pets-" + Tag());

        await tools.AddPet(name, "Dog", breed: "Unlisted breed", breedCode: "EXPLICIT-TEST-CODE");
        await tools.UpdatePet(name, breed: "unlisted BREED");
        using var unchanged = JsonDocument.Parse(await tools.GetPetRecord(name));
        var unchangedProfile = unchanged.RootElement.GetProperty("profile");
        Assert.Equal("unlisted BREED", unchangedProfile.GetProperty("Breed").GetString());
        Assert.Equal("EXPLICIT-TEST-CODE", unchangedProfile.GetProperty("BreedCode").GetString());

        await tools.UpdatePet(name, breed: "Different unlisted breed");
        using var changed = JsonDocument.Parse(await tools.GetPetRecord(name));
        var changedProfile = changed.RootElement.GetProperty("profile");
        Assert.Equal(JsonValueKind.Null, changedProfile.GetProperty("BreedCode").ValueKind);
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

    /// <summary>Medication corrections append an effective claim and deletion retires that assertion.</summary>
    [DbFact]
    public async Task Pet_medication_claim_follows_correction_and_deletion()
    {
        var name = "ClaimPet-" + Tag();
        var tools = fx.Get<PetsTools>();
        using (DbFixture.As("https://test.example/|test|pet-claim-" + Tag()))
        {
            await tools.AddPet(name, "Dog");
            var recordId = JsonDocument
                .Parse(await tools.RecordMedication(name, "Synthetic course", dose: "5 mg"))
                .RootElement.GetProperty("Id")
                .GetGuid();

            Guid originalClaimId;
            await using (var core = fx.Core())
                originalClaimId = await core
                    .FactClaims.Where(c => c.Lens == "pets" && c.Source.EndsWith($":{recordId:N}"))
                    .Select(c => c.Id)
                    .SingleAsync();

            await tools.UpdateMedication(recordId.ToString(), dose: "10 mg");
            await using (var core = fx.Core())
            {
                var claims = await core
                    .FactClaims.Where(c => c.Lens == "pets" && c.Source.EndsWith($":{recordId:N}"))
                    .OrderBy(c => c.AssertedAt)
                    .ToListAsync();
                Assert.Equal(2, claims.Count);
                Assert.False(claims.Single(c => c.Id == originalClaimId).IsEffective);
                Assert.True(claims.Single(c => c.ClaimType == "correction").IsEffective);
                Assert.Contains("10 mg", claims.Single(c => c.IsEffective).Value);
            }

            await tools.DeleteRecord("medication", recordId.ToString());
            await using var verify = fx.Core();
            Assert.False(
                await verify.FactClaims.AnyAsync(c =>
                    c.Lens == "pets" && c.Source.EndsWith($":{recordId:N}") && c.IsEffective
                )
            );
            Assert.Contains(
                await verify
                    .FactClaims.Where(c => c.Lens == "pets" && c.Source.EndsWith($":{recordId:N}"))
                    .ToListAsync(),
                c => c.ClaimStatus == "stopped"
            );
        }
    }

    /// <summary>Corrections and deletions keep claims synchronized for every editable pet record type.</summary>
    [DbFact]
    public async Task Pet_record_claims_follow_edits_and_deletions_for_each_record_kind()
    {
        var name = "ClaimKinds-" + Tag();
        var tools = fx.Get<PetsTools>();
        using (DbFixture.As("https://test.example/|test|pet-claim-kinds-" + Tag()))
        {
            await tools.AddPet(name, "Dog");
            static Guid Id(string json) =>
                JsonDocument.Parse(json).RootElement.GetProperty("Id").GetGuid();

            var ids = new Dictionary<string, Guid>
            {
                ["visit"] = Id(
                    await tools.RecordVisit(name, "2026-02-10", summary: "Synthetic visit")
                ),
                ["vaccination"] = Id(
                    await tools.RecordVaccination(name, "Synthetic vaccine", "2026-02-10")
                ),
                ["medication"] = Id(
                    await tools.RecordMedication(name, "Synthetic medicine", dose: "5 mg")
                ),
                ["condition"] = Id(await tools.RecordCondition(name, "Synthetic condition")),
                ["measurement"] = Id(
                    await tools.RecordMeasurement(name, "Weight", 12.5m, "2026-02-10", unit: "kg")
                ),
            };

            await tools.UpdateVisit(ids["visit"].ToString(), summary: "Synthetic corrected visit");
            await tools.UpdateVaccination(ids["vaccination"].ToString(), lotNumber: "SYN-LOT-2");
            await tools.UpdateMedication(ids["medication"].ToString(), dose: "10 mg");
            await tools.UpdateCondition(
                ids["condition"].ToString(),
                notes: "Synthetic corrected notes"
            );
            await tools.UpdateMeasurement(ids["measurement"].ToString(), value: 13.5m);

            await using (var core = fx.Core())
            {
                foreach (var (kind, id) in ids)
                {
                    var claims = await core
                        .FactClaims.Where(c => c.Lens == "pets" && c.Source.EndsWith($":{id:N}"))
                        .ToListAsync();
                    Assert.Equal(2, claims.Count);
                    Assert.Single(claims, c => c.IsEffective && c.ClaimType == "correction");
                    Assert.Single(claims, c => !c.IsEffective);
                }

                Assert.Contains(
                    "Synthetic corrected visit",
                    (
                        await core.FactClaims.SingleAsync(c =>
                            c.Source.EndsWith($":{ids["visit"]:N}") && c.IsEffective
                        )
                    ).Value
                );
                Assert.Contains(
                    "SYN-LOT-2",
                    (
                        await core.FactClaims.SingleAsync(c =>
                            c.Source.EndsWith($":{ids["vaccination"]:N}") && c.IsEffective
                        )
                    ).Value
                );
                Assert.Contains(
                    "10 mg",
                    (
                        await core.FactClaims.SingleAsync(c =>
                            c.Source.EndsWith($":{ids["medication"]:N}") && c.IsEffective
                        )
                    ).Value
                );
                Assert.Contains(
                    "Synthetic corrected notes",
                    (
                        await core.FactClaims.SingleAsync(c =>
                            c.Source.EndsWith($":{ids["condition"]:N}") && c.IsEffective
                        )
                    ).Value
                );
                Assert.Contains(
                    "13.5",
                    (
                        await core.FactClaims.SingleAsync(c =>
                            c.Source.EndsWith($":{ids["measurement"]:N}") && c.IsEffective
                        )
                    ).Value
                );
            }

            foreach (var (kind, id) in ids)
            {
                await tools.DeleteRecord(kind, id.ToString());
                await using var core = fx.Core();
                var claims = await core
                    .FactClaims.Where(c => c.Lens == "pets" && c.Source.EndsWith($":{id:N}"))
                    .ToListAsync();
                Assert.DoesNotContain(claims, c => c.IsEffective);
                Assert.Contains(claims, c => c.ClaimStatus == "stopped");
            }
        }
    }
}
