# GuardianEye

A personal MCP system unifying every domain Jake wants an AI assistant to reach —
bills, finance, health, smart home, and whatever comes next — behind one authenticated
endpoint any MCP client can connect to.

## Language

**GuardianEye**:
The product as a whole: every Lens, federated behind one Gateway.
_Avoid_: Guardian Gaze (superseded name), hub

**Lens**:
One MCP server dedicated to a single life domain (e.g. Bills, Finance, Health).
Speaks both stdio (for direct local use by a client that spawns it itself) and
Streamable HTTP (for registering with the Gateway). Not always custom-built — a
generic, already-existing MCP server or API wrapper is registered as the Lens
directly when one fits; a Lens is hand-built only when nothing generic covers that
domain.
_Avoid_: domain server, integration

**Source**:
The abstraction inside a Lens for one specific provider or account it watches (e.g.
`IBillSource`, implemented by `FirstEnergyBillSource` and `FamilyMobileBillSource`;
`IFinanceSource` for a Plaid-linked institution). One Lens can hold multiple Sources.
Each domain's Source interface is its own, unrelated type — there is no shared
`IDomainSource` parent; the naming convention is the only thing they have in common.
_Avoid_: Eye, GuardianEye (the old bill-specific abstraction name — retired)

**GuardianEye.Core**:
The shared library every Lens references: credential resolution (Bitwarden, falling
back to User Secrets), logging setup, and shared models. Not a Source abstraction —
see Source, above, for why those stay separate per domain.

**Gateway**:
The self-hosted IBM `mcp-context-forge` instance that federates every Lens's HTTP
endpoint behind one MCP endpoint and enforces its own bearer-token auth on every call
before proxying it through. Infrastructure Jake runs and configures — not a C#
project in this repo.
_Avoid_: hub, aggregator
