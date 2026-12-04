# Pets database schema

Draft. PostgreSQL, two schemas. Generated from the EF Core model; the migrations in `GuardianEye.Data/Migrations` and `GuardianEye.Lens.Pets/Migrations` are the source of truth. Column names are PascalCase in the database.

## `core` (shared, owned by GuardianEye.Data)

| Table | Columns |
|---|---|
| `household` | Id, Name, CreatedAt |
| `data_subject` | Id, HouseholdId, Kind (Person, Pet, Household), DisplayName, CreatedAt. Unique per household, kind and name. |
| `source_document` | Id, HouseholdId, SubjectId, Domain, FileName, ContentType, Sha256, SizeBytes, StoragePath, ImportedAt, Notes. Unique per household and hash. |

## `pets` (owned by GuardianEye.Lens.Pets)

`pets.pet` shares its key with a Pet-kind `data_subject`, so a pet's name lives in `core.data_subject.DisplayName`.

| Table | Columns |
|---|---|
| `pet` | SubjectId, Species, SpeciesCode, Breed, BreedCode, ReproductiveStatus (Neutered or Intact), Sex, Color, BirthDate, BirthDateApproximate, AcquiredOn, **Status** (Active, Deceased, Missing; default Active), **StatusDate** (date of death or of going missing), Microchip, Notes |
| `pet_alias` | Id, PetId, Alias, AliasKey (lowercased, generated; unique across the household). Other names a pet goes by; matched like the main name. |
| `visit` | Id, PetId, Date, Clinic, Veterinarian, Reason, Summary, Cost, SourceDocumentId |
| `vaccination` | Id, PetId, Vaccine, AdministeredOn, NextDueOn, LotNumber, Manufacturer, VisitId, SourceDocumentId |
| `medication` | Id, PetId, Name, Dose, Route, Frequency, StartedOn, EndedOn, Reason, SourceDocumentId |
| `condition` | Id, PetId, Name, Status (Active, Chronic, Resolved), OnsetOn, ResolvedOn, Notes, SourceDocumentId |
| `measurement` | Id, PetId, Kind, Value, Unit, ObservedOn, ReferenceRange, Code, VisitId, SourceDocumentId |

Deleting a pet cascades to its visits, vaccinations, medications, conditions and measurements. Deleting a source document only clears the link on those rows.

## Active pets only by default

`pet.Status` controls what the MCP tools show. `list_pets`, `get_upcoming_due` and `list_documents` return only Active pets unless `includeInactive` is true. Any tool that takes a pet name (for example `get_pet_record`) works for any pet asked for by name, including Deceased and Missing ones. The tool descriptions tell the AI to set `includeInactive` only when someone asks about all pets they have ever had.
