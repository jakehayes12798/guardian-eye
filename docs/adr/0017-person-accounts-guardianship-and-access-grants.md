# Person accounts, guardianship, and revocable access grants

- Status: Accepted (implemented for the Health Lens; Pets keeps the household allow-list)
- Date: 2026-12-05
- Builds on: ADR-0007 (household identity and authorization), ADR-0012 (OIDC identity)

## Context

ADR-0007 said household membership must not imply access to another adult's medical records, and that access grants must be auditable, revocable and scoped. Until now the gateway only decided whether a signed-in person was on an allow-list; nothing tied that person to a data subject, so every allowed user saw everything.

Health data needs real rules. The household's stated requirements:

- Adults can opt in to sharing their health data with each other and with their children's records visible to them.
- Children must never be able to see their parents' data.
- Any grant can be revoked at any time, by the person it protects.

## Decision

Authorization lives in the `core` schema so every domain can use it. The node enforces it on every call, in application code; tool descriptions and client behavior are not a security boundary.

**Identity link.** `core.person_account` maps an issuer-qualified login (`{issuer}|{sub}`, exactly the string the gateway already uses) to a Person data subject. The local stdio Lens identifies itself as `local`; `local` maps to the person who uses this PC. An unmapped caller has no person and sees no health data.

**Guardianship.** `core.guardianship` links a guardian Person to a child Person with a start date and an optional end date. An active guardianship gives the guardian authority over the child's records (read, and management of the child's grants). Ending the row (a child growing up) removes it. Guardianship is never implied by household membership or by being a parent in conversation; it is an explicit row.

**Grants.** `core.access_grant` records that a data subject lets another Person see a domain:

| Field | Meaning |
|---|---|
| subject | whose data it is |
| grantee | who may see it |
| domain | `health` today; finance later |
| includes sensitive | whether the sensitive tier is covered (see below) |
| level | `read` (write is reserved, not used yet) |
| created, expires, revoked | dates; a revoked or expired grant has no effect |

Access rule for caller P, subject S, domain D, sensitivity X:

1. P is S: allowed, all tiers.
2. P is an active guardian of S: allowed, all tiers.
3. An active grant from S to P for D exists, and either X is standard or the grant includes sensitive: allowed.
4. Otherwise denied.

Consequences of the rule: access is never reversed (a grant to a child from a parent does not let the child see the parent), never transitive (a grantee cannot re-share), and never inferred from household membership.

**Sensitivity tiers.** Every health record is `standard` or `sensitive`. Mental health, substance use, reproductive and genetic information default to sensitive; a provider (for example a psychiatry practice) can carry a default tier that its records inherit. A grant covers standard data unless it explicitly includes sensitive.

**Who may change grants.** The subject, or an active guardian of the subject, may create a grant. The subject, an active guardian, or the grantee may revoke it (a grantee can always drop their own access). Revocation takes effect on the next request.

**Remote use.** Listing grants, revoking grants and reading one's own access log are allowed over the remote connection. Creating grants is local-only for now: a prompt hidden in a document or web page must not be able to widen access through a phone assistant. This can be loosened deliberately later.

**Audit.** Two append-only tables, each protected by a database trigger like the pets change log:

- `core.grant_event`: every grant created, revoked or expired, with who did it.
- `core.access_log`: every read of a person's data by someone other than themself, and every denial: who, whose, domain, tool, count, request id.

A person can ask who has looked at their records.

## Consequences

- The gateway allow-list (`Gateway:Users`) still decides who may reach the gateway at all. The account link decides which people's data they can see. Adding a person now needs a row in `core.person_account` as well as the Auth0 and gateway steps in the operations guide.
- Children do not need accounts until they have a login. Their records exist from the start and are reachable through guardianship.
- Open decision: whether a guardian automatically sees a minor's sensitive tier. The first version says yes. Revisit before a child is old enough that this matters.
- Future hardening: Postgres row-level security keyed to the caller's person, as defense in depth. Not built.
- Pets are not migrated to this model; they stay household-shared.
