# GuardianEye

GuardianEye is a private, household-first MCP system that makes household data
(bills, finance, health, pets, smart home, ...) available to AI assistants through
one authenticated remote entry point.

## Deployment shape

The first household node runs on the user's existing Windows desktop PC, intended to
stay powered on 24/7. It hosts PostgreSQL, encrypted document storage, provider
adapters, domain Lenses, the MCP Gateway, and the Bitwarden Secrets Manager
integration. A future mini PC may replace the desktop without changing domain
architecture.

Only the authenticated HTTPS MCP entry point is remotely reachable. Database,
Bitwarden, document storage, admin interfaces, and individual Lens ports remain
private. Tailscale Funnel is a candidate for public HTTPS reachability; it is not
authentication. Remote access must use individual user authentication and
node-enforced authorization.

The PC is the system of record. If it is off or home internet is unavailable,
remote queries are unavailable. Automatic startup, service restart, health checks,
encrypted off-host backups, and tested restore procedures are part of the design.

## Language

**GuardianEye**:
The product as a whole: every Lens, federated behind one Gateway.
_Avoid_: Guardian Gaze (superseded name), hub

**Lens**:
One MCP server dedicated to a single life domain (e.g. Bills, Finance, Health, Pets).
A Lens may speak stdio for direct local use and Streamable HTTP for Gateway
registration. A generic existing MCP server or API wrapper may be registered directly
when suitable; a custom Lens is built when no generic option fits.

**Source**:
An abstraction inside a Lens for one specific provider or account (e.g.
`IBillSource`, implemented by `FirstEnergyBillSource`; a finance provider adapter;
or a health portal/export adapter). Each domain owns its own Source interfaces.
There is no universal `IDomainSource` parent interface (ADR-0004).

**Gateway**:
The authenticated MCP entry point that federates domain Lenses. It authenticates
the individual caller and routes requests. It is not the final authority for
record-level access: the household node independently validates trusted caller
context and authorizes the requested data subject.

**Household node**:
The private, household-owned runtime and system of record. Initially this is the
always-on Windows desktop PC. It hosts PostgreSQL, encrypted source documents,
provider adapters, Lenses, and the Gateway. The node is designed to move to a mini PC.

**Caller / User**:
The authenticated human making a request. The durable external identity is the
issuer-qualified OIDC subject, mapped to a local GuardianEye user.

**Person**:
A human represented in the household's records. A caller's identity is distinct
from the person whose records a provider connection can access.

**Pet**:
An animal represented in the household's records. Veterinary records are associated
with the pet as the data subject and may be shared with authorized household members.

**Data subject**:
The person, pet, or household to which a record belongs. "My records" resolves from
the authenticated caller's linked Person identity, not from conversational inference.

**Provider connection**:
An authenticated external account/session used to retrieve source data. It may expose
records for multiple data subjects (for example, a proxy MyChart account).

**FHIR**:
HL7 FHIR R4 (4.0.1) is the canonical healthcare interoperability model. FHIR is
health-domain-specific; it is not the data model for bills, finance, or pets.

**GuardianEye.Core**:
Shared infrastructure for configuration, Bitwarden Secrets Manager credential
resolution, logging, and narrow cross-cutting contracts. It is not a universal Source
abstraction.

## Data and security invariants

- PostgreSQL is the planned persistent store on the household node.
- Each household has an isolated database and encrypted document-storage boundary.
  Household ownership remains explicit in records even inside a dedicated database.
- Every record has an explicit data subject where applicable.
- Household membership does not automatically grant access to another adult's
  medical or financial records.
- The node enforces authorization for every operation and data subject.
- Provider credentials and raw source documents are sensitive and remain on the node.
- AI tool responses may leave the home PC when sent to a cloud-hosted AI service.
- Read/query operations are separate from synchronization operations; provider
  outages do not erase previously imported data.

See [docs/adr](docs/adr/) for the accepted architecture decisions.
