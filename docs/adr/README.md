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
| 0007 | Household identity and authorization | Accepted (implemented through 0017) |
| 0008 | FHIR R4 for health interoperability | Proposed (refined for the Health Lens by 0018) |
| 0009 | Ingestion provenance and sync history | Proposed (refined for the Health Lens by 0018) |
| 0010 | Household-isolated storage | Accepted (RLS added as defense in depth; separate database per household remains the boundary) |
| 0011 | Home-hosted node and remote access | Accepted (built; amended by 0016) |
| 0012 | OIDC and trusted identity propagation | Accepted for token validation; propagation deferred (see 0016) |
| 0013 | Home-node availability and recovery | Accepted (backups built and restore-tested; monitoring and key recovery not yet) |
| 0014 | Pets Lens and veterinary data model | Accepted |
| 0015 | Fact provenance and conflict resolution | Accepted (implemented as sourced fact claims) |
| 0016 | In-house gateway hosting Lenses in-process | Accepted |
| 0017 | Person accounts, guardianship and revocable access grants | Accepted (Health Lens; Pets keeps the household allow-list) |
| 0018 | Health Lens data model and file import | Accepted (first slice) |
| 0019 | Connecting Epic records from chat | Accepted |
| 0020 | Mobile tracker summaries in the Health Lens | Accepted (not built yet: #310 and #261) |
| 0021 | Self-reported health facts and claims | Accepted |
| 0022 | Named health-system definitions | Accepted |
| 0023 | [Liability ingestion from reviewed credit reports](0023-liability-ingestion-from-credit-reports.md) | Accepted (credit report snapshot built; liability model not yet) |
| 0024 | [Mobile client and platform boundaries](0024-mobile.md) | Accepted (built; device verification pending) |
| 0025 | [The gateway gets its own, narrower Secrets Manager credential](0025-gateway-secrets-access.md) | Accepted |
| 0026 | [Reviewed extraction of pet records from PDFs](0026-reviewed-pet-pdf-extraction.md) | Accepted |
| 0027 | [Android Health Connect collection: use an existing app or build into ours](0027-android-health-connect-collection.md) | Accepted (not built yet: #261 and #310) |
| 0028 | [Local transcription of call recordings](0028-local-call-transcription.md) | Proposed (#295) |
| 0029 | [Time-limited pet care shares](0029-time-limited-pet-care-shares.md) | Proposed (#62) |
