# Tailscale Funnel as the initial remote-reachability option

- Status: Accepted with security conditions
- Date: 2026-12-04

GuardianEye needs to be reachable from AI clients on household members' phones while
the household node remains at home. The initial node is the existing always-on PC;
the database and provider credentials stay on that machine.

Tailscale Funnel is the initial candidate for exposing only the Gateway's HTTPS
endpoint without router port forwarding. Funnel provides public reachability, not
user authentication or record authorization. Anyone who can reach the public URL
can reach the exposed service, so the Gateway must require individual authentication
and the household node must independently authorize every request.

Never expose PostgreSQL, Bitwarden, document storage, administrative dashboards, or
individual Lens ports through Funnel. Keep internal services bound to private
interfaces/container networks.

Before enabling access to real personal data, validate the full authentication flow
with the actual AI client on a phone. The client must support the chosen individual
OAuth/OIDC mechanism. Do not replace a failed OAuth flow with an unauthenticated
endpoint or a shared, permanent household bearer token.

Considered: a private Tailscale-only endpoint (excellent for administration but
requires the AI client device to join the tailnet), Cloudflare Tunnel plus Access,
and raw port forwarding. Funnel remains the simplest initial reachability candidate,
subject to the authentication proof-of-concept and security review.
