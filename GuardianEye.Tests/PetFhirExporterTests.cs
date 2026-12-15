using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using Hl7.Fhir.Model;
using PetCondition = GuardianEye.Lens.Pets.Models.Condition;
using PetMedication = GuardianEye.Lens.Pets.Models.Medication;

namespace GuardianEye.Tests;

/// <summary>The pet FHIR export is valid R4, resolves its references and omits what is not known. Fixtures are synthetic.</summary>
public class PetFhirExporterTests
{
    private static Pet NewPet(Action<Pet>? change = null)
    {
        var subject = new DataSubject { DisplayName = "Synthetic Pet" };
        var pet = new Pet
        {
            SubjectId = subject.Id,
            Subject = subject,
            Species = "Dog",
            Breed = "Mixed",
            Sex = "Male",
            ReproductiveStatus = "Neutered",
            BirthDate = new DateOnly(2020, 1, 1),
        };
        change?.Invoke(pet);
        return pet;
    }

    private static Bundle ExportAll(Pet pet) =>
        Assert.IsType<Bundle>(
            FhirR4.Parse(
                PetFhirExporter.Export(
                    pet,
                    [new Visit { Date = new DateOnly(2024, 1, 2), Clinic = "Synthetic Clinic" }],
                    [
                        new Vaccination
                        {
                            Vaccine = "Rabies",
                            AdministeredOn = new DateOnly(2024, 1, 2),
                        },
                    ],
                    [
                        new PetMedication
                        {
                            Name = "Synthetic tablet",
                            Dose = "5 mg",
                            StartedOn = new DateOnly(2024, 1, 2),
                        },
                    ],
                    [
                        new PetCondition
                        {
                            Name = "Synthetic condition",
                            Status = "Chronic",
                            OnsetOn = new DateOnly(2023, 1, 1),
                        },
                    ],
                    [
                        new Measurement
                        {
                            Kind = "Weight",
                            Value = 12.5m,
                            Unit = "kg",
                            ObservedOn = new DateOnly(2024, 1, 2),
                        },
                    ]
                )
            )
        );

    [Fact]
    public void Every_exported_resource_passes_R4_validation()
    {
        var bundle = ExportAll(NewPet());

        Assert.Equal(
            [
                "Patient",
                "Encounter",
                "Immunization",
                "MedicationStatement",
                "Condition",
                "Observation",
            ],
            bundle.Entry.Select(e => Assert.IsAssignableFrom<Resource>(e.Resource).TypeName)
        );
        foreach (var entry in bundle.Entry)
        {
            var resource = Assert.IsAssignableFrom<Resource>(entry.Resource);
            var outcome = FhirR4.Validate(resource);
            Assert.True(
                outcome.Success,
                $"{resource.TypeName}: {string.Join("; ", outcome.Issue.Select(i => i.Details?.Text ?? i.Diagnostics))}"
            );
        }
    }

    [Fact]
    public void Patient_carries_the_animal_extension_and_gender_and_references_resolve_in_the_bundle()
    {
        var bundle = ExportAll(NewPet());
        var patient = Assert.IsType<Patient>(bundle.Entry[0].Resource);

        Assert.Equal(AdministrativeGender.Male, patient.Gender);
        Assert.Contains(patient.Extension, e =>
            e.Url == "http://hl7.org/fhir/StructureDefinition/patient-animal"
        );
        var urls = bundle.Entry.Select(e => e.FullUrl).ToHashSet();
        Assert.Equal(urls.Count, bundle.Entry.Count);
        Assert.Equal(
            "urn:uuid:" + patient.Id,
            Assert
                .IsType<ResourceReference>(
                    Assert.IsType<Observation>(bundle.Entry[5].Resource).Subject
                )
                .Reference
        );
        Assert.Contains("urn:uuid:" + patient.Id, urls);
    }

    [Fact]
    public void Approximate_birth_dates_and_unknown_sex_are_not_invented()
    {
        var patient = Assert.IsType<Patient>(
            ExportAll(
                NewPet(p =>
                {
                    p.BirthDateApproximate = true;
                    p.Sex = null;
                })
            )
                .Entry[0]
                .Resource
        );

        Assert.Null(patient.BirthDate);
        Assert.Null(patient.Gender);
    }

    [Fact]
    public void A_blank_species_is_refused_with_a_next_step()
    {
        var ex = Assert.Throws<ToolException>(() =>
            PetFhirExporter.Export(NewPet(p => p.Species = " "), [], [], [], [], [])
        );
        Assert.Contains("record the pet's species", ex.Message);
    }
}
