# Time-limited pet care shares

- Status: Proposed in the implementing PR for #62.
- Builds on ADR-0017 household access and the household row-level policies.

## Decision

The host operator designates one linked, write-enabled Auth0 login as the share owner with `Gateway:PetCareShareOwner`. That owner selects named pets and an expiry of one to 168 hours. The gateway returns a link once and stores only the SHA-256 digest of its randomly generated 256-bit credential. The owner can revoke a share by its separate identifier.

The link carries the credential in a browser fragment, which the reader removes from the address bar and sends in a JSON POST over HTTPS. The landing page and response are private and non-cacheable. The recipient receives a pet name, vaccine names and dates, and current medication names, dates, doses, routes and schedules. The share carries no account or management authority. Documents, notes, visits and contact information are outside the projection.

The read query checks the credential digest, expiry, revocation, and selected pets in the same database statement. It runs under the existing gateway database role and household session, with row-level security forced on the share table and on the record tables. The lookup cannot establish or switch household scope.

The Pets audit records successful and refused reads, creation and revocation. Entries contain the share ID when available, outcome and request metadata. Credential values, hashes and care fields are excluded. The anonymous endpoint has its own rate limit, and invalid, expired and revoked credentials receive the same response.
