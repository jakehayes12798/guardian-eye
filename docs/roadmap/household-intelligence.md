# Household intelligence roadmap

Status: proposal. This document describes a direction and implementation slices; it does not claim the proposed capabilities are implemented.

GuardianEye should evolve from a collection of domain tools into a dependable household information and action layer. The five capabilities below build on the existing Lens/Gateway architecture. The household node remains the system of record and the authority for identity, authorization, provenance, and action execution.

## Guiding constraints

- **The node is authoritative.** AI clients are untrusted requesters, not authorization authorities. Every read and write is authorized on the household node against the authenticated caller and explicit data subject.
- **Read before write.** Query, synchronization, and mutation are separate operations. A provider outage must not erase imported history.
- **Evidence travels with facts.** Preserve source, subject, observation/effective time, ingestion time, freshness, and confidence or verification state. AI-generated summaries are derived views, never the canonical record.
- **Least privilege by default.** Read-only access is the default. Sensitive domains and actions require explicit grants and, where appropriate, step-up approval.
- **Humans remain in control.** No irreversible, financial, medical, or external side effect should happen merely because an AI inferred intent. Preview, confirmation, idempotency, and audit are first-class.
- **Cloud boundary is explicit.** Only the minimum tool response needed for a task leaves the home node. Local storage does not imply that cloud AI responses remain local.
- **Graceful degradation.** Each Lens reports availability and data freshness independently; one failed provider should not make unrelated domains unusable.

## Capability 1: Cross-domain intelligence

**Outcome:** An authorized assistant can answer a question that needs multiple domains without creating a universal, untyped data model.

### Design

1. Keep domain ownership in each Lens. Bills, Finance, Health, Pets, Media, and future Smart Home Lenses own their schemas, source adapters, and domain-specific authorization checks.
2. Add a small set of Gateway-level discovery and orchestration primitives: available domains, tool capabilities, subject scope, and source freshness. Prefer AI-side composition of narrowly scoped tools initially; introduce server-side aggregation only for stable, repeatable use cases.
3. Standardize a thin response envelope for cross-domain composition: subject, source/domain, observed/effective time, retrieved-at time, freshness, and warnings. Do not flatten clinical, financial, and pet records into one generic fact table.
4. Make partial results explicit. A missing or stale Lens must be reported as unavailable/stale, not silently interpreted as “nothing found.”
5. Add integration tests that prove both useful joins (e.g. upcoming household obligations plus appointments) and denied joins across unauthorized subjects.

### Delivery slices

- Inventory existing Gateway tools and their domain/subject requirements.
- Define the minimal capability/freshness metadata contract.
- Implement one read-only cross-domain question end to end.
- Add authorization and partial-failure tests.

Related backlog: #58 Cross-domain questions; #18 fact claims/conflict resolution; #20 ingestion envelopes and sync history.

## Capability 2: Proactive assistance

**Outcome:** GuardianEye can surface timely, useful attention items instead of waiting for a person to ask.

### Design

1. Build a scheduler/worker as a separate host responsibility, not inside an interactive MCP request. It evaluates due checks and provider synchronization jobs.
2. Start with deterministic rules over existing records: due dates, medication schedules, appointments, bill due dates, stale provider syncs, backup failures, and expiring shares.
3. Use a durable notification/outbox table. Each alert records its rule, subject, evidence, created time, delivery attempts, delivery state, and acknowledgement/snooze state.
4. Support per-person channels, quiet hours, severity, frequency caps, and deduplication. Avoid sending sensitive health or financial detail in lock-screen notifications.
5. Treat alerts as suggestions with evidence and links back to records. Do not mutate provider data or take consequential action automatically.
6. Add health checks for scheduler lag, failed jobs, undelivered notifications, and provider freshness.

### Delivery slices

- Define alert/notification schema and rule contract.
- Implement one low-risk rule (e.g. upcoming pet medication or appointment).
- Add acknowledgement, snooze, deduplication, and quiet hours.
- Add a delivery adapter and operational monitoring.

Related backlog: #56 vaccine and medication reminders; #46 health checks and alerts; #49 recovery documentation.

## Capability 3: Longitudinal household memory

**Outcome:** Records become useful histories: what changed, when it changed, where it came from, and what is still believed to be true.

### Design

1. Continue the provenance-first model: retain source identity, source record identifier, data subject, observed/effective time, ingestion time, and raw-document reference where applicable.
2. Keep immutable source observations and versioned normalized records. Corrections create new versions or superseding claims; they do not silently overwrite history.
3. Resolve conflicts explicitly with source precedence, verification state, and human review for ambiguous or high-impact facts. Preserve competing claims when they cannot safely be reconciled.
4. Build read models for timelines, trends, and “current snapshot” views from canonical records. Mark inferred or AI-generated summaries as derived, timestamped, and rebuildable.
5. Use semantic/vector retrieval only as an index over authorized records, never as the source of truth or a bypass around subject-level authorization.
6. Define retention, correction, export, and deletion behavior for source files, normalized data, derived summaries, audit logs, and backups.

