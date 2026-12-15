# Architecture decision records

Each ADR's `Status` says how it relates to what is built. An accepted ADR is not rewritten when plans change; a later ADR supersedes it.

| Status | Meaning |
|---|---|
| Accepted | A decision that affects the current implementation |
| Proposed | An idea awaiting implementation or validation |
| Deferred | Intentionally postponed until a stated requirement appears |
| Superseded | Replaced by a later ADR, named in the file |

| ADR | Title | Status |
|---|---|---|
| 0001 | Domain Lenses federated behind one Gateway | Accepted (amended by 0016) |
| 0002 | mcp-context-forge as the Gateway | Superseded by 0016 |
| 0003 | Tailscale Funnel for remote access | Accepted with security conditions |
| 0004 | Sources have no shared interface | Accepted |
| 0005 | Secrets via Bitwarden on host | Accepted (amended by 0025) |
| 0006 | Centralized persistence, domain-owned models | Accepted |
| 0007 | Household identity and authorization | Proposed (gateway allow-list is the interim) |
| 0008 | FHIR R4 for health interoperability | Proposed (Health Lens not started) |
| 0009 | Ingestion provenance and sync history | Proposed (source documents exist; sync history does not) |
| 0010 | Household-isolated storage | Deferred until a second household exists |
| 0011 | Home-hosted node and remote access | Proposed |
| 0012 | OIDC and trusted identity propagation | Accepted for token validation; propagation deferred (see 0016) |
| 0013 | Home-node availability and recovery | Accepted (backups built and restore-tested; monitoring and key recovery not yet) |
| 0014 | Pets Lens and veterinary data model | Accepted |
| 0015 | Fact provenance and conflict resolution | Proposed |
| 0016 | In-house gateway hosting Lenses in-process | Accepted |
| 0017 | Person accounts, guardianship and revocable access grants | Accepted (Health Lens; Pets keeps the household allow-list) |
| 0018 | Health Lens data model and file import | Accepted (first slice) |
| 0019 | Connecting Epic records from chat | Accepted |
| 0020 | Mobile tracker summaries in the Health Lens | Proposed (review before Android import) |
| 0021 | Self-reported health facts and claims | Accepted |
| 0022 | Named health-system definitions | Proposed |
| 0023 | Student-loan liability ingestion and provider boundary | Proposed (provider access and institution coverage unverified) |
| 0024 | [Mobile client and platform boundaries](0024-mobile.md) | Proposed |
| 0025 | [The gateway gets its own, narrower Secrets Manager credential](0025-gateway-secrets-access.md) | Accepted |
| 0026 | [Reviewed extraction of pet records from PDFs](0026-reviewed-pet-pdf-extraction.md) | Accepted |
| 0027 | [Android Health Connect collection: use an existing app or build into ours](0027-android-health-connect-collection.md) | Proposed (draft recommendation awaiting owner decision) |
