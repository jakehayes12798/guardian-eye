# Reviewed extraction of pet records from PDFs

- Status: Accepted
- Date: 2026-12-15
- Related: [Extract pet medical records from PDFs for human review #57](https://github.com/jakehayes12798/guardian-eye/issues/57); [ADR-0014](0014-pets-lens-and-veterinary-data-model.md); [ADR-0015](0015-sourced-fact-claims.md)

## Context

Clinics hand owners PDF records of visits, weights, vaccinations, medications and conditions. Typing them in by hand is slow, and an extractor that writes straight into the medical record would save its own mistakes (a misread day and month, a line about a different animal) as if they were facts. The issue asks for candidates that a person reviews beside the source, with nothing saved until they approve.

## Decision

- Extraction only stages candidates in `pets.extraction_candidate` (row-level security forced, like every household table). Each candidate keeps the page, the source line, the proposed values and its flags. No domain record, no fact claim and no household-visible change is made until a person approves that candidate.
- The extractor is rule-based and proposes only what a line states. Ambiguous dates (`03/04/2026`), malformed or nonexistent dates, missing values, a weight with no unit and a line that shows several dates or weights are left empty and flagged, never guessed. A flagged field must be supplied by the person in the corrections before approval. Lines under another patient's heading, and values that disagree with the document itself or with a record already saved, are flagged and need `confirmFlags=true`.
- Approval re-validates the values, re-checks for a duplicate or a conflict against the records as they are now, then saves the record, the audit rows and the candidate update in one transaction. The candidate is flipped from Pending to Approved atomically, so two approvals cannot both save. The sourced claim (ADR-0015, source kind `document`) is asserted after the commit and is idempotent; approving the same candidate again completes a claim that failed. Rejection is final and saves nothing.
- Provenance: the saved record keeps `SourceDocumentId`, the claim points at the same document, and the candidate row (found with `list_pet_extraction_candidates(recordId)`) keeps the page and excerpt for the life of the record. The corrected value is what is saved; the proposal stays on the candidate for audit.
- Text outside the recognized sections is only counted, never echoed, because it can hold the owner's contact details.
- The tools are local-only: `extract_pet_pdf_records` reads a file in the host's Pending folder and `approve_pet_extraction_candidate` writes medical records, so they are in neither Gateway allow-list.
- PDF text is read with `PdfPig` 0.1.16 (Apache-2.0, the official package from the UglyToad/PdfPig authors, no network access and no native code). The Finance Lens already read PDFs with a package named `UglyToad.PdfPig` 1.7.0-custom-5 whose nuget.org owner is not the PdfPig authors and whose package metadata carries no license or project URL. Two packages with the same assembly cannot load in the one Gateway process, so Finance was moved to the official package at the same time.

## Out of scope

OCR for scans and photos (a PDF with no selectable text is refused with the next step), lab values and measurements other than weight, non-PDF formats, portal sign-in, and any automatic import without review. A bulk approval tool and remote exposure are possible follow-ups.

## Consequences

- A wrong extraction costs a rejected candidate, not a wrong record.
- Supported layouts are those with the section headings and one record per line that the extractor recognizes; other layouts report that nothing was extracted and how to enter the records instead.
