# HL7 FHIR R4 as the canonical healthcare interoperability model

- Status: Proposed
- Date: 2026-12-04

## Context

Healthcare information arrives from portals, provider APIs, patient exports, PDFs, and manual uploads. Provider-specific formats differ, but GuardianEye needs consistent historical queries and a path toward interoperability. The project explicitly chooses FHIR rather than inventing a proprietary clinical resource vocabulary.

## Decision

Adopt HL7 FHIR R4 (4.0.1) as the initial canonical healthcare interoperability target. Use the Firely .NET SDK for FHIR serialization, parsing, validation, and resource handling.

Initial resource coverage:

- Patient, RelatedPerson, Practitioner, Organization
- Observation, DiagnosticReport, Specimen
- Condition, AllergyIntolerance
- MedicationRequest, MedicationStatement, MedicationAdministration
- Encounter, Procedure, Immunization
- DocumentReference, Provenance

Use established terminologies where appropriate: LOINC for laboratory observations, UCUM for units, and SNOMED CT / ICD mappings where source data and licensing permit. Preserve source coding and display text; do not discard original codes when mapping to a standard terminology.

Store FHIR resources as versioned resources with stable internal identifiers and references. Keep original source documents and payloads separately in document storage (application-level encryption is planned, not built; see ADR-0014), with DocumentReference and Provenance linking them to normalized resources.

Do not claim that every portal is FHIR-compatible. Each provider adapter may use APIs, standards-based exports, permitted browser automation, PDF extraction, or manual import, then map the result into FHIR. Mapping must preserve uncertainty and source provenance rather than fabricate clinical certainty.

## Consequences

- FHIR R4 is the health domain's canonical interchange contract, not a requirement that every other Lens use FHIR.
- Validate resources against the R4 specification and maintain mapping tests for each provider.
- Keep source identifiers, original codes, units, timestamps, and document links.
- Begin with read-only health tools; do not write clinical data back to provider systems.
