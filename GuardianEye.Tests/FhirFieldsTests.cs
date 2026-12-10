using System.Text.Json;
using GuardianEye.Lens.Health.Services;

namespace GuardianEye.Tests;

public class FhirFieldsTests
{
    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void A_medication_with_an_inline_code_uses_its_text_and_code()
    {
        var r = Parse(
            """{"resourceType":"MedicationRequest","medicationCodeableConcept":{"text":"Example tablet","coding":[{"system":"http://www.nlm.nih.gov/research/umls/rxnorm","code":"123","display":"Other"}]}}"""
        );

        var (system, code, display) = FhirFields.Coding(r, "MedicationRequest");

        Assert.Equal("http://www.nlm.nih.gov/research/umls/rxnorm", system);
        Assert.Equal("123", code);
        Assert.Equal("Example tablet", display);
    }

    [Theory]
    [InlineData("MedicationRequest")]
    [InlineData("MedicationStatement")]
    public void A_medication_named_by_reference_keeps_the_reference_display_name(string type)
    {
        var r = Parse(
            $$$"""{"resourceType":"{{{type}}}","medicationReference":{"reference":"Medication/abc","display":"Example capsule"}}"""
        );

        var (system, code, display) = FhirFields.Coding(r, type);

        Assert.Null(system);
        Assert.Null(code);
        Assert.Equal("Example capsule", display);
    }

    [Fact]
    public void A_medication_reference_without_a_display_name_gives_no_name()
    {
        var r = Parse(
            """{"resourceType":"MedicationRequest","medicationReference":{"reference":"Medication/abc"}}"""
        );

        Assert.Equal((null, null, null), FhirFields.Coding(r, "MedicationRequest"));
    }
}
