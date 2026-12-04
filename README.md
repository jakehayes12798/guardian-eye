# GuardianEye

GuardianEye is Jake's personal command center: one place that gathers data from the
services he uses (bills, finances, smart home, health, ...) and makes it available to
AI assistants (Claude, Codex, ...) through the
[Model Context Protocol](https://modelcontextprotocol.io).

The shape it's growing into: one small MCP server ("**Lens**") per domain, sharing a
common library (`GuardianEye.Core`), eventually federated behind a single Gateway so
any MCP client only has to connect to one place. See [`CONTEXT.md`](CONTEXT.md) for the
glossary and [`docs/adr/`](docs/adr/) for why things are built this way.

This README is split into what's **done**, what's **coming up** next, and what's still
**aspirational** — don't assume anything past the first section actually works yet.

## Done

### Bills Lens (`GuardianEye.Lens.Bills`)

A .NET 10 app with two run modes:

- **MCP server mode (default)** — `dotnet GuardianEye.Lens.Bills.dll`. Starts an MCP
  server over stdio and exposes a `get_all_bills` tool that runs every bill source
  below and returns a consolidated, JSON-encoded list of bills (name, amount due, due
  date, payment URL, success/error status). This is the mode an MCP client (Claude
  Desktop, Codex, etc.) launches as a child process.
- **Console mode** — `dotnet GuardianEye.Lens.Bills.dll --console`. Runs the same bill
  sources once, logs the results to the console, and exits. Useful for a quick manual
  check or for debugging a source without an MCP client in the loop.

Each bill source is an `IBillSource` implementation under `Sources/`: it logs into the
provider's site with Playwright (headless Chromium by default) and scrapes the amount
due and due date off the account page.

| Source | Status |
|---|---|
| `FirstEnergyBillSource` | Working. Reads the amount-due widget off the "My Account" landing page. |
| `FamilyMobileBillSource` | **Not fixed, by design.** The login page is behind a genuine Imperva bot-detection challenge. GuardianEye will not attempt to get around bot detection, so this one needs to be checked manually for now. |
| `ExampleBillSource` | A fake source that always returns the same dummy bill. Useful for exercising the pipeline without touching a real site. |

All sources run concurrently (bounded by `GuardianEye:Lens:Bills:MaxConcurrency`,
default 2) in their own browser context, coordinated by
`Services/BillsOrchestrator.cs`.

`dashboard/index.html` is a static, hand-updated snapshot dashboard (not a live
connection to the MCP server) showing the most recent bill data. Refresh it by
re-running `get_all_bills` or `--console` and updating the embedded `BILLS` array in
the page.

### Shared library (`GuardianEye.Core`)

- **Secrets** — `Configuration/SecretsManagerConfigurationProvider.cs` resolves config
  values from [Bitwarden Secrets Manager](https://bitwarden.com/products/secrets-manager/)
  via the `bws` CLI, falling back to .NET User Secrets for anything not found there. See
  [ADR-0005](docs/adr/0005-secrets-via-bitwarden-on-host.md). Run
  [`scripts/setup-bitwarden-secrets-manager.sh`](scripts/setup-bitwarden-secrets-manager.sh)
  (Git Bash) to walk through creating the organization, project, secrets, and
  machine-account token this provider needs.
- **Logging** — `Logging/SerilogSetup.cs` configures the shared Serilog pipeline (file +
  Seq, plus console in `--console` mode) used by every Lens. MCP server mode never
  writes to stdout outside the JSON-RPC protocol itself, since stdout *is* the MCP
  transport.

## Coming up

- Adding a Streamable HTTP transport to the Bills Lens, alongside stdio (see
  [ADR-0002](docs/adr/0002-mcp-context-forge-as-gateway.md)) — needed so a Gateway can
  register it.
- Standing up the Gateway ([mcp-context-forge](https://github.com/IBM/mcp-context-forge),
  per [ADR-0002](docs/adr/0002-mcp-context-forge-as-gateway.md)) that federates every
  Lens behind one endpoint.
- A Finance Lens, built on the [Plaid](https://plaid.com/) API, following the same
  shape as the Bills Lens.

## Aspirational

- Remote/phone access via [Tailscale Funnel](docs/adr/0003-tailscale-funnel-for-remote-access.md),
  so GuardianEye is reachable from Claude's mobile app (and possibly ChatGPT/Codex,
  though its mobile MCP support is unconfirmed) without being physically on the home
  network.
- More Lenses beyond Bills and Finance — smart home, health, and whatever else turns
  out to be worth wiring in, each genuinely its own domain (see
  [ADR-0004](docs/adr/0004-sources-have-no-shared-interface.md) on why these
  deliberately don't share a common interface).
