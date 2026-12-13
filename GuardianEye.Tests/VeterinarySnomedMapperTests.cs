using GuardianEye.Data;
using GuardianEye.Lens.Health.Services;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using Hl7.Fhir.Model;

namespace GuardianEye.Tests;

/// <summary>Checks that only verified, unambiguous veterinary terms receive SNOMED CT codes.</summary>
public class VeterinarySnomedMapperTests
{
    /// <summary>Verifies the species lookup table for known, case-insensitive terms.</summary>
    [Theory]
    [InlineData("Dog", "30741000009108")]
    [InlineData(" domestic cat ", "448169003")]
    [InlineData("Rabbit", "88818001")]
    public void Known_species_terms_receive_the_verified_code(string input, string expectedCode)
    {
        Assert.Equal(expectedCode, VeterinarySnomedMapper.GetSpeciesCode(input));
    }

    /// <summary>Verifies the breed lookup table for unambiguous, verified terms.</summary>
    [Theory]
    [InlineData("Siamese cat", "65694005")]
    [InlineData("Domestic shorthaired cat", "15020009")]
    [InlineData("Labrador retriever", "62137007")]
    [InlineData("Golden retriever", "58108001")]
    [InlineData("Beagle, Standard", "132475005")]
    public void Known_breeds_receive_the_verified_code(string input, string expectedCode)
    {
        Assert.Equal(expectedCode, VeterinarySnomedMapper.GetBreedCode(input));
    }

    /// <summary>Ensures unsupported and ambiguous names are not assigned a guessed code.</summary>
    [Theory]
    [InlineData("Ferret")]
    [InlineData("Beagle")]
    [InlineData("Unknown breed")]
    public void Unknown_or_ambiguous_terms_remain_uncoded(string input)
    {
        Assert.Null(VeterinarySnomedMapper.GetSpeciesCode(input));
        Assert.Null(VeterinarySnomedMapper.GetBreedCode(input));
    }

    /// <summary>Checks that FHIR keeps the supplied display while coding the mapped concept.</summary>
    [Fact]
    public void Fhir_export_preserves_source_text_and_uses_the_verified_code_display()
    {
        var subject = new DataSubject { DisplayName = "Synthetic pet" };
        var pet = new Pet
        {
            SubjectId = subject.Id,
            Subject = subject,
            Species = "dog",
            SpeciesCode = VeterinarySnomedMapper.GetSpeciesCode("Dog"),
            Breed = "Labrador Retriever",
            BreedCode = VeterinarySnomedMapper.GetBreedCode("Labrador retriever"),
        };

        var bundle = Assert.IsType<Bundle>(
            FhirR4.Parse(PetFhirExporter.Export(pet, [], [], [], [], []))
        );
        var patient = Assert.IsType<Patient>(bundle.Entry.Single().Resource);
        var outcome = FhirR4.Validate(patient);
        Assert.True(
            outcome.Success,
            string.Join(
                "; ",
                outcome.Issue.Select(issue => $"{issue.Severity}: {issue.Diagnostics}")
            )
        );
        var animal = Assert.Single(patient.Extension);
        var species = animal.Extension.Single(extension => extension.Url == "species").Value;
        var breed = animal.Extension.Single(extension => extension.Url == "breed").Value;

        var speciesConcept = Assert.IsType<CodeableConcept>(species);
        Assert.Equal("dog", speciesConcept.Text);
        Assert.Equal("30741000009108", Assert.Single(speciesConcept.Coding).Code);
        Assert.Equal("Dog", speciesConcept.Coding[0].Display);

        var breedConcept = Assert.IsType<CodeableConcept>(breed);
        Assert.Equal("Labrador Retriever", breedConcept.Text);
        Assert.Equal("62137007", Assert.Single(breedConcept.Coding).Code);
        Assert.Equal("Labrador retriever", breedConcept.Coding[0].Display);
    }
}
