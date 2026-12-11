# Self-reported health facts and claims

- Status: Accepted
- Date: 2026-12-11
- Builds on: ADR-0008 (FHIR R4), ADR-0009 (provenance), ADR-0015 (fact claims and conflicts), ADR-0017 (person access), ADR-0018 (Health Lens storage)

## Context

People know health facts that are absent from their provider records. A person may report their own over-the-counter medicine, condition, allergy or vaccination; an active guardian may report the same facts for a child. These assertions must be useful in the Health Lens without being mistaken for provider-authored or clinically verified records. Provider imports and household reports can also disagree, and the system must preserve both claims.

ADR-0018 stores versioned FHIR R4 resources in `health.resource` with provenance and sensitivity. ADR-0015 treats values as claims, preserves their source and assertion time, and surfaces conflicts rather than silently replacing a claim. This ADR applies those decisions to health facts entered by a person or guardian.

## Decision

**Storage and attribution.** Store each self-reported assertion as its own FHIR R4 resource in `health.resource`, using the same resource types as provider facts. Mark its source kind as `self_reported` in the Health Lens provenance columns and record the reporting Person, the subject Person, and the assertion timestamp. The reporter and subject are separate values: when a guardian reports for a child, the child remains the resource subject and the guardian is the reporter. Retain the original assertion and actor in claim history; a correction creates a new claim/version and does not rewrite the reporter or source of the earlier assertion. A stop action changes the claim's current status while retaining its history and audit trail.

Use the resource's native R4 source fields when they mean what the field says:

| Entry | FHIR R4 resource | Self-report mapping |
|---|---|---|
| Medication | `MedicationStatement` | `subject` is the person taking it; `informationSource` identifies the patient or guardian (`RelatedPerson`); `dateAsserted` records when it was reported. This is a statement of use, not a prescription or administration. |
| Condition | `Condition` | `subject` is the person; `asserter` identifies the patient or guardian; `recordedDate` records when first captured. Keep verification status unconfirmed unless a source actually supports a different status. |
| Allergy | `AllergyIntolerance` | `patient` is the person; `asserter` identifies the patient or guardian; `recordedDate` records when first captured. Do not imply clinical verification. |
| Vaccination | `Immunization` | `patient` is the person; set `primarySource` to false and `reportOrigin` to `recall` for a patient's or guardian's recollection. Because R4 has no reporter reference on `Immunization`, retain the reporter identity in Health Lens claim provenance and represent that reporter with a FHIR `Provenance` agent when exporting. Do not use `performer` to mean the reporter; it means who performed the immunization. |

When an internal reporter cannot be represented by a valid reference in the resource's native field, keep the identity in claim provenance and use a `Provenance` resource on FHIR export. Do not create a custom extension for the source marker. Preserve source codes and uncertainty as required by ADR-0008 and ADR-0015; do not infer a vaccination date, provider or administration from a person's recollection.

**Initial supported entry types.** The first write slice supports self-reported medications (`MedicationStatement`), conditions (`Condition`), allergies (`AllergyIntolerance`) and historical vaccinations (`Immunization`). A report that a vaccination occurred is not an immunization order or a clinically verified administration. Later entry types require a separate decision.

**Current lists.** Show self-reported claims in the same current medication, condition, allergy and vaccination lists as provider records, but retain each source claim. Give every self-reported row a persistent “Self-reported” badge and show who reported it and when. For a guardian report, state that the guardian reported it on behalf of the subject. Provider records retain their provider/source label. Never label a self-reported claim provider-confirmed, verified, prescribed or administered unless another source independently establishes that fact. A list may group matching claims for readability, but it must expose the source and status of each claim and must not discard or collapse their provenance.

**Disagreements.** Follow ADR-0015: retain both the provider claim and self-reported claim, open a conflict when they assert incompatible values, and surface the competing values and sources in the Health Lens conflict view. Do not let a provider import overwrite a self-report or a self-report overwrite a provider claim. A person with write access to the subject may resolve the conflict using the ADR-0015 choices (accept a source, keep the correction, or enter a new value); record the decision, actor and time. A self-report is not inherently higher priority than a provider claim, and a provider claim is not inherently verified merely because it came from a provider.

**Access, sharing and sensitivity.** Apply ADR-0017 to every read and write exactly as for other health resources: the subject and active guardians have access; another person needs an active grant covering the resource's sensitivity tier. Household membership and the identity of the reporter do not themselves grant access. A guardian may report for a child only while the guardianship permits that action. Each read, denial, creation, correction, stop and conflict resolution goes through the Health Lens authorization service and its access/change audit. Self-reporting does not lower sensitivity: classify each entry using the same health sensitivity rules as provider records, and grants without sensitive access continue to exclude sensitive claims. Sharing and revocation have the same effect as for all other Health Lens data.

## Consequences

- A self-reported fact is a source claim, not a substitute for a provider resource. The Health Lens must keep claim provenance available in list, detail and conflict responses.
- The Health Lens needs to persist and query source kind, reporter identity and assertion time alongside the FHIR resource. ADR-0015's shared claim model remains the authority for cross-source conflicts.
- FHIR R4 resource fields differ. In particular, Immunization has no reporter reference, so the Health Lens provenance and exported `Provenance` resource preserve the actor without misusing `performer`.
- The four initial resource types can be added without changing the file-import model in ADR-0018. Tools, duplicate handling and write confirmation are implementation decisions for the dependent write-tools issue.

## References

- [FHIR R4 MedicationStatement](https://hl7.org/fhir/R4/medicationstatement.html)
- [FHIR R4 Condition](https://hl7.org/fhir/R4/condition.html)
- [FHIR R4 AllergyIntolerance](https://hl7.org/fhir/R4/allergyintolerance.html)
- [FHIR R4 Immunization](https://hl7.org/fhir/R4/immunization.html)
- [FHIR R4 Provenance](https://hl7.org/fhir/R4/provenance.html)
