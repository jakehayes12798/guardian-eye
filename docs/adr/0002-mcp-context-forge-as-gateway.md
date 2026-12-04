# IBM mcp-context-forge as the Gateway

Federating multiple MCP servers behind one endpoint with its own auth, rate-limiting,
and observability is a solved problem, not something worth hand-rolling for a personal
project. IBM's `mcp-context-forge` (Apache-2.0, actively maintained) does exactly
this, speaks to upstreams over the wire so the .NET Lenses need no rewrite to sit
behind it, and brings its own bearer-token auth — which is what actually protects the
publicly-reachable endpoint once Tailscale Funnel exposes it (see ADR-0003).

Considered: Docker MCP Gateway, MetaMCP, Bifrost, Agentgateway, MCPJungle — all viable
but either less verified or pull in a container-ops model heavier than this project
needs; hand-rolling a proxy — rejected as unnecessary effort for an already-solved
problem. Note: `mcp-context-forge` doesn't register a bare stdio server as an upstream
directly, so each Lens speaks Streamable HTTP (in addition to stdio, kept for direct
local use) specifically so it can be registered with the Gateway without an extra
translation sidecar process.
