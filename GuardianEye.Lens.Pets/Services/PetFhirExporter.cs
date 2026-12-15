using GuardianEye.Core.Tools;
using GuardianEye.Lens.Pets.Models;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;
using PetCondition = GuardianEye.Lens.Pets.Models.Condition;
using PetMedication = GuardianEye.Lens.Pets.Models.Medication;

namespace GuardianEye.Lens.Pets.Services;

/// <summary>Maps the locally recorded pet profile and clinical history to a FHIR R4 collection Bundle.</summary>
public static class PetFhirExporter
{
    private const string AnimalExtension = "http://hl7.org/fhir/StructureDefinition/patient-animal";
    private const string Snomed = "http://snomed.info/sct";
    private const string ActCode = "http://terminology.hl7.org/CodeSystem/v3-ActCode";
    private const string ClinicalStatus =
        "http://terminology.hl7.org/CodeSystem/condition-clinical";

    public static string Export(
        Pet pet,
        IReadOnlyCollection<Visit> visits,
        IReadOnlyCollection<Vaccination> vaccinations,
        IReadOnlyCollection<PetMedication> medications,
        IReadOnlyCollection<PetCondition> conditions,
        IReadOnlyCollection<Measurement> measurements
    )
    {
        if (string.IsNullOrWhiteSpace(pet.Species))
            throw new ToolException(
                $"FHIR export failed for pet '{pet.Subject?.DisplayName}' because pets.pet.Species is blank; record the pet's species before exporting."
            );

        var patientId = pet.SubjectId.ToString("D");
        var bundle = new Bundle { Type = Bundle.BundleType.Collection };
        Add(bundle, pet.SubjectId, Patient(pet));

        foreach (var visit in visits.OrderBy(x => x.Date).ThenBy(x => x.Id))
            Add(bundle, visit.Id, Encounter(visit, patientId));
        foreach (var vaccination in vaccinations.OrderBy(x => x.AdministeredOn).ThenBy(x => x.Id))
            Add(bundle, vaccination.Id, Immunization(vaccination, patientId));
        foreach (var medication in medications.OrderBy(x => x.StartedOn).ThenBy(x => x.Id))
            Add(bundle, medication.Id, MedicationStatement(medication, patientId));
        foreach (var condition in conditions.OrderBy(x => x.OnsetOn).ThenBy(x => x.Id))
            Add(bundle, condition.Id, ConditionResource(condition, patientId));
        foreach (var measurement in measurements.OrderBy(x => x.ObservedOn).ThenBy(x => x.Id))
            Add(bundle, measurement.Id, Observation(measurement, patientId));

        return FhirJsonSerializer.Default.SerializeToString(bundle);
    }

    private static Patient Patient(Pet pet)
    {
        var animal = new Extension { Url = AnimalExtension };
        animal.Extension.Add(
            new Extension(
                "species",
                Concept(
                    pet.Species,
                    pet.SpeciesCode,
                    pet.SpeciesCode is null ? null : Snomed,
                    VeterinarySnomedMapper.GetSpeciesDisplay(pet.SpeciesCode)
                )
            )
        );
        if (!string.IsNullOrWhiteSpace(pet.Breed))
            animal.Extension.Add(
                new Extension(
                    "breed",
                    Concept(
                        pet.Breed,
                        pet.BreedCode,
                        pet.BreedCode is null ? null : Snomed,
                        VeterinarySnomedMapper.GetBreedDisplay(pet.BreedCode)
                    )
                )
            );
        if (!string.IsNullOrWhiteSpace(pet.ReproductiveStatus))
            animal.Extension.Add(new Extension("genderStatus", Concept(pet.ReproductiveStatus)));

        var patient = new Patient
        {
            Id = pet.SubjectId.ToString("D"),
            Active = pet.Status == "Active",
            Name = [new HumanName { Text = pet.Subject?.DisplayName }],
            Gender = Gender(pet.Sex),
            Extension = [animal],
        };
        if (pet.BirthDate is { } birthDate && !pet.BirthDateApproximate)
            patient.BirthDate = birthDate.ToString("yyyy-MM-dd");
        if (pet.Status == "Deceased")
            patient.Deceased = pet.StatusDate is { } date
                ? new FhirDateTime(date.ToString("yyyy-MM-dd"))
                : new FhirBoolean(true);
        return patient;
    }

    private static AdministrativeGender? Gender(string? sex) =>
        string.IsNullOrWhiteSpace(sex)
            ? null
            : sex.Trim().ToLowerInvariant() switch
            {
                "male" => AdministrativeGender.Male,
                "female" => AdministrativeGender.Female,
                _ => AdministrativeGender.Unknown,
            };

