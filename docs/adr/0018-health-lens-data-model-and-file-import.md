# Health Lens data model and file import

- Status: Accepted (first slice; refines ADR-0008 and ADR-0009 for the Health Lens)
- Date: 2026-12-05
- Builds on: ADR-0008 (FHIR R4), ADR-0009 (provenance), ADR-0015 (fact provenance), ADR-0017 (accounts, guardianship, grants)

## Context

Health records arrive from several kinds of source (portal exports, C-CDA files, FHIR bundles, PDFs, later live feeds and a phone's Health Connect store) and belong to individual people with strict, revocable sharing rules. The first slice must store them faithfully, keep their origin, and enforce ADR-0017 on every read. Live feeds are researched separately ([health-live-feeds.md](../architecture/health-live-feeds.md)) and will reuse the same storage.

## Decision

A new `health` schema owned by `GuardianEye.Lens.Health`, with its own migrations and history table, like the Pets Lens.

**Storage.** Each clinical fact is one row in `health.resource`: the FHIR R4 resource kept as `jsonb`, plus indexed columns pulled out for querying (subject, resource type, effective date, primary code and display, sensitivity, provider, source document). Resources are versioned: a changed re-import adds a new version and marks the old one superseded; nothing is overwritten. An identical resource (same content hash) for the same subject is skipped, so importing the same file twice is harmless.

| Table | Purpose |
|---|---|
| `health.provider` | An organization that produced records: name, kind, default sensitivity, notes |
| `health.resource` | Versioned FHIR resources with provenance columns |
| `health.ingest_run` | One import: who, which provider and document, counts, warnings, mapper version |
| `health.change_log` | Append-only audit of creates, updates, imports and deletions, with actor, origin and request id (same pattern as `pets.change_log`) |

Source documents reuse `core.source_document` with domain `health` and the person as subject. Document listing and reading go through the same access check as resources; health documents never appear in Pets tools.

**Provenance.** Every resource keeps its provider, source record id, source document, ingest run, mapping version and content hash (ADR-0009). Source time (when the fact was true) is separate from import time. Original codes and display text are kept as the source gave them; no code is invented.

**Sensitivity.** Each resource carries `standard` or `sensitive`. It inherits its provider's default unless the import or a later edit says otherwise; the more sensitive of the two wins on import so records are never silently downgraded.

**Import.** `import_health_file(fileName, person, provider)` is local-only and uses the same sandbox as the pets import: files are read only from the Pending folder, no paths or links, one read for hash and copy, then moved to Processed. By file type:

- **FHIR R4 Bundle (`.json`):** parsed on the server into resources. Supported entries are deserialized with the Firely R4 model and validated against the R4 core profiles; the original resource JSON is retained. Validation problems are recorded as redacted counts while retaining the resource for review. Unsupported entries are counted and reported, not dropped silently.
- **PDF and other documents:** stored as a source document and recorded as a `DocumentReference`; no facts are extracted automatically. An assistant may read the document and record facts through the record tools, flagging anything it inferred (ADR-0015).
- **C-CDA XML:** stored as a source document and as a `DocumentReference` in this slice. Deterministic conversion to FHIR resources is the next step; it is not guessed at here.

**Authorization.** Every read goes through one service that applies ADR-0017 and writes to `core.access_log`. Tool descriptions and client behavior are not trusted. Imports and corrections require the caller to be the subject or an active guardian.

**Tools (first slice).**

| Tool | Remote | Purpose |
|---|---|---|
| `list_health_people` | yes | Whose records the caller may see, and at what level |
| `search_health_records` | yes | Search one person's records by type, text and date range; compact results |
| `get_health_record` | yes | One record in full |
| `list_health_documents` | yes | Imported documents the caller may see |
| `list_health_shares`, `revoke_health_share` | yes | See and withdraw grants |
| `get_health_access_log` | yes | Who has looked at my records |
| `share_health_data` | no | Create a grant (local only, ADR-0017) |
| `import_health_file` | no | Import from the Pending folder |

Remote tools are added to the gateway allow-list only for callers with a mapped person account.

## Consequences

- Plain `jsonb` keeps every field a source sent, at the cost of weaker built-in validation. Full Firely validation and C-CDA conversion are follow-ups.
- Because answers pass through a cloud AI model, a person who shares a grant, or asks about their own records from a phone, accepts that those results leave the home PC (ADR-0007 consequence). Each adult should agree to this for their own data.
- The gateway database role gets the `health` schema in the installer; `health.change_log` is append-only for it.
- Live feeds, Health Connect and aggregators will write through the same ingest run and provenance columns.
