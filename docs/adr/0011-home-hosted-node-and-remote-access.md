# Home-hosted household node with authenticated remote access

- Status: Accepted (built: the home PC is the household node and the authenticated gateway is exposed over Tailscale Funnel, see ADR-0003. Amended by ADR-0016: the gateway and Lenses run in one process for now. Availability is covered by ADR-0013, and retained documents are now encrypted by the application)
- Date: 2026-12-04

## Context

The user wants to keep the database and Bitwarden Secrets Manager access on their existing desktop PC, leave that PC running 24/7, and query GuardianEye from AI clients on phones while away from home. Buying a dedicated server is not a prerequisite. A later move to a mini PC should not require an architectural rewrite.

## Decision

The current desktop PC is the household node and system of record. It hosts PostgreSQL, a private document store (host disk encryption today; application-level encryption planned), provider adapters, domain Lenses, the MCP Gateway/front door, and the Bitwarden Secrets Manager machine-account integration. The PC must be configured for unattended startup and operation.

Expose only the authenticated HTTPS MCP entry point for remote use. The initial remote-access candidate remains Tailscale Funnel, subject to a security review and proof that the chosen MCP client can complete the required authentication flow. Funnel provides reachability, not user authorization. Never expose PostgreSQL, Bitwarden, document storage, or individual Lens ports publicly.

Keep the Gateway and household node logically separated even if they initially run on the same PC. The Gateway authenticates the caller and routes the request; the household node independently authorizes access to the requested data subject. Use short-lived, audience-restricted credentials or a mutually authenticated service channel between tiers. Do not rely on a shared household-wide bearer token as the identity model.

The AI client must authenticate each human independently. Prefer standards-based OAuth 2.1 / OpenID Connect-compatible authorization where supported by the MCP client and gateway. If the selected client cannot support that flow, do not silently downgrade to unauthenticated access or a shared long-lived token; evaluate a supported client-specific secure alternative before exposing personal data.

The first deployment is intentionally simple: Windows services or scheduled startup plus Docker Compose for PostgreSQL and supporting services as appropriate. Do not introduce Kubernetes, Kafka, or Redis for the initial household deployment.

## Consequences

- The desktop PC is a single point of availability; if it is off, asleep, disconnected, or rebooting, remote queries are unavailable.
- Configure automatic service restart, startup after reboot, UPS consideration, health checks, and alerts.
- Use host firewall rules and private container networking. Only the intended HTTPS entry point is reachable remotely.
- Tailscale Funnel is a transport/reachability choice, not the authorization boundary.
- The deployment must be portable to a mini PC using documented configuration, migrations, backups, and restore procedures.
- Mobile MCP support and OAuth compatibility must be verified with the actual target AI client before calling remote access complete.
