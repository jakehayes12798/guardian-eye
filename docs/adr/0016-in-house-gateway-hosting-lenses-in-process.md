# In-house gateway that hosts the Lenses in-process, for now

- Status: Accepted
- Date: 2026-12-04
- Supersedes: ADR-0002 (mcp-context-forge as the Gateway)
- Amends: ADR-0001 (the isolation goal stands; the process boundary is deferred)

## Context

ADR-0001 describes domain Lenses as separate MCP servers federated behind one Gateway, and ADR-0002 named IBM mcp-context-forge as the Gateway. What was actually built is different: `GuardianEye.Gateway` is a small ASP.NET Core application that validates OIDC bearer tokens, maps the caller to a household member, applies a per-tool allow-list, and hosts the Pets tools in the same process (`AddPetsLens`, `WithTools<PetsTools>`). There is one Lens today, so there is nothing yet to federate. The Pets Lens also still runs on its own over stdio for local use.

## Decision

- Keep the in-house gateway. It gives per-user token validation, a fail-closed allow-list and an audit line per call with far less machinery than a federating gateway, and we need none of the federation features while there is one Lens. See [gateway.md](../architecture/gateway.md).
- Keep each Lens a separate project with its own service-registration extension (for example `AddPetsLens`), its own schema and its own migrations. That keeps extraction into a separate process cheap.
- Do not run a Lens in a separate process until there is an operational reason. Examples: it holds a different class of secret (Finance with Plaid tokens), it needs a different trust level or operating-system account, it needs crash isolation, or it needs to deploy independently. Avoid distributed-system cost to match a diagram.
- Expect the first split to be Finance. Revisit federation (context-forge or similar) at that point.

## Consequences

- The Gateway and the Pets Lens share one process boundary and one authorization boundary today. A bug in the gateway process is a bug in the Lens process.
- ADR-0012's trusted identity propagation from Gateway to a separate Lens has nothing to propagate across yet. It becomes real at the first split.
- ADR-0001's isolation claim ("a crash or credential issue in one domain can't take down another") is a goal, not a current property.