    private static Encounter Encounter(Visit visit, string patientId) =>
        new()
        {
            Id = visit.Id.ToString("D"),
            Status = Hl7.Fhir.Model.Encounter.EncounterStatus.Finished,
            Class = new Coding(ActCode, "AMB", "ambulatory"),
            Subject = Reference(patientId),
            Period = new Period
            {
                Start = visit.Date.ToString("yyyy-MM-dd"),
                End = visit.Date.ToString("yyyy-MM-dd"),
            },
            ReasonCode = ConceptList(visit.Reason),
            ServiceProvider = string.IsNullOrWhiteSpace(visit.Clinic)
                ? null
                : new ResourceReference { Display = visit.Clinic },
        };

    private static Immunization Immunization(Vaccination vaccination, string patientId) =>
        new()
        {
            Id = vaccination.Id.ToString("D"),
            Status = Hl7.Fhir.Model.Immunization.ImmunizationStatusCodes.Completed,
            VaccineCode = Concept(vaccination.Vaccine),
            Patient = Reference(patientId),
            Occurrence = new FhirDateTime(vaccination.AdministeredOn.ToString("yyyy-MM-dd")),
            LotNumber = vaccination.LotNumber,
        };

    private static MedicationStatement MedicationStatement(
        PetMedication medication,
        string patientId
    )
    {
        var resource = new MedicationStatement
        {
            Id = medication.Id.ToString("D"),
            Status = medication.EndedOn is null
                ? Hl7.Fhir.Model.MedicationStatement.MedicationStatusCodes.Active
                : Hl7.Fhir.Model.MedicationStatement.MedicationStatusCodes.Completed,
            Medication = Concept(medication.Name),
            Subject = Reference(patientId),
            ReasonCode = ConceptList(medication.Reason),
        };
        if (medication.StartedOn is not null || medication.EndedOn is not null)
            resource.Effective = new Period
            {
                Start = medication.StartedOn?.ToString("yyyy-MM-dd"),
                End = medication.EndedOn?.ToString("yyyy-MM-dd"),
            };
        var dosage = string.Join(
            "; ",
            new[] { medication.Dose, medication.Route, medication.Frequency }.Where(x =>
                !string.IsNullOrWhiteSpace(x)
            )
        );
        if (dosage.Length > 0)
            resource.Dosage = [new Dosage { Text = dosage }];
        return resource;
    }

    private static Hl7.Fhir.Model.Condition ConditionResource(
        PetCondition condition,
        string patientId
    )
    {
        var status = condition.Status switch
        {
            "Resolved" => "resolved",
            "Active" or "Chronic" => "active",
            _ => null,
        };
        return new Hl7.Fhir.Model.Condition
        {
            Id = condition.Id.ToString("D"),
            ClinicalStatus = status is null
                ? null
                : new CodeableConcept(ClinicalStatus, status) { Text = condition.Status },
            Code = Concept(condition.Name),
            Subject = Reference(patientId),
            Onset = condition.OnsetOn is { } onset
                ? new FhirDateTime(onset.ToString("yyyy-MM-dd"))
                : null,
            Abatement = condition.ResolvedOn is { } resolved
                ? new FhirDateTime(resolved.ToString("yyyy-MM-dd"))
                : null,
        };
    }

    private static Observation Observation(Measurement measurement, string patientId) =>
        new()
        {
            Id = measurement.Id.ToString("D"),
            Status = Hl7.Fhir.Model.ObservationStatus.Final,
            Code = Concept(measurement.Kind, measurement.Code),
            Subject = Reference(patientId),
            Effective = new FhirDateTime(measurement.ObservedOn.ToString("yyyy-MM-dd")),
            Value = new Quantity { Value = measurement.Value, Unit = measurement.Unit },
            ReferenceRange = string.IsNullOrWhiteSpace(measurement.ReferenceRange)
                ? []
                : [new Observation.ReferenceRangeComponent { Text = measurement.ReferenceRange }],
        };

    private static void Add(Bundle bundle, Guid id, Resource resource) =>
        bundle.Entry.Add(
            new Bundle.EntryComponent { FullUrl = $"urn:uuid:{id:D}", Resource = resource }
        );

    private static ResourceReference Reference(string id) => new($"urn:uuid:{id}");

    private static List<CodeableConcept> ConceptList(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : [Concept(text)];

    private static CodeableConcept Concept(
        string? text,
        string? code = null,
        string? system = null,
        string? codingDisplay = null
    )
    {
        var concept = new CodeableConcept { Text = text };
        if (!string.IsNullOrWhiteSpace(code))
            concept.Coding.Add(new Coding(system, code, codingDisplay ?? text));
        return concept;
    }
}
