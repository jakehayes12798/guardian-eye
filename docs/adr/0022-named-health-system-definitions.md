# Named health-system definitions

- Status: Accepted
- Date: 2026-12-12
- Builds on: ADR-0004, ADR-0005, ADR-0008 and ADR-0019

## Context

The shared patient-portal connector supports multiple SMART on FHIR vendors. Positional configuration made the provider hard to identify in prompts, and numeric positions could shift when configuration entries were omitted.

## Decision

1. Store definitions in private host configuration under GuardianEye:HealthSystems:Systems:<slug>. Choose a stable lowercase slug based on the provider name. Require Name and an HTTPS FhirBase. Reject duplicate endpoints. Keep OAuth registration settings alongside each definition, with shared defaults beside the Systems section.
2. Use the configured slug for MCP discovery and sign-in. The gateway resolves the FHIR address from the allowlist. A user authorizes access in their own portal. System definitions remain operator-managed.
3. Preserve the normalized FHIR address and OAuth settings on saved connections. Changing a slug leaves connections untouched. Removing a definition disables new sign-ins while existing connections continue refreshing using their stored settings.
4. Use the same vendor-neutral language in shared code, the gateway callback, CLI, scheduled task and connection table. Keep vendor terminology for vendor-specific behavior. Provider names, URLs and registrations are private configuration. The repository ships synthetic examples and no provider catalog.
5. Cut over in one release. The one-time converter reads raw positional keys, handles numbering gaps and confirms provider-derived slugs before replacing private settings files. Runtime reads only the named form. Rename the database table in place to retain connection data, grants, row-level security and refresh-token references. Preserve historical migrations.

## Consequences

Operators must convert settings, update registered OAuth callbacks and replace the old scheduled task during the release. A vendor field is unnecessary for the supported flows, which use configured OAuth profiles and discovered SMART metadata. See the [health system setup and upgrade instructions](../operations.md#opt-in-to-a-health-system).
