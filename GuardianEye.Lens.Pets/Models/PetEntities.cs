using GuardianEye.Data;

namespace GuardianEye.Lens.Pets.Models;

/// <summary>
/// Species-agnostic pet profile. Shares its key with a Pet-kind <see cref="DataSubject"/>, so a dog, rabbit,
/// or anything else is just another row; nothing here is cat-specific.
/// Species, breed and reproductive status mirror the HL7 FHIR R4 <c>patient-animal</c> extension: free text
/// plus an optional code (SNOMED CT Veterinary Extension where known), so a FHIR export is a direct mapping.
/// </summary>
public class Pet
{
    public Guid SubjectId { get; set; }
    public DataSubject? Subject { get; set; }
    public string Species { get; set; } = "";

    /// <summary>Other names the household uses for this pet (nicknames, the name on a clinic record). Matched like the main name.</summary>
    public List<PetAlias> Aliases { get; set; } = [];
    public string? SpeciesCode { get; set; }
    public string? Breed { get; set; }
    public string? BreedCode { get; set; }

    /// <summary>Neutered or Intact (FHIR genderStatus).</summary>
    public string? ReproductiveStatus { get; set; }
    public string? Sex { get; set; }
    public string? Color { get; set; }
    public DateOnly? BirthDate { get; set; }
    public bool BirthDateApproximate { get; set; }
    public DateOnly? AcquiredOn { get; set; }

    /// <summary>Active, Deceased, or Missing. Only Active pets appear in default queries.</summary>
    public string Status { get; set; } = "Active";

    /// <summary>Date of death or of going missing, when Status is not Active.</summary>
    public DateOnly? StatusDate { get; set; }
    public string? Microchip { get; set; }
    public string? Notes { get; set; }
}

public class Visit
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PetId { get; set; }
    public DateOnly Date { get; set; }
    public string? Clinic { get; set; }
    public string? Veterinarian { get; set; }
    public string? Reason { get; set; }
    public string? Summary { get; set; }
    public decimal? Cost { get; set; }
    public Guid? SourceDocumentId { get; set; }
}

public class Vaccination
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PetId { get; set; }
    public string Vaccine { get; set; } = "";
    public DateOnly AdministeredOn { get; set; }
    public DateOnly? NextDueOn { get; set; }
    public string? LotNumber { get; set; }
    public string? Manufacturer { get; set; }
    public Guid? VisitId { get; set; }
    public Guid? SourceDocumentId { get; set; }
}

public class Medication
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PetId { get; set; }
    public string Name { get; set; } = "";
    public string? Dose { get; set; }
    public string? Route { get; set; }
    public string? Frequency { get; set; }
    public DateOnly? StartedOn { get; set; }
    public DateOnly? EndedOn { get; set; }

    /// <summary>An explicitly recorded date when the medication needs review or renewal.</summary>
    public DateOnly? NextDueOn { get; set; }
    public string? Reason { get; set; }
    public Guid? SourceDocumentId { get; set; }
}

public class Condition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PetId { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Active, Resolved, or Chronic.</summary>
    public string Status { get; set; } = "Active";
    public DateOnly? OnsetOn { get; set; }
    public DateOnly? ResolvedOn { get; set; }
    public string? Notes { get; set; }
    public Guid? SourceDocumentId { get; set; }
}

/// <summary>A single observed value: weight, a lab result, temperature, etc. Units are UCUM where known.</summary>
public class Measurement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PetId { get; set; }
    public string Kind { get; set; } = "";
    public decimal Value { get; set; }
    public string? Unit { get; set; }
    public DateOnly ObservedOn { get; set; }
    public string? ReferenceRange { get; set; }

    /// <summary>Optional LOINC (or other) code, kept alongside the plain-text <see cref="Kind"/>.</summary>
    public string? Code { get; set; }
    public Guid? VisitId { get; set; }
    public Guid? SourceDocumentId { get; set; }
}

/// <summary>An additional name for a pet. Unique across the household, case-insensitively.</summary>
public class PetAlias
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PetId { get; set; }
    public string Alias { get; set; } = "";

    /// <summary>Lowercased alias, computed by the database, used for the uniqueness constraint.</summary>
    public string AliasKey { get; private set; } = "";
}

/// <summary>Audit trail of edits and deletions made through the edit tools: what a record looked like before and after.</summary>
public class ChangeLogEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The owning household, supplied by the scoped database session.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>"update" or "delete".</summary>
    public string Action { get; set; } = "";

    /// <summary>visit, vaccination, medication, condition or measurement.</summary>
    public string Kind { get; set; } = "";
    public Guid RecordId { get; set; }
    public Guid? PetId { get; set; }

    /// <summary>JSON of the record before the change.</summary>
    public string Before { get; set; } = "";

    /// <summary>JSON of the record after the change; null for deletions.</summary>
    public string? After { get; set; }
    public string Actor { get; set; } = "local";
    public string Origin { get; set; } = "local";
    public string RequestId { get; set; } = "";
}
