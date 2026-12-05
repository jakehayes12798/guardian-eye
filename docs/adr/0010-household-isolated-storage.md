# Isolated storage boundary per household

- Status: Deferred until a second household exists
- Date: 2026-12-04

## Context

GuardianEye is household-first but may eventually support other families. Health and financial records require strong isolation. A single shared database with tenant filters is possible, but a mistaken query, migration, backup, or administrative operation could cross household boundaries.

## Decision

Use one independently secured PostgreSQL database/instance and document-storage folder per household node (encryption target, see ADR-0014). The current deployment has one household node on the user's always-on PC. A future family receives a separate node and storage boundary rather than sharing the current household database.

Still include HouseholdId (or an equivalent explicit ownership key) on household-owned records and in domain contracts. This makes household ownership an invariant, supports exports and migrations, and catches accidental cross-household references even within a dedicated database.

PostgreSQL Row-Level Security may be added as defense in depth, but it is not the primary authorization mechanism and must not be treated as a substitute for application authorization. The runtime database role must not be a superuser or have BYPASSRLS. If RLS is enabled, test policies using the real runtime role and pooled connections; table owners normally bypass policies unless FORCE ROW LEVEL SECURITY is used.

## Consequences

- Future household onboarding provisions a new isolated node and credentials.
- No shared multi-household database is required for the initial release.
- Cross-household analytics are out of scope unless separately designed with explicit consent.
- Backups, restore procedures, encryption keys, and administrative access are scoped per household.
