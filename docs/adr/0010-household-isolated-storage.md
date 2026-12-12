# Isolated storage boundary per household

- Status: Accepted (RLS added as defense in depth; separate database per household remains the boundary)
- Date: 2026-12-04

## Context

GuardianEye is household-first but may eventually support other families. Health and financial records require strong isolation. A single shared database with tenant filters is possible, but a mistaken query, migration, backup, or administrative operation could cross household boundaries.

## Decision

Use one independently secured PostgreSQL database/instance and document-storage folder per household node (encryption target, see ADR-0014). The current deployment has one household node on the user's always-on PC. A future family receives a separate node and storage boundary rather than sharing the current household database.

Still include HouseholdId (or an equivalent explicit ownership key) on household-owned records and in domain contracts. This makes household ownership an invariant, supports exports and migrations, and catches accidental cross-household references even within a dedicated database.

PostgreSQL Row-Level Security is enabled as defense in depth on household-owned rows in the core, finance, health, and pets schemas. Policies compare each row's household (directly, or through its owning data subject or pet) with `core.current_household_id()`. The database connection interceptor clears any previous scope, reads the household from `core.household`, then sets the `guardianeye.household_id` session value whenever a logical PostgreSQL connection is opened. PostgreSQL resets pooled session state on return to the pool, so every checkout establishes the scope again. An unset, empty, or malformed scope matches no household-owned data rows; an unset or empty scope may read or create only the singleton household metadata row needed for bootstrap. The database itself is dedicated to that household.

RLS is not the primary authorization mechanism and must never be treated as a substitute for application authorization. The runtime database role must not be a superuser or have `BYPASSRLS`; migrations apply `FORCE ROW LEVEL SECURITY` so the table-owning runtime role is subject to policies too. Validate the policies using the real runtime role and a pooled connection, including that a changed scope cannot survive checkout for the next operation.

## Consequences

- Future household onboarding provisions a new isolated node and credentials.
- No shared multi-household database is required for the initial release.
- Cross-household analytics are out of scope unless separately designed with explicit consent.
- Backups, restore procedures, encryption keys, and administrative access are scoped per household.
