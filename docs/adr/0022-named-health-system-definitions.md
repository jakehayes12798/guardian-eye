# Named health-system definitions

- Status: Proposed
- Date: 2026-12-12
- Builds on: ADR-0004 (sources have no shared interface), ADR-0005 (secrets via Bitwarden), ADR-0008 (FHIR R4), ADR-0019 (connecting Epic records from chat)

## Context

ADR-0019 lets a person connect a health system from chat, but only a system listed in the gateway's settings. Today that list is `GuardianEye:Epic:Systems:<n>:*`, an array bound by position. The position is the only handle a system has:

- Prompts and errors from `republish-all.ps1` say "system 0" and "system 1", so the person has to remember which portal is which. `Name` is optional, and nothing asks for it.
- The installer, the prompt script and the tests each find systems with the pattern `Systems:\d+`.
- The `Epic` namespace is also used for Oracle Health and eClinicalWorks/Healow systems (ADR-0019, #190), where it misleads.
- List binding is by position. Whether a gap in the numbering shifts positions, and so which key a validation error names, has not been checked.

What the index does not do: it never reaches the database. A stored connection keeps its normalized `FhirBase` and the client id it was made with, and a sign-in finds its system with `EpicWebOptions.Find(fhirBase)`. The FHIR address is already the real identity of a system. The index is only a way to write settings down.

Two constraints shape any fix:

- Real provider identities stay out of the public repository. #190 replaced real health-system names in the docs with placeholders, and the Healow setup notes keep the practice, tenant endpoint and app registration in private configuration.
- A person should only have to register credentials for portals they use. A system that is not defined must cost nothing.

## Decision (proposed)

Replace the positional list with **health-system definitions**: named records in private gateway configuration, keyed by a stable **slug**.

1. **Definition.** Each definition lives under `GuardianEye:HealthSystems:<slug>:*` and has the fields `EpicSystem` has today: `FhirBase`, `Name`, `ClientId` or `ClientIdSecretId`, `ClientSecretId`, `PublicClient` and `TrustedAuthorizationHost`. A slug is lowercase letters, digits and hyphens, for example `example-system`, and does not change once chosen. `Name` becomes required, because it is what people read.
2. **Identity does not move.** A connection is still identified by its normalized FHIR address, as now. The slug is a configuration handle and display key. Renaming a slug changes nothing in the database. Changing a definition's `FhirBase` defines a different system.
3. **Everything human-facing uses the name.** Prompts, errors, `list_connectable_health_systems` and the installer's output show `Name` (and the FHIR host where it helps), never a position.
4. **Only defined systems cost anything.** Prompting and validation iterate the definitions that exist. A portal nobody uses has no definition, no secret and no prompt.
5. **Fixed destinations are unchanged.** As in ADR-0019, only a defined system can be connected, and the assistant cannot add or edit a definition. Definitions change only on the host, in private configuration.
6. **The public repository holds the schema, not the catalog.** It documents the fields and ships synthetic examples only. It does not list real health systems or practices, including ones whose endpoints are public vendor information, so the repository does not reveal which providers a household uses.
7. **Migration.** For one release the gateway reads both `GuardianEye:Epic:Systems:<n>:*` and the new keys, and a script converts the old entries: it proposes a slug from `Name` (or the FHIR host), asks the person to confirm, writes the new keys and then removes the old ones. Shared Epic settings (`RedirectUri`, `TokenProjectId`, the default client id) move in the same change or stay under `GuardianEye:Epic` until a later one; see the open questions.

## Alternatives considered

- **Keep indexes and prompt for `Name`.** This is the interim change already proposed for the republish scripts. It fixes the prompts, but the index stays the handle, a gap in numbering stays a hazard, and every script keeps its own pattern for finding systems.
- **A public catalog of known systems in the repository.** It would let a household enable a system by slug alone. Rejected because it publishes which providers the project's own household uses and conflicts with #190. A vendor-generic entry, such as a public sandbox, could still be shipped.
- **Definitions stored in the database and editable from chat.** Rejected: ADR-0019 depends on the assistant being unable to choose where a sign-in or a client secret goes. Making the destination list writable from chat would remove that.

## Consequences

- Prompts and errors name the portal. A second household member with different portals defines their own set without renumbering anything.
- No database migration. Existing connections keep working, because they carry their FHIR address and client id.
- The cost is a real refactor: `EpicWebOptions` binding changes from a list to a dictionary, and the installer's key filter, `gateway-secret-prompts.ps1`, the tests and `docs/operations.md` all change. Old configuration needs the one-time conversion.
- ADR-0004 is not affected. A definition is configuration data, not a Source interface, and each Lens still owns its own provider adapters.
- ADR-0005 is not affected. Definitions hold secret ids, never secret values.

## Open questions

1. Where do definitions live: only in private configuration (recommended), or also as public vendor-generic entries?
2. Do the shared settings move to `GuardianEye:HealthSystems` now, or stay under `GuardianEye:Epic` for a later change?
3. How long does the old `Systems:<n>` form stay readable?
4. Who chooses a slug: the person at the prompt, or derived from `Name` with confirmation?
5. Is a `Vendor` field useful (Epic, Oracle Health, eClinicalWorks/Healow), or is the FHIR address and `PublicClient` enough?
6. What does scheduled refresh do for a stored connection whose FHIR address no longer has a definition: keep refreshing, pause with a visible status, or fail? This has not been checked in the current code.
7. Does a gap in the old numbering shift positions in the bound list? Check this before the migration script relies on it.
