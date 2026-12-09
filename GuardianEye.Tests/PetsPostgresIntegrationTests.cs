using System.Text.Json;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using GuardianEye.Lens.Pets.Tools;
using Microsoft.EntityFrameworkCore;

namespace GuardianEye.Tests;

/// <summary>PostgreSQL integration coverage for the Pets Lens persistence behaviors in issue #15.</summary>
[Collection("db")]
public class PetsPostgresIntegrationTests(DbFixture fx)
{
    private PetsTools Tools => fx.Get<PetsTools>();

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    [DbFact]
    public async Task Pet_names_and_aliases_are_unique_case_insensitively_across_the_household()
    {
        var name = Unique("Pet");
        var alias = Unique("Alias");
        await Tools.AddPet(name, "Cat", aliases: [alias]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Tools.AddPet(name.ToUpperInvariant(), "Dog")
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Tools.AddPet(Unique("Other"), "Dog", aliases: [alias.ToUpperInvariant()])
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() => Tools.AddPet(alias, "Dog"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Tools.AddPet(Unique("Other"), "Dog", aliases: [name.ToUpperInvariant()])
        );
    }

    [DbFact]
    public async Task List_pets_hides_inactive_pets_unless_requested()
    {
        var active = Unique("Active");
        var inactive = Unique("Inactive");
        await Tools.AddPet(active, "Cat");
        await Tools.AddPet(inactive, "Dog");
        await Tools.UpdatePet(inactive, status: "Deceased");

        using var defaultList = JsonDocument.Parse(await Tools.ListPets());
        var defaultNames = defaultList
            .RootElement.EnumerateArray()
            .Select(p => p.GetProperty("name").GetString())
            .ToArray();
        Assert.Contains(active, defaultNames);
        Assert.DoesNotContain(inactive, defaultNames);

        using var allPets = JsonDocument.Parse(await Tools.ListPets(includeInactive: true));
        var allNames = allPets
            .RootElement.EnumerateArray()
            .Select(p => p.GetProperty("name").GetString())
            .ToArray();
        Assert.Contains(active, allNames);
        Assert.Contains(inactive, allNames);
    }

    [DbFact]
    public async Task Deleting_a_pet_cascades_to_its_medical_records()
    {
        var subject = new DataSubject
        {
            HouseholdId = fx.HouseholdId,
            Kind = DataSubjectKind.Pet,
            DisplayName = Unique("CascadePet"),
        };

        await using (var db = fx.Pets())
        {
            db.DataSubjects.Add(subject);
            db.Pets.Add(new Pet { SubjectId = subject.Id, Species = "Cat" });
            db.Visits.Add(new Visit { PetId = subject.Id, Date = new DateOnly(2026, 1, 2) });
            db.Vaccinations.Add(
                new Vaccination
                {
                    PetId = subject.Id,
                    Vaccine = "Test vaccine",
                    AdministeredOn = new DateOnly(2026, 1, 2),
                }
            );
            db.Medications.Add(new Medication { PetId = subject.Id, Name = "Test medication" });
            db.Conditions.Add(new Condition { PetId = subject.Id, Name = "Test condition" });
            db.Measurements.Add(
                new Measurement
                {
                    PetId = subject.Id,
                    Kind = "weight",
                    Value = 4.2m,
                    ObservedOn = new DateOnly(2026, 1, 2),
                }
            );
            await db.SaveChangesAsync();
        }

        // ExecuteDelete bypasses EF's client-side cascade behavior, so this verifies the PostgreSQL FK rules.
        await using (var db = fx.Pets())
            Assert.Equal(
                1,
                await db.Pets.Where(p => p.SubjectId == subject.Id).ExecuteDeleteAsync()
            );

        await using (var db = fx.Pets())
        {
            Assert.Empty(await db.Visits.Where(x => x.PetId == subject.Id).ToListAsync());
            Assert.Empty(await db.Vaccinations.Where(x => x.PetId == subject.Id).ToListAsync());
            Assert.Empty(await db.Medications.Where(x => x.PetId == subject.Id).ToListAsync());
            Assert.Empty(await db.Conditions.Where(x => x.PetId == subject.Id).ToListAsync());
            Assert.Empty(await db.Measurements.Where(x => x.PetId == subject.Id).ToListAsync());
        }
    }

    [DbFact]
    public async Task Importing_the_same_document_twice_reuses_the_existing_database_record()
    {
        var content = $"duplicate-document-{Guid.NewGuid():N}";
        var firstName = $"{Unique("first")}.txt";
        var secondName = $"{Unique("second")}.txt";
        var pending = Path.Combine(fx.DocumentRoot, "Pending");
        await File.WriteAllTextAsync(Path.Combine(pending, firstName), content);
        await File.WriteAllTextAsync(Path.Combine(pending, secondName), content);

        var store = fx.Get<DocumentStore>();
        var first = await store.ImportAsync(fx.HouseholdId, null, "pets", firstName, null);
        var second = await store.ImportAsync(fx.HouseholdId, null, "pets", secondName, null);

        Assert.False(first.AlreadyImported);
        Assert.True(second.AlreadyImported);
        Assert.Equal(first.Document.Id, second.Document.Id);
        await using var db = fx.Pets();
        Assert.Equal(
            1,
            await db.SourceDocuments.CountAsync(d =>
                d.HouseholdId == fx.HouseholdId && d.Sha256 == first.Document.Sha256
            )
        );
    }
}
