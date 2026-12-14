using System.Text.Json;
using GuardianEye.Lens.Health.Services;
using Hl7.Fhir.Model;

namespace GuardianEye.Tests;

public class FhirR4Tests
{
    /// <summary>Concurrent first use of the shared schema resolver must not corrupt the R4 id profile.</summary>
    [Fact]
    public async System.Threading.Tasks.Task Parallel_validation_accepts_valid_patient_and_observation_ids()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Enumerable
            .Range(0, 12)
            .Select(async index =>
            {
                Resource resource =
                    index % 2 == 0
                        ? new Patient { Id = "synthetic-patient" }
                        : new Observation
                        {
                            Id = "synthetic-observation",
                            Status = ObservationStatus.Final,
                            Code = new CodeableConcept { Text = "Synthetic" },
                        };
                await start.Task;
                var outcome = FhirR4.Validate(resource);
                Assert.True(
                    outcome.Success,
                    string.Join(", ", outcome.Issue.Select(issue => issue.Diagnostics))
                );
            })
            .ToList();
        start.SetResult();
        await System.Threading.Tasks.Task.WhenAll(work);
    }

    [Fact]
    public void Imported_resource_is_parsed_as_the_R4_model()
    {
        var resource = FhirR4.Parse(
            """{"resourceType":"Observation","id":"obs-1","status":"final","code":{"text":"Synthetic measure"},"valueQuantity":{"value":42,"unit":"mg"}}"""
        );

        Assert.IsType<Observation>(resource);
        Assert.Equal("obs-1", resource.Id);
    }

    [Fact]
    public void Complete_observation_passes_the_R4_core_profile()
    {
        var resource = FhirR4.Parse(
            """{"resourceType":"Observation","id":"obs-valid","status":"final","code":{"text":"Synthetic measure"}}"""
        );

        var result = FhirR4.Validate(resource);

        Assert.True(result.Success, string.Join("; ", result.Issue.Select(i => i.Diagnostics)));
    }

    [Fact]
    public void Missing_required_observation_status_fails_R4_validation()
    {
        var resource = FhirR4.Parse(
            """{"resourceType":"Observation","id":"obs-invalid","code":{"text":"Synthetic measure"}}"""
        );

        var result = FhirR4.Validate(resource);

        Assert.False(result.Success);
        Assert.Contains(
            result.Issue,
            issue => issue.Severity == OperationOutcome.IssueSeverity.Error
        );
    }

    [Theory]
    [InlineData(
        """{"resourceType":"Condition","id":"c-1","code":{"text":"Synthetic condition"},"onsetDateTime":"2025"}"""
    )]
    [InlineData(
        """{"resourceType":"AllergyIntolerance","id":"a-1","clinicalStatus":{"coding":[{"code":"active"}]},"code":{"text":"Synthetic allergy"}}"""
    )]
    [InlineData(
        """{"resourceType":"MedicationRequest","id":"m-1","status":"active","intent":"order","medicationCodeableConcept":{"text":"Synthetic tablet"}}"""
    )]
    public void Existing_import_shapes_parse_without_losing_their_R4_type(string json)
    {
        var resource = FhirR4.Parse(json);
        Assert.Equal(
            JsonDocument.Parse(json).RootElement.GetProperty("resourceType").GetString(),
            resource.TypeName
        );
    }

    [Fact]
    public void Generated_provenance_links_the_resource_to_its_source_document()
    {
        var json = FhirR4.ProvenanceFor(
            "Observation",
            "obs-1",
            "source-document-1",
            new string('a', 64),
            DateTimeOffset.Parse("2026-01-02T00:00:00Z")
        );
        var provenance = Assert.IsType<Provenance>(FhirR4.Parse(json));

        Assert.Equal("Observation/obs-1", Assert.Single(provenance.Target).Reference);
        Assert.Equal(
            "DocumentReference/source-document-1",
            Assert.Single(provenance.Entity).What.Reference
        );
        Assert.DoesNotContain("Synthetic measure", json);
        Assert.Equal(
            "Provenance",
            JsonDocument.Parse(json).RootElement.GetProperty("resourceType").GetString()
        );
    }
}
