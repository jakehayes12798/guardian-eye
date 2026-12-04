# Centralized persistence with domain-owned canonical models

- Status: Proposed
- Date: 2026-12-04

## Context

Today's Bills Lens fetches live data and returns an aggregate result. GuardianEye is intended to answer historical questions across bills, finance, health, and pets. Live-only aggregation loses history, makes provider outages fatal to queries, and forces every AI request to repeat expensive scraping or API calls.

A shared database is useful, but a single universal domain model or source interface would erase important differences between domains. ADR-0004 remains in force: provider adapters and source interfaces stay domain-owned.

## Decision

Use PostgreSQL as the household node's primary persistent database. Each Lens owns its canonical domain model, tables/schema, validation, and provider adapters. Shared infrastructure provides database access, migrations orchestration, audit primitives, household scoping, and ingestion metadata without imposing a universal domain entity hierarchy.

Read tools query persisted normalized data. Synchronization tools fetch from providers and persist updates. A provider outage must not make previously imported data unavailable.

Initial persistence technology: .NET 10, EF Core, and PostgreSQL. Keep the option to use JSONB for source-specific extensions, but use typed columns and relational constraints for fields we query, authorize, or report on.

## Consequences

- Add a persistence layer and migrations before adding broad historical-query tools.
- Separate read/query operations from sync/refresh operations.
- Domain models remain owned by their Lens; shared ingestion and provenance contracts are intentionally narrow.
- The database is not exposed directly to MCP clients or the public internet.
- Start with one household database on the home PC. Keep household ownership explicit in the domain model so a later migration to multiple isolated household nodes is straightforward.
