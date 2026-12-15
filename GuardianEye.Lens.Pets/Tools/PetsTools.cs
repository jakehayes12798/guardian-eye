using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using GuardianEye.Core.Auditing;
using GuardianEye.Core.Tools;
using GuardianEye.Data;
using GuardianEye.Lens.Pets.Models;
using GuardianEye.Lens.Pets.Services;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;

namespace GuardianEye.Lens.Pets.Tools;

/// <summary>
/// MCP tools for the Pets Lens. Dates are ISO yyyy-MM-dd strings. Pets are looked up by name (case-insensitive).
/// Tools that add records return the new record's id as JSON.
/// </summary>
[McpServerToolType]
public partial class PetsTools(
    IDbContextFactory<PetsDbContext> dbFactory,
    DocumentStore documents,
    CareReminderService reminders,
    IDbContextFactory<CoreDbContext> coreFactory
)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // --== READ ==-- //

    [
        McpServerTool(Name = "list_pets", ReadOnly = true),
        Description(
            "Use this for any question about the user's pets (cats, dogs, anything): who they have, ages, breeds. Lists the household's current (Active) pets. Pets that have died or gone missing are hidden unless includeInactive is true; set it only when the user explicitly asks about all pets they have ever had, past pets, or a deceased/missing pet in general. A pet asked about by name can always be fetched with get_pet_record."
        )
    ]
    public Task<string> ListPets(
        [Description("Include Deceased and Missing pets")] bool includeInactive = false
    ) => ToolErrors.RunAsync("list_pets", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var pets = await db
                .Pets.Include(p => p.Subject)
                .Include(p => p.Aliases)
                .Where(p => includeInactive || p.Status == "Active")
                .OrderBy(p => p.Subject!.DisplayName)
                .ToListAsync();
            return Ser(
                pets.Select(p => new
                {
                    name = p.Subject!.DisplayName,
                    aliases = p.Aliases.Select(a => a.Alias),
                    p.Species,
                    p.Breed,
                    p.ReproductiveStatus,
                    p.Sex,
                    p.Color,
                    birthDate = p.BirthDate,
                    p.BirthDateApproximate,
                    p.Status,
                    p.StatusDate,
                    p.Microchip,
                })
            );
        });

    [
        McpServerTool(Name = "get_pet_record", ReadOnly = true),
        Description(
            "Use this for any question about one pet's health, vet visits, vaccines, medications, weight or labs. Returns a pet's full medical record (works for any pet asked for by name, including deceased or missing ones): profile, active conditions, current medications, vaccinations, recent visits, and latest measurement of each kind."
        )
    ]
    public Task<string> GetPetRecord([Description("The pet's name")] string pet) =>
        ToolErrors.RunAsync("get_pet_record", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var id = p.SubjectId;
            var visits = await db
                .Visits.Where(x => x.PetId == id)
                .OrderByDescending(x => x.Date)
                .ToListAsync();
            var vaccs = await db
                .Vaccinations.Where(x => x.PetId == id)
                .OrderByDescending(x => x.AdministeredOn)
                .ToListAsync();
            var meds = await db
                .Medications.Where(x => x.PetId == id)
                .OrderByDescending(x => x.StartedOn)
                .ToListAsync();
            var conds = await db
                .Conditions.Where(x => x.PetId == id)
                .OrderByDescending(x => x.OnsetOn)
                .ToListAsync();
            var meas = await db
                .Measurements.Where(x => x.PetId == id)
                .OrderByDescending(x => x.ObservedOn)
                .ToListAsync();
            return Ser(
                new
                {
                    profile = new
                    {
                        name = p.Subject!.DisplayName,
                        aliases = p.Aliases.Select(a => a.Alias),
                        p.Species,
                        p.SpeciesCode,
                        p.Breed,
                        p.BreedCode,
                        p.ReproductiveStatus,
                        p.Sex,
                        p.Color,
                        p.BirthDate,
                        p.BirthDateApproximate,
                        p.AcquiredOn,
                        p.Status,
                        p.StatusDate,
                        p.Microchip,
                        p.Notes,
                    },
                    conditions = conds,
                    medications = meds,
                    vaccinations = vaccs,
                    visits,
                    latestMeasurements = meas.GroupBy(m => m.Kind).Select(g => g.First()),
                }
            );
        });

    [
        McpServerTool(Name = "export_pet_fhir", ReadOnly = true),
        Description(
            "Exports one pet's recorded profile and structured medical history as a FHIR R4 collection Bundle JSON. Includes Patient with the draft HL7 patient-animal extension, plus Encounter, Immunization, MedicationStatement, Condition and Observation resources where recorded. The Bundle is a data export, not a claim of veterinary FHIR profile conformance."
        )
    ]
    public Task<string> ExportPetFhir([Description("The pet's name")] string pet) =>
        ToolErrors.RunAsync("export_pet_fhir", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var id = p.SubjectId;
            var visits = await db.Visits.Where(x => x.PetId == id).ToListAsync();
            var vaccinations = await db.Vaccinations.Where(x => x.PetId == id).ToListAsync();
            var medications = await db.Medications.Where(x => x.PetId == id).ToListAsync();
            var conditions = await db.Conditions.Where(x => x.PetId == id).ToListAsync();
            var measurements = await db.Measurements.Where(x => x.PetId == id).ToListAsync();
            return PetFhirExporter.Export(
                p,
                visits,
                vaccinations,
                medications,
                conditions,
                measurements
            );
        });

    [
        McpServerTool(Name = "get_measurement_history", ReadOnly = true),
        Description(
            "Pets-only: returns every recorded value of one measurement kind (for example, weight or creatinine) for the named pet, oldest first, for trend questions. The pet argument must identify a pet in this household; this tool does not read a person's Health Lens records."
        )
    ]
    public Task<string> GetMeasurementHistory(
        string pet,
        [Description("Measurement kind, case-insensitive, e.g. weight")] string kind
    ) => ToolErrors.RunAsync("get_measurement_history", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var k = kind.ToLower();
            var rows = await db
                .Measurements.Where(m => m.PetId == p.SubjectId && m.Kind.ToLower() == k)
                .OrderBy(m => m.ObservedOn)
                .ToListAsync();
            return Ser(rows);
        });

    [
        McpServerTool(Name = "get_upcoming_due", ReadOnly = true),
        Description(
            "Pets-only: lists scheduled vaccine and medication reminders that are overdue or due within the next N days (default 60) across this household's living pets. Use returned reminder ids to opt in, complete or dismiss; those actions do not change medical records. Items without an explicit due date are excluded. This does not include people or Health Lens records."
        )
    ]
    /// <summary>Lists scheduled vaccine and medication reminders for living pets.</summary>
    /// <param name="days">Number of days in the look-ahead window, from 0 to 3650.</param>
    /// <returns>Upcoming and overdue items with reminder lifecycle and opt-in status.</returns>
    public Task<string> GetUpcomingDue([Description("Look-ahead window in days")] int days = 60) =>
        ToolErrors.RunAsync("get_upcoming_due", async () =>
        {
            CareReminderService.ValidateLookAheadDays(days);
            await using var db = await dbFactory.CreateDbContextAsync();
            var today = DateOnly.FromDateTime(DateTime.Today);
            var horizon = today.AddDays(days);
            var latest = await db
                .Vaccinations.Where(v => v.NextDueOn != null)
                .GroupBy(v => new { v.PetId, v.Vaccine })
                .Select(g => g.OrderByDescending(v => v.AdministeredOn).First())
                .ToListAsync();
            var activePets = await db
                .Pets.Include(p => p.Subject)
                .Where(p => p.Status == "Active")
                .ToListAsync();
            var names = activePets.ToDictionary(p => p.SubjectId, p => p.Subject!.DisplayName);
            var householdId = (await Household(db)).Id;
            var scheduledEventKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (
                var vaccine in latest.Where(v =>
                    names.ContainsKey(v.PetId) && v.NextDueOn <= horizon
                )
            )
            {
                scheduledEventKeys.Add($"vaccination:{vaccine.Id:N}");
                await reminders.EnsureAsync(
                    new CareDueEvent(
                        householdId,
                        vaccine.PetId,
                        Domain,
                        $"vaccination:{vaccine.Id:N}",
                        "vaccination",
                        vaccine.Vaccine,
                        vaccine.NextDueOn
                    )
                );
            }
            var dueMeds = await db
                .Medications.Where(m =>
                    m.NextDueOn != null && (m.EndedOn == null || m.EndedOn >= today)
                )
                .ToListAsync();
            foreach (
                var medication in dueMeds.Where(m =>
                    names.ContainsKey(m.PetId) && m.NextDueOn <= horizon
                )
            )
            {
                scheduledEventKeys.Add($"medication:{medication.Id:N}");
                await reminders.EnsureAsync(
                    new CareDueEvent(
                        householdId,
                        medication.PetId,
                        Domain,
                        $"medication:{medication.Id:N}",
                        "medication",
                        medication.Name,
                        medication.NextDueOn
                    )
                );
            }
            var stored = await reminders.ListAsync(Domain, names.Keys.ToList());
            return Ser(
                stored
                    .Where(r =>
                        scheduledEventKeys.Contains(r.EventKey)
                        && r.DueOn is { } due
                        && due <= horizon
                    )
                    .Select(r => new
                    {
                        id = r.Id,
                        pet = names[r.SubjectId],
                        item = r.ItemDisplay,
                        kind = r.ItemKind,
                        dueOn = r.DueOn,
                        status = r.DisplayStatus(today),
                        r.OptedIn,
                    })
                    .OrderBy(x => x.dueOn)
            );
        });

    [
        McpServerTool(Name = "list_documents", ReadOnly = true),
        Description(
            "Pets-only: lists source documents attached to pet records (for example, vet PDFs) and the pet each belongs to. This lists pet-source attachments, not person-linked clinical DocumentReference records; use list_health_documents for those. Documents of deceased or missing pets are hidden unless includeInactive is true or a pet name is given. Pet names are resolved within the household; no person identifier is accepted."
        )
    ]
    public Task<string> ListDocuments(string? pet = null, bool includeInactive = false) =>
        ToolErrors.RunAsync("list_documents", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var pets = await db.Pets.Include(p => p.Subject).ToListAsync();
            var names = pets.ToDictionary(p => p.SubjectId, p => p.Subject!.DisplayName);
            var visible = pets.Where(p =>
                    includeInactive
                    || p.Status == "Active"
                    || (
                        pet != null
                        && string.Equals(
                            p.Subject!.DisplayName,
                            pet.Trim(),
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                )
                .Select(p => p.SubjectId)
                .ToHashSet();
            Guid? wanted = pet is null ? null : (await FindPet(db, pet)).SubjectId;
            var docs = await db
                .SourceDocuments.Where(d => d.Domain == Domain)
                .OrderByDescending(d => d.ImportedAt)
                .ToListAsync();
            docs = docs.Where(d =>
                    d.SubjectId is { } s
                        ? (wanted is null ? visible.Contains(s) : s == wanted)
                        : wanted is null
                )
                .ToList();
            return Ser(
                docs.Select(d => new
                {
                    d.Id,
                    d.FileName,
                    pet = d.SubjectId is { } s ? names.GetValueOrDefault(s) : null,
                    d.ImportedAt,
                    d.SizeBytes,
                    d.Notes,
                })
            );
        });

    // --== WRITE ==-- //

    [
        McpServerTool(Name = "add_pet"),
        Description(
            "Adds a pet to the household. Works for any species. Use 'species' as plain text (Cat, Dog, Rabbit...). Codes are optional SNOMED CT Veterinary codes."
        )
    ]
    public Task<string> AddPet(
        string name,
        string species,
        string? breed = null,
        string? sex = null,
        [Description("Neutered or Intact")] string? reproductiveStatus = null,
        string? color = null,
        [Description("yyyy-MM-dd")] string? birthDate = null,
        bool birthDateApproximate = false,
        string? acquiredOn = null,
        string? microchip = null,
        string? notes = null,
        string? speciesCode = null,
        string? breedCode = null,
        [Description(
            "Other names this pet goes by, e.g. a nickname or the name on a clinic record"
        )]
            string[]? aliases = null
    ) => ToolErrors.RunAsync("add_pet", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var household = await Household(db);
            await EnsureNamesFree(db, [name, .. aliases ?? []], exceptPetId: null);
            var subject = new DataSubject
            {
                HouseholdId = household.Id,
                Kind = DataSubjectKind.Pet,
                DisplayName = name,
            };
            db.DataSubjects.Add(subject);
            db.Pets.Add(
                new Pet
                {
                    Aliases = (aliases ?? [])
                        .Select(a => a.Trim())
                        .Where(a => a.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(a => new PetAlias { PetId = subject.Id, Alias = a })
                        .ToList(),
                    SubjectId = subject.Id,
                    Species = species,
                    SpeciesCode = speciesCode ?? VeterinarySnomedMapper.GetSpeciesCode(species),
                    Breed = breed,
                    BreedCode = breedCode ?? VeterinarySnomedMapper.GetBreedCode(breed),
                    Sex = sex,
                    ReproductiveStatus = reproductiveStatus,
                    Color = color,
                    BirthDate = D(birthDate),
                    BirthDateApproximate = birthDateApproximate,
                    AcquiredOn = D(acquiredOn),
                    Microchip = microchip,
                    Notes = notes,
                }
            );
            var createdPet = db.Pets.Local.Single(x => x.SubjectId == subject.Id);
            Audit(
                db,
                "create",
                "pet",
                subject.Id,
                subject.Id,
                new { },
                new { subject.DisplayName, profile = createdPet }
            );
            await db.SaveChangesAsync();
            await AssertPetFactAsync(subject.Id, subject.Id, "profile", createdPet);
            return Ser(new { subject.Id, name });
        });

    [
        McpServerTool(Name = "update_pet"),
        Description(
            "Updates fields on an existing pet. Only the fields you pass are changed. When a pet dies or goes missing, set status to Deceased or Missing and statusDate to that date; status can be set back to Active."
        )
    ]
    public Task<string> UpdatePet(
        string pet,
        string? breed = null,
        string? sex = null,
        string? reproductiveStatus = null,
        string? color = null,
        string? birthDate = null,
        bool? birthDateApproximate = null,
        string? acquiredOn = null,
        string? status = null,
        string? statusDate = null,
        string? microchip = null,
        string? notes = null,
        [Description("Aliases to add (existing aliases are kept)")] string[]? addAliases = null,
        [Description("Aliases to remove")] string[]? removeAliases = null
    ) => ToolErrors.RunAsync("update_pet", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var before = Ser(
                new
                {
                    name = p.Subject!.DisplayName,
                    profile = p,
                    aliases = p.Aliases.Select(a => a.Alias).ToArray(),
                }
            );
            if (removeAliases is { Length: > 0 })
            {
                var drop = removeAliases.Select(a => a.Trim().ToLower()).ToHashSet();
                p.Aliases.RemoveAll(a => drop.Contains(a.Alias.ToLower()));
            }
            if (addAliases is { Length: > 0 })
            {
                var fresh = addAliases
                    .Select(a => a.Trim())
                    .Where(a => a.Length > 0)
                    .Where(a =>
                        !p.Aliases.Any(x =>
                            string.Equals(x.Alias, a, StringComparison.OrdinalIgnoreCase)
                        )
                    )
                    .ToList();
                await EnsureNamesFree(db, fresh, exceptPetId: p.SubjectId);
                p.Aliases.AddRange(
                    fresh.Select(a => new PetAlias { PetId = p.SubjectId, Alias = a })
                );
            }
            if (breed != null)
            {
                var currentBreedCode = VeterinarySnomedMapper.GetBreedCode(p.Breed);
                var updatedBreedCode = VeterinarySnomedMapper.GetBreedCode(breed);
                var sameDisplay = string.Equals(
                    p.Breed?.Trim(),
                    breed.Trim(),
                    StringComparison.OrdinalIgnoreCase
                );
                var sameMappedConcept =
                    currentBreedCode is not null && currentBreedCode == updatedBreedCode;
                p.Breed = breed;
                if (!sameDisplay && !sameMappedConcept)
                    p.BreedCode = updatedBreedCode;
                else if (updatedBreedCode is not null)
                    p.BreedCode = updatedBreedCode;
            }
            if (sex != null)
                p.Sex = sex;
            if (reproductiveStatus != null)
                p.ReproductiveStatus = reproductiveStatus;
            if (color != null)
                p.Color = color;
            if (birthDate != null)
                p.BirthDate = D(birthDate);
            if (birthDateApproximate != null)
                p.BirthDateApproximate = birthDateApproximate.Value;
            if (acquiredOn != null)
                p.AcquiredOn = D(acquiredOn);
            if (status != null)
            {
                if (status is not ("Active" or "Deceased" or "Missing"))
                    throw new ArgumentException("status must be Active, Deceased, or Missing.");
                p.Status = status;
            }
            if (statusDate != null)
                p.StatusDate = D(statusDate);
            if (microchip != null)
                p.Microchip = microchip;
            if (notes != null)
                p.Notes = notes;
            Audit(
                db,
                "update",
                "pet",
                p.SubjectId,
                p.SubjectId,
                System.Text.Json.JsonDocument.Parse(before).RootElement,
                new
                {
                    name = p.Subject!.DisplayName,
                    profile = p,
                    aliases = p.Aliases.Select(a => a.Alias).ToArray(),
                }
            );
            await db.SaveChangesAsync();
            await AssertPetFactAsync(
                p.SubjectId,
                p.SubjectId,
                "profile",
                new
                {
                    name = p.Subject!.DisplayName,
                    profile = p,
                    aliases = p.Aliases.Select(a => a.Alias).ToArray(),
                }
            );
            return Ser(new { updated = p.Subject!.DisplayName });
        });

    [
        McpServerTool(Name = "record_visit"),
        Description(
            "Records a vet visit. Returns the visit id; pass it as visitId to record_vaccination / record_measurement from the same visit."
        )
    ]
    public Task<string> RecordVisit(
        string pet,
        [Description("yyyy-MM-dd")] string date,
        string? clinic = null,
        string? veterinarian = null,
        string? reason = null,
        string? summary = null,
        decimal? cost = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("record_visit", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var v = new Visit
            {
                PetId = p.SubjectId,
                Date = D(date)!.Value,
                Clinic = clinic,
                Veterinarian = veterinarian,
                Reason = reason,
                Summary = summary,
                Cost = cost,
                SourceDocumentId = G(sourceDocumentId),
            };
            db.Visits.Add(v);
            Audit(db, "create", "visit", v.Id, v.PetId, new { }, v);
            await db.SaveChangesAsync();
            await AssertPetFactAsync(v.PetId, v.Id, "visit", v, v.SourceDocumentId);
            return Ser(new { v.Id });
        });

    [
        McpServerTool(Name = "record_vaccination"),
        Description("Records a vaccination, with the next due date if the record gives one.")
    ]
    public Task<string> RecordVaccination(
        string pet,
        string vaccine,
        [Description("yyyy-MM-dd")] string administeredOn,
        string? nextDueOn = null,
        string? lotNumber = null,
        string? manufacturer = null,
        string? visitId = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("record_vaccination", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var v = new Vaccination
            {
                PetId = p.SubjectId,
                Vaccine = vaccine,
                AdministeredOn = D(administeredOn)!.Value,
                NextDueOn = D(nextDueOn),
                LotNumber = lotNumber,
                Manufacturer = manufacturer,
                VisitId = G(visitId),
                SourceDocumentId = G(sourceDocumentId),
            };
            db.Vaccinations.Add(v);
            Audit(db, "create", "vaccination", v.Id, v.PetId, new { }, v);
            await db.SaveChangesAsync();
            await AssertPetFactAsync(v.PetId, v.Id, "vaccination", v, v.SourceDocumentId);
            return Ser(new { v.Id });
        });

    [
        McpServerTool(Name = "record_medication"),
        Description(
            "Records a medication a pet is or was on, including an optional explicit review or renewal due date."
        )
    ]
    /// <summary>Records a pet medication and its optional explicit review or renewal date.</summary>
    /// <param name="pet">The pet's name.</param>
    /// <param name="name">The medication name.</param>
    /// <param name="dose">The recorded dose.</param>
    /// <param name="route">The recorded route.</param>
    /// <param name="frequency">The recorded frequency.</param>
    /// <param name="startedOn">The start date in yyyy-MM-dd format.</param>
    /// <param name="endedOn">The end date in yyyy-MM-dd format.</param>
    /// <param name="nextDueOn">An explicit review or renewal date in yyyy-MM-dd format.</param>
    /// <param name="reason">The recorded reason.</param>
    /// <param name="sourceDocumentId">The source document identifier.</param>
    /// <returns>The new medication identifier.</returns>
    public Task<string> RecordMedication(
        string pet,
        string name,
        string? dose = null,
        string? route = null,
        string? frequency = null,
        string? startedOn = null,
        string? endedOn = null,
        string? nextDueOn = null,
        string? reason = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("record_medication", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var m = new Medication
            {
                PetId = p.SubjectId,
                Name = name,
                Dose = dose,
                Route = route,
                Frequency = frequency,
                StartedOn = D(startedOn),
                EndedOn = D(endedOn),
                NextDueOn = D(nextDueOn),
                Reason = reason,
                SourceDocumentId = G(sourceDocumentId),
            };
            db.Medications.Add(m);
            Audit(db, "create", "medication", m.Id, m.PetId, new { }, m);
            await db.SaveChangesAsync();
            await AssertPetFactAsync(m.PetId, m.Id, "medication", m, m.SourceDocumentId);
            return Ser(new { m.Id });
        });

    [
        McpServerTool(Name = "record_condition"),
        Description(
            "Pets-only: records a diagnosis or ongoing condition for the named pet. Status is Active, Chronic, or Resolved. The pet argument must identify a pet in this household; this does not create a person's Health Lens condition."
        )
    ]
    public Task<string> RecordCondition(
        string pet,
        string name,
        string status = "Active",
        string? onsetOn = null,
        string? resolvedOn = null,
        string? notes = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("record_condition", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var c = new Condition
            {
                PetId = p.SubjectId,
                Name = name,
                Status = status,
                OnsetOn = D(onsetOn),
                ResolvedOn = D(resolvedOn),
                Notes = notes,
                SourceDocumentId = G(sourceDocumentId),
            };
            db.Conditions.Add(c);
            Audit(db, "create", "condition", c.Id, c.PetId, new { }, c);
            await db.SaveChangesAsync();
            await AssertPetFactAsync(c.PetId, c.Id, "condition", c, c.SourceDocumentId);
            return Ser(new { c.Id });
        });

    [
        McpServerTool(Name = "record_measurement"),
        Description(
            "Pets-only: records one measured value for the named pet, such as weight, a lab result, or temperature. Use UCUM units (kg, mg/dL, ...) and keep the reference range text from the lab if given. The pet argument must identify a pet in this household; this does not create a person's Health Lens measurement."
        )
    ]
    public Task<string> RecordMeasurement(
        string pet,
        string kind,
        decimal value,
        [Description("yyyy-MM-dd")] string observedOn,
        string? unit = null,
        string? referenceRange = null,
        string? code = null,
        string? visitId = null,
        string? sourceDocumentId = null
    ) => ToolErrors.RunAsync("record_measurement", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var p = await FindPet(db, pet);
            var m = new Measurement
            {
                PetId = p.SubjectId,
                Kind = kind,
                Value = value,
                Unit = unit,
                ObservedOn = D(observedOn)!.Value,
                ReferenceRange = referenceRange,
                Code = code,
                VisitId = G(visitId),
                SourceDocumentId = G(sourceDocumentId),
            };
            db.Measurements.Add(m);
            Audit(db, "create", "measurement", m.Id, m.PetId, new { }, m);
            await db.SaveChangesAsync();
            await AssertPetFactAsync(m.PetId, m.Id, "measurement", m, m.SourceDocumentId);
            return Ser(new { m.Id });
        });

    [
        McpServerTool(Name = "import_document"),
        Description(
            "Imports a PDF, image, or text file (up to 50 MB) from the configured Pending folder. Pass only a filename, never a path. The file is moved to Processed after import."
        )
    ]
    public Task<string> ImportDocument(
        [Description(
            "Filename directly inside the configured Pending folder; paths are not accepted"
        )]
            string fileName,
        string? pet = null,
        string? notes = null
    ) => ToolErrors.RunAsync("import_document", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var household = await Household(db);
            Guid? subjectId = pet is null ? null : (await FindPet(db, pet)).SubjectId;
            var (doc, already) = await documents.ImportAsync(
                household.Id,
                subjectId,
                Domain,
                fileName,
                notes
            );
            return Ser(
                new
                {
                    doc.Id,
                    doc.FileName,
                    alreadyImported = already,
                }
            );
        });

    [
        McpServerTool(Name = "import_pet_portal_records"),
        Description(
            "Imports visits, weights, and vaccinations copied from one pet's user-visible clinic portal into the local Pets record. The agent must not call a clinic-only API or pass login credentials. Ask the user to sign in themself, use only records visible in their session, and get the user's confirmation before calling this write tool. Include only fields actually shown; do not infer missing details. The submitted structured snapshot is retained as a private source document and each imported record links to it. This tool is local-only and is not exposed by the remote Gateway."
        )
    ]
    /// <summary>Imports owner-visible portal visits, weights and vaccinations for one pet after the owner confirmed them.</summary>
    /// <param name="pet">The existing household pet's name.</param>
    /// <param name="recordsJson">The visible portal records as JSON.</param>
    /// <returns>JSON with the source document id and imported and skipped counts.</returns>
    public Task<string> ImportPetPortalRecords(
        [Description("The existing household pet's name")] string pet,
        [Description(
            "JSON object with visits [{date:'yyyy-MM-dd', clinic?, reason?, summary?}], weights [{date:'yyyy-MM-dd', value:number, unit:'kg'|'g'|'lb'|'oz'}], and vaccinations [{vaccine, date:'yyyy-MM-dd', nextDueOn?, manufacturer?, lotNumber?}]. Include only data visible in the signed-in owner's portal."
        )]
            string recordsJson
    ) => ToolErrors.RunAsync("import_pet_portal_records", async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            var household = await Household(db);
            var p = await FindPet(db, pet);
            await using var core = await coreFactory.CreateDbContextAsync();
            var result = await PetPortalImporter.ImportAsync(
                db,
                core,
                documents,
                household,
                p,
                recordsJson
            );
            return Ser(result);
        });

    // --== HELPERS ==-- //

    private const string Domain = "pets";

    private static void Audit(
        PetsDbContext db,
        string action,
        string kind,
        Guid recordId,
        Guid? petId,
        object before,
        object? after
    )
    {
        var identity = AuditContext.Current;
        db.ChangeLog.Add(
            new ChangeLogEntry
            {
                Action = action,
                Kind = kind,
                RecordId = recordId,
                PetId = petId,
                Before = Ser(before),
                After = after is null ? null : Ser(after),
                Actor = identity.Actor,
                Origin = identity.Origin,
                RequestId = identity.RequestId,
            }
        );
    }

    private static string Ser(object o) => JsonSerializer.Serialize(o, Json);

    private async Task AssertPetFactAsync(
        Guid petId,
        Guid recordId,
        string kind,
        object value,
        Guid? sourceDocumentId = null,
        string? sourceKind = null
    )
    {
        await using var core = await coreFactory.CreateDbContextAsync();
        var subject = await core.DataSubjects.FirstAsync(s => s.Id == petId);
        await PetFactClaims.AssertAsync(
            core,
            subject.HouseholdId,
            petId,
            recordId,
            value,
            sourceDocumentId,
            sourceKind
        );
    }

    private static DateOnly? D(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null
        : DateOnly.TryParseExact(
            s,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var d
        )
            ? d
        : throw new ArgumentException($"'{s}' is not a valid yyyy-MM-dd date.");

    private static Guid? G(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null
        : Guid.TryParse(s, out var g) ? g
        : throw new ArgumentException($"'{s}' is not a valid id.");

    private static async Task<Household> Household(PetsDbContext db) =>
        await db.Households.OrderBy(h => h.CreatedAt).FirstOrDefaultAsync()
        ?? throw new ToolException("No household exists. Run the Pets Lens with --migrate first.");

    /// <summary>Throws if any of the names is already the name or an alias of a different pet.</summary>
    private static async Task EnsureNamesFree(
        PetsDbContext db,
        IEnumerable<string> names,
        Guid? exceptPetId
    )
    {
        var wanted = names.Select(n => n.Trim().ToLower()).Where(n => n.Length > 0).ToList();
        var all = await db.Pets.Include(p => p.Subject).Include(p => p.Aliases).ToListAsync();
        foreach (var p in all.Where(p => p.SubjectId != exceptPetId))
        {
            var taken = p
                .Aliases.Select(a => a.Alias)
                .Append(p.Subject!.DisplayName)
                .FirstOrDefault(x => wanted.Contains(x.ToLower()));
            if (taken is not null)
                throw new ToolException(
                    $"'{taken}' is already the name or alias of {p.Subject!.DisplayName}."
                );
        }
        if (wanted.Count != wanted.Distinct().Count())
            throw new ToolException("The same name or alias was given twice.");
    }

    private static async Task<Pet> FindPet(PetsDbContext db, string name)
    {
        var n = name.Trim().ToLower();
        var all = await db.Pets.Include(p => p.Subject).Include(p => p.Aliases).ToListAsync();
        var matches = all.Where(p =>
                p.Subject!.DisplayName.ToLower() == n || p.Aliases.Any(a => a.Alias.ToLower() == n)
            )
            .ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new ToolException($"No pet named '{name}'. Use list_pets to see names."),
            _ => throw new ToolException($"More than one pet is named '{name}'."),
        };
    }
}
