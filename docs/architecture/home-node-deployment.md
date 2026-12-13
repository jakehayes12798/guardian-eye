# GuardianEye home-node deployment

## Purpose

This document describes the first real deployment target: the user's existing Windows desktop PC, kept powered on 24/7. No dedicated server purchase is required. The design must remain portable to a small always-on PC later.

## What runs on the PC

- PostgreSQL: canonical persistent records and application metadata.
- Document store: original provider exports, reports, and source documents. Today it is a private folder that relies on host disk encryption; application-level encryption and encrypted backups are planned, not built (ADR-0013, ADR-0014).
- GuardianEye Lenses: Bills, Finance, Health, Pets, and future domains.
- MCP Gateway: one remote MCP entry point. Today it hosts the Pets Lens in-process; separate Lens processes come when there is an operational reason (ADR-0016).
- Bitwarden Secrets Manager integration: machine-account token supplied to the host securely; provider credentials are retrieved at runtime.
- Monitoring and backup jobs.

Keep PostgreSQL, document storage, Bitwarden CLI/API access, and individual Lenses on private host/container networks. They must not bind to public interfaces.

## Remote request path

1. The user opens an AI client on a phone and connects to the configured GuardianEye MCP endpoint.
2. The client completes the supported individual authentication flow.
3. The Gateway validates the access token and determines the authorized household route.
4. The Gateway sends a trusted, short-lived identity context to the household node over an authenticated channel.
5. The selected Lens validates the caller context and authorizes the requested data subject and operation.
6. The Lens queries persisted data and returns only the minimum necessary result.
7. The AI client receives the result. Data returned to a cloud-hosted AI service is no longer exclusively on the home PC; this must be explained to household members.

## Network exposure

The only intended public surface is the authenticated HTTPS MCP entry point. Tailscale Funnel is the initial candidate for reachability, but Funnel does not authenticate users. Gateway authentication and node-side authorization are mandatory. Do not publish database ports, admin dashboards, document storage, Bitwarden endpoints, or Lens ports.

If the Gateway is hosted on the same PC as the household node initially, preserve logical service boundaries and private internal networking. This makes a later move to a separate edge host or mini PC easier.

## Always-on configuration

Follow the [Windows host availability runbook](../host-availability.md) to configure and verify startup, service recovery, AC power settings, and update active hours.

- Disable system sleep while connected to power; display sleep is fine.
- Enable automatic startup and restart for Docker/Windows services.
- Configure Windows Update active hours/restart behavior to reduce surprise downtime.
- Monitor disk capacity, database health, service health, and remote endpoint reachability.
- Consider a UPS when convenient.
- Back up database and document storage to encrypted off-host storage (planned, not built), and periodically test restore.

## Mini-PC migration

Use the [mini-PC migration runbook](../mini-pc-migration.md) to rehearse, move the endpoint, and verify the replacement host.

Keep secrets, URLs, data paths, and service configuration externalized. Document container volumes, database migrations, backup/restore, and machine-token rotation. Migration should consist of provisioning the new host, restoring encrypted backups, installing the Bitwarden machine credential, validating services, and moving the remote endpoint — not rewriting domain code.

## Known limitation

Remote access depends on home power, PC uptime, and home internet. If the AI client or MCP integration cannot complete the selected OAuth/OIDC flow, do not weaken authentication to make the demo work; choose a compatible client or secure access pattern first.
