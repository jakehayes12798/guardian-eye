# Ingestion envelopes, provenance, and synchronization history

- Status: Proposed
- Date: 2026-12-04

## Context

Normalized values without provenance can be misleading. A lab value, bill amount, or medication list must retain where it came from, when the source said it was true, when GuardianEye retrieved it, and how it was transformed. Repeated synchronization must not create duplicate records.

## Decision

Every provider ingestion records a shared, minimal envelope containing:

- household and data-subject scope
- domain and provider/source identity
- provider-side record identifier when available
- source-effective/observed timestamp, distinct from import timestamp
- import timestamp, sync run identifier, and outcome
- normalization/mapping version
- content hash and deduplication key where applicable
- references to raw payloads or original documents (stored in the document store; not yet application-encrypted)
- validation warnings and parse/mapping confidence where relevant

Each Lens owns its canonical payload and domain-specific semantics. The shared envelope is metadata, not a universal source interface.

Implement idempotent upsert behavior using provider identifiers when reliable and stable content hashes or domain-specific keys otherwise. Preserve corrections and resource history instead of silently overwriting clinically or financially meaningful changes.

Expose separate operations for querying stored data, requesting synchronization, and inspecting sync status. A sync failure must not erase the last successful snapshot.

## Consequences

- Sync jobs are observable and retryable.
- Historical answers can distinguish source time from retrieval time.
- Mapping changes can be audited and, where needed, replayed from retained source material.
- Sensitive raw payloads should get encryption, retention controls (target; not yet built), and access checks equivalent to normalized records.
