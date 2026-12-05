# Domain Lenses federated behind one Gateway

- Status: Accepted (amended by [ADR-0016](0016-in-house-gateway-hosting-lenses-in-process.md): the isolation is a goal; Lenses run in the gateway process for now)

GuardianEye is growing from one bill-scraping MCP server into a hub covering many
personal domains (bills, finance, health, smart home, ...) reachable from multiple AI
clients (Claude, Codex) and eventually a phone. Each domain gets its own MCP server
(a Lens) for isolation — a crash or credential issue in one domain can't take down
another — but every client registers against one aggregating Gateway endpoint instead
of a growing list of individual connections, since most clients don't scale well past
a couple of entries, and Claude's free tier specifically caps custom connectors at one.

Considered: connecting every client directly to each Lens (rejected — doesn't scale
past 1-2 domains, and breaks Claude's one-connector free-tier limit); one monolithic
process covering every domain (rejected — loses the isolation that's the whole point
of splitting by domain). Everything lives in one monorepo, one project folder per
Lens plus a shared core library, since this is one person's one coherent product.
