# Pets Lens: species-agnostic model aligned to the FHIR patient-animal extension

- Status: Accepted
- Date: 2026-12-04

## Context

The household has six cats, with records currently in PDFs on Google Drive, and may add a dog or another animal later. The human health record is meant to follow HL7 FHIR R4 (ADR-0008), but FHIR R4 has no veterinary profile set. It does define the `patient-animal` extension (`http://hl7.org/fhir/StructureDefinition/patient-animal`) for a Patient who is an animal, with species (required), breed and genderStatus as CodeableConcepts. The extension is draft, maturity level 1, with example-strength bindings. The SNOMED CT Veterinary Extension (maintained by Virginia Tech's Veterinary Terminology Services Laboratory) is the established veterinary terminology.

## Decision

- A pet is a `DataSubject` of kind Pet (ADR-0007) plus a `pets.pet` profile row. Species is data, not schema: a dog or rabbit is another row, with no species-specific tables.
- Species, breed and reproductive status are stored as plain text with an optional code (SNOMED CT Veterinary where known), mirroring the extension. A later FHIR export maps a pet to `Patient` with `patient-animal`, visits to `Encounter`, vaccinations to `Immunization`, medications to `MedicationStatement`, conditions to `Condition`, and measurements to `Observation`.
- Storage is typed relational tables in the `pets` schema, owned by the Pets Lens, with foreign keys to the shared `core` schema (household, data subject, source document). Core tables are migrated by `CoreDbContext`; the Pets context maps them as excluded-from-migrations so it can reference them.
- Original documents are copied into a private store, named by content hash, and recorded in `core.source_document` (ADR-0009). Records link back to their source document. The store is not yet application-level encrypted; it relies on the host's disk encryption until ADR-0013 backups and encryption are built.
- Records from PDFs are entered by an AI agent reading the PDF and calling the typed tools. That is a human-supervised extraction, not an automated parser; wrong readings are possible and the source document link exists so they can be checked.

## Consequences

- Nothing here claims veterinary FHIR conformance; the extension is the only FHIR veterinary hook and is draft.
- The Pets Lens runs without authentication over stdio for local use. Per ADR-0007 and ADR-0012, individual authentication and node-side authorization must exist before it is reachable from a phone or by another household member.
