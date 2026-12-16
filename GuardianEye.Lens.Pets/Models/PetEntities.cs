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

/// <summary>
/// A medical fact proposed from a clinic PDF, held for human review. It is not a domain record: nothing reaches the visit, vaccination,
/// medication, condition or measurement tables until the user approves it, and the candidate keeps its source page and excerpt afterwards
/// as the provenance of the record it became.
/// </summary>
public class ExtractionCandidate
{
    /// <summary>Candidate id, passed to the approve and reject tools.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The pet the document was extracted for.</summary>
    public Guid PetId { get; set; }

    /// <summary>The retained original PDF the candidate was read from.</summary>
    public Guid SourceDocumentId { get; set; }

    /// <summary>visit, vaccination, medication, condition or measurement: the record this would become.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Hash of the kind and proposed values, so extracting the same document again stages nothing twice.</summary>
    public string CandidateKey { get; set; } = "";

    /// <summary>1-based PDF page the values were read from.</summary>
    public int Page { get; set; }

    /// <summary>Position of the line in the document, so candidates are reviewed in reading order.</summary>
    public int Sequence { get; set; }

    /// <summary>The line of the document the values were read from, kept so the user can compare it with the candidate.</summary>
    public string Excerpt { get; set; } = "";

    /// <summary>JSON object of the values the extractor proposed; never changed after extraction.</summary>
    public string ProposedJson { get; set; } = "{}";

    /// <summary>JSON object of the values saved when the candidate was approved (the proposal plus the user's corrections).</summary>
    public string? ReviewedJson { get; set; }

    /// <summary>JSON array of <see cref="ExtractionFlag">flags</see> for missing, ambiguous or conflicting values.</summary>
    public string FlagsJson { get; set; } = "[]";

    /// <summary>Pending, Approved, Rejected or Duplicate (the household already holds this record).</summary>
    public string Status { get; set; } = ExtractionStatus.Pending;

    /// <summary>The domain record created on approval.</summary>
    public Guid? RecordId { get; set; }

    /// <summary>The existing record this candidate duplicates or conflicts with, when there is one.</summary>
    public Guid? MatchedRecordId { get; set; }

    /// <summary>When the candidate was staged.</summary>
    public DateTimeOffset ExtractedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>When the user approved or rejected it.</summary>
    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The caller who approved or rejected it.</summary>
    public string? DecidedBy { get; set; }

    /// <summary>The reason the user gave for rejecting it, if any.</summary>
    public string? DecisionNote { get; set; }
}

/// <summary>The lifecycle states of an <see cref="ExtractionCandidate">ExtractionCandidate</see>.</summary>
public static class ExtractionStatus
{
    /// <summary>Waiting for the user to approve, correct or reject it.</summary>
    public const string Pending = "Pending";

    /// <summary>Approved and saved as a domain record.</summary>
    public const string Approved = "Approved";

    /// <summary>Rejected; no domain record was created.</summary>
    public const string Rejected = "Rejected";

    /// <summary>The household already holds this record, so nothing is proposed.</summary>
    public const string Duplicate = "Duplicate";
}

/// <summary>Something the user must look at before a candidate can be saved.</summary>
/// <param name="Code">missing, ambiguous, conflict-in-document, conflict-existing or patient-mismatch.</param>
/// <param name="Field">The field the flag is about; <see langword="null"/> when it concerns the whole candidate.</param>
/// <param name="Message">What was found and what the user can do.</param>
/// <param name="Blocking">True when the candidate cannot be approved until the field is corrected; false when approval needs the user's confirmation.</param>
public sealed record ExtractionFlag(string Code, string? Field, string Message, bool Blocking);

/// <summary>
/// A veterinary clinic the household uses, with the address of its online pet portal so an assistant asked to sync vet records knows
/// where to send the owner. Only the link is stored: never a login, and the portal is never fetched by GuardianEye.
/// </summary>
public class Clinic
{
    /// <summary>The clinic's id.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The household the clinic belongs to.</summary>
    public Guid HouseholdId { get; set; }

    /// <summary>The clinic's name as the household writes it.</summary>
    public string Name { get; set; } = "";

    /// <summary>The name reduced to lower-case letters and digits, so "Example Vet, Inc." and "example vet inc" are the same clinic.</summary>
    public string NameKey { get; set; } = "";

    /// <summary>The portal's https address, checked by <c>ClinicPortalAddress</c> before it is saved.</summary>
    public string PortalAddress { get; set; } = "";

    /// <summary>The kind of portal, such as Shepherd; <see langword="null"/> when not known.</summary>
    public string? PortalKind { get; set; }

    /// <summary>When the clinic was added.</summary>
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>When the clinic was last changed.</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