### Delivery slices

- Complete provenance and versioning coverage across existing Lenses.
- Add shared timeline queries while retaining domain-owned records.
- Add freshness and conflict indicators to summaries.
- Test rebuildability and deletion/retention behavior.

Related backlog: #18 fact claims and conflict resolution; #19 source on every domain record; #20 ingestion envelopes and sync history; #57 assisted PDF extraction with human review.

## Capability 4: Household collaboration and sharing

**Outcome:** Household members can collaborate without turning household membership into blanket access to one another's private records.

### Design

1. Keep caller identity distinct from the person whose records are being accessed. Resolve “my records” from the authenticated account-to-person link, never conversational guesses.
2. Model access as explicit grants over a data subject, domain, operation, and optional record category. Support read, write, share, and administrative capabilities separately.
3. Preserve guardian/child relationships as explicit relationships with narrowly defined authority. A guardian relationship must not grant access to another adult's records.
4. Make sharing recipient-specific, purpose/subject scoped, revocable, and optionally time-limited. Exclude sensitive categories by default unless the data owner explicitly includes them.
5. Audit every access to another person's records and every grant/revocation. Provide a person-facing access history.
6. Add negative authorization tests for every Lens and for cross-domain aggregation. Authorization must be enforced at the node, not only in the Gateway or AI client.

### Delivery slices

- Finish the common subject/grant model and trusted identity propagation.
- Apply identical authorization semantics to every Lens.
- Add expiring grants and a review/revoke experience.
- Add multi-person tests, including guardian boundaries and sensitive-category exclusions.

Related backlog: #23–#27 identity, grants, and audit; #32 second household member; #62 time-limited read-only pet-sitter access; ADR-0017 health sharing rules.

## Capability 5: Safe agentic workflows

**Outcome:** An assistant can carry out explicitly authorized household tasks, with clear approval boundaries and a complete record of what happened.

### Design

1. Introduce a server-owned action catalog. Every action declares its domain, required permission, data subject, risk class, reversibility, required inputs, and whether approval is mandatory.
2. Keep read tools separate from mutation tools. Do not expose arbitrary SQL, shell access, browser sessions, or generic provider credentials to the model.
3. Use a two-phase pattern for consequential actions: prepare/preview returns the exact proposed change and its evidence; confirm executes that immutable proposal. Bind confirmation to the caller, proposal hash, expiry, and idempotency key.
4. Require explicit confirmation for external side effects and all high-impact or irreversible actions. Some actions should remain human-only even if a provider API technically permits automation.
5. Persist workflow state and action receipts. Record requester, approver, subject, permission decision, inputs (redacted where necessary), result, provider reference, timestamps, and compensation/rollback outcome.
6. Make retries safe with idempotency keys and provider-specific reconciliation. For multi-step tasks, use a durable state machine with compensating actions rather than pretending distributed transactions exist.
7. Start with reversible, low-risk tasks such as creating an internal reminder. Add provider writes only after the permission, audit, retry, and recovery paths are proven.

### Delivery slices

- Define action metadata and risk taxonomy.
- Implement prepare/confirm for one internal, reversible action.
- Add idempotency, expiry, audit receipts, and denial tests.
- Add provider mutations one at a time with documented rollback/compensation.

New backlog candidate: safe action catalog and prepare/confirm workflow. Existing read/write separation and node-side authorization decisions remain prerequisites.

## Recommended implementation order

1. **Operational confidence:** prove Gateway/Funnel/Auth0 end to end; add readiness checks and alerting before expanding the surface area.
2. **Authorization and provenance:** finish subject-level access tests and consistent source/freshness metadata.
3. **Cross-domain read-only slice:** demonstrate one valuable question with explicit partial-result and access-denial behavior.
4. **Longitudinal read models:** timelines and current snapshots from versioned canonical records.
5. **Proactive assistance:** durable rule evaluation and low-risk notifications.
6. **Safe actions:** internal reversible action first; provider writes only after approval and recovery controls.
7. **Broader collaboration:** expand sharing UX and per-domain grants as each Lens is ready.

## Definition of done for the overall direction

- Every result is attributable to a data subject, source, and retrieval/observation time.
- Every operation is authorized on the household node.
- Partial outages and stale data are visible to the caller.
- Reads cannot accidentally trigger writes or provider synchronization.
- Mutations are previewable, permission-checked, idempotent, auditable, and recoverable.
- A household member can inspect and revoke access without relying on an AI assistant to enforce the boundary.
- Backups and restore tests cover canonical records, documents, workflow receipts, and audit data under the documented retention policy.
