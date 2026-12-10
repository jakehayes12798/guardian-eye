using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

namespace GuardianEye.Lens.Health.Services;

/// <summary>FHIR R4 parsing at the import boundary. Source JSON is stored separately, unchanged.</summary>
public static class FhirR4
{
    public static Resource Parse(string json) =>
        FhirJsonDeserializer.SYNTAXONLY.DeserializeResource(json);

    public static string ProvenanceFor(
        string resourceType,
        string resourceId,
        string sourceDocumentId,
        string sourceHash,
        DateTimeOffset recordedAt
    )
    {
        var provenance = new Provenance
        {
            Id = "source-" + sourceHash[..32],
            Target = [new ResourceReference(resourceType + "/" + resourceId)],
            Recorded = recordedAt,
            Agent =
            [
                new Provenance.AgentComponent
                {
                    Who = new ResourceReference
                    {
                        Identifier = new Identifier("urn:guardian-eye", "health-importer"),
                        Display = "GuardianEye health importer",
                    },
                },
            ],
            Entity =
            [
                new Provenance.EntityComponent
                {
                    Role = Provenance.ProvenanceEntityRole.Source,
                    What = new ResourceReference("DocumentReference/" + sourceDocumentId),
                },
            ],
        };
        return FhirJsonSerializer.Default.SerializeToString(provenance);
    }
}
