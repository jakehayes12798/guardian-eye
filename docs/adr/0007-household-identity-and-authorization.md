# Household identity, data subjects, and authorization

- Status: Accepted (implemented through ADR-0017: person accounts, guardianship, access grants and the access log. Pets keeps household-wide access and the Finance Lens applies the same person rules. See ADR-0016 for where enforcement runs today)
- Date: 2026-12-04

## Context

A household can include multiple adults, children, and pets. A provider login is not the same thing as the person whose records it exposes: one MyChart proxy account may access multiple patients, and one person may have records at multiple providers. Household membership must not imply unrestricted access to every adult's private medical or financial data.

## Decision

Model these concepts separately:

- **User / caller**: the authenticated human making the request.
- **Person**: a human represented in household records.
- **Pet**: an animal represented in household records.
- **Household**: the ownership and administration boundary.
- **Data subject**: the person, pet, or household to which a record belongs.
- **Provider connection**: an external account/session used to retrieve data; it may expose one or more data subjects.
- **Membership and access grant**: explicit relationships governing who may access which subjects and domains.

Every persisted record must carry a household boundary and an explicit data-subject reference where applicable. Household-level records such as utility bills may belong to the household itself; lab results belong to a person; veterinary records belong to a pet.

Resolve "my" from the authenticated caller's linked Person identity, never from conversational inference. A request for another adult's records requires an explicit grant. Pet records may be shared with designated household members. Children require guardian relationships and age-aware access rules, with a future transition process as they mature.

Authorization is enforced inside the household node for every tool invocation and every subject-specific query. The gateway may authenticate and route, but the node is the final policy enforcement point. Never trust arbitrary identity headers supplied by an MCP client.

## Consequences

- Household membership and record access are separate concepts.
- Access grants must be auditable, revocable, and scoped by subject and domain.
- The schema must support guardian relationships and changing legal/consent status without assuming all household data is shared.
- Tests must prove that one member cannot retrieve another member's records without authorization.
