# Guardian Gaze

Guardian Gaze keeps watch over Jake's household bills and (eventually) other
personal/household data, and makes that information available to AI assistants
(Claude, Codex, ...) through the [Model Context Protocol](https://modelcontextprotocol.io).

## What it does today

Guardian Gaze is a single .NET 10 app with two run modes:

- **MCP server mode (default)** — `dotnet GuardianGaze.dll`, with no arguments. Starts
  an MCP server over stdio and exposes a `get_all_bills` tool that runs every scraper
  below and returns a consolidated, JSON-encoded list of bills (name, amount due, due
  date, payment URL, success/error status). This is the mode an MCP client (Claude
  Desktop, Codex, etc.) launches as a child process.
- **Console mode** — `dotnet GuardianGaze.dll --console`. Runs the same scrapers
  once, logs the results to the console, and exits. Useful for a quick manual check or
  for debugging a scraper without an MCP client in the loop.

### Bill scrapers ("Guardian Eyes")

Each bill source is a `IGuardianEye` implementation under `GuardianEyes/`: it logs into
the provider's site with Playwright (headless Chromium by default) and scrapes the
amount due and due date off the account page.

| Scraper | Status |
|---|---|
| `FirstEnergyGuardianEye` | Working. Reads the amount-due widget off the "My Account" landing page. |
| `FamilyMobileGuardianEye` | **Not fixed, by design.** The login page is behind a genuine Imperva bot-detection challenge. Guardian Gaze will not attempt to get around bot detection, so this one needs to be checked manually for now. |
| `ExampleGuardianEye` | A fake scraper that always returns the same dummy bill. Useful for exercising the pipeline without touching a real site. |

All scrapers run concurrently (bounded by `GuardianGaze:MaxConcurrency`, default 2) in
their own browser context, coordinated by `Services/GuardianGaze.cs`.

### Credentials

Each scraper reads its username/password from `IConfiguration` — nothing is
hardcoded. Configuration is resolved in this order:

1. **Bitwarden** (`Configuration/BitwardenConfigurationProvider.cs`) — if the
   Bitwarden CLI (`bw`) is installed and the vault is already unlocked in the current
   shell (`bw unlock`, done by you — this provider never sees or prompts for your
   master password), it reads the mapped vault items by name and wins if present.
2. **.NET User Secrets** — a machine-local fallback for anything Bitwarden didn't
   supply (vault locked, CLI missing, item not found).

Vault item names and which config keys they populate are set in the `BitwardenItems`
array in `Program.cs`.

### Dashboard

`dashboard/index.html` is a static, hand-updated snapshot dashboard (not a live
connection to the MCP server) showing the most recent bill data in a readable
light/dark-aware layout. Refresh it by re-running `get_all_bills` or
`--console` and updating the embedded `BILLS` array in the page.

### Logging

Serilog writes structured logs to a local file (and optionally Seq, if you have it
running) in both modes; console-mode also logs to the console. MCP server mode never
writes to stdout outside the JSON-RPC protocol itself, since stdout *is* the MCP
transport.

## Where this is headed

Guardian Gaze is meant to grow from "one bill-scraping MCP server" into a personal hub
covering more of Jake's household/personal domains (finances via Plaid, smart home,
health, ...), each as its own MCP server, reachable from any MCP client — including
eventually from his phone. That architecture is being worked out deliberately rather
than organically: see `CONTEXT.md` for the settled terminology and `docs/adr/` for the
load-bearing decisions as they're made, once that process has run.
