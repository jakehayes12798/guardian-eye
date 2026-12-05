# IBM mcp-context-forge as the Gateway

- Status: Superseded by [ADR-0016](0016-in-house-gateway-hosting-lenses-in-process.md) (an in-house gateway was built; context-forge was not adopted)
- Date: 2026-12-04

Federating multiple MCP servers behind one endpoint with rate-limiting and
observability is a solved problem, not something worth hand-rolling for a personal
project. IBM's `mcp-context-forge` remains the initial Gateway candidate because it
can federate upstream MCP servers over the wire. Each Lens should support
Streamable HTTP for Gateway registration while retaining stdio for direct local use.

The Gateway is the remote MCP entry point, but it must not be treated as the sole
record-level authorization boundary. Individual users authenticate independently.
The Gateway validates caller credentials and routes requests; the household node
validates trusted caller context and applies subject- and domain-level permissions
before returning data.

The existing bearer-token configuration is suitable only as an interim service
credential for controlled development, not as the household identity model. A
shared long-lived household token cannot distinguish one household member from another and cannot
safely authorize "my records." Before remote personal-data access is enabled, verify
that the selected Gateway and mobile MCP client can support the required
OAuth 2.1 / OpenID Connect flow or another explicitly reviewed, individual,
revocable authentication design.

Considered: Docker MCP Gateway, MetaMCP, Bifrost, Agentgateway, MCPJungle, and a
hand-rolled proxy. Revisit the choice if the authentication, authorization-context,
or mobile-client requirements cannot be met cleanly by ContextForge.
