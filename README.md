# GuardianEye

GuardianEye is a private, household-first command center that gathers data from the
services the household uses (bills, finance, health, pets, smart home, ...) and makes
it available to AI assistants through the Model Context Protocol (MCP).

The first deployment runs on the household's existing always-on Windows PC. The PC
hosts the database, encrypted documents, provider integrations, domain Lenses, and
MCP Gateway. Remote AI clients connect through one authenticated HTTPS endpoint.
No dedicated server purchase is required; a future mini-PC migration is an
infrastructure move, not an architectural rewrite.

See [CONTEXT.md](CONTEXT.md), the [household intelligence roadmap](docs/roadmap/household-intelligence.md), [architecture decisions](docs/adr/), and the
[home-node deployment guide](docs/architecture/home-node-deployment.md), and the [household mobile setup guide](docs/household-mobile-setup.md). For what runs where, the scripts, backups
and what to do when something breaks, read the [operations guide](docs/operations.md).

Setting up a separate Windows host? Start with the [host quickstart](docs/quickstart-host.md)
for PostgreSQL, host secrets, identity, the Gateway service, and Tailscale Funnel.

Suggesting a new integration? Search existing [Discussions](https://github.com/jakehayes12798/guardian-eye/discussions) and [Issues](https://github.com/jakehayes12798/guardian-eye/issues) first. If you do not find a match, start a conversation in [Integrations](https://github.com/jakehayes12798/guardian-eye/discussions/categories/integrations); related names and products can be discussed together before anything becomes a roadmap Issue.

This README distinguishes what is **implemented** from what is **planned**. The
architecture documents are decisions and blueprints, not claims that every component
already exists.

> A personal project, built in the open. It runs against private data (household bills, finances,
> health and pet records) that is never stored in this repository: credentials live in Bitwarden Secrets
> Manager and .NET User Secrets, and data lives in a local PostgreSQL database. Licensed under MIT.

## Implemented

### Bills Lens (`GuardianEye.Lens.Bills`)

A .NET 11 app with two run modes:

- **MCP server mode (default)** — starts an MCP server over stdio and exposes
  `get_all_bills`, which runs configured bill sources and returns consolidated
  JSON-encoded bill reports.
- **Console mode** — runs the same sources once, logs results, and exits.

Each bill source is an `IBillSource` implementation under `Sources/`; providers use
Playwright browser automation where appropriate.

| Source | Status |
|---|---|
| `FirstEnergyBillSource` | Working; reads the amount-due widget from the account page. |
| FamilyMobile | [Check the bill manually](docs/operations.md#check-a-familymobile-bill). |
| `ExampleBillSource` | Fake source for exercising the pipeline. |

Sources run concurrently with bounded concurrency in
`Services/BillsOrchestrator.cs`. The current Bills Lens is live-fetch oriented; the
persistent historical store described below is planned, not yet implemented.

### Pets Lens (`GuardianEye.Lens.Pets`) and data foundation (`GuardianEye.Data`)

A species-agnostic medical record for household pets on PostgreSQL (schemas `core` and `pets`), exposed as
MCP tools over stdio: `list_pets`, `get_pet_record`, `get_measurement_history`, `get_upcoming_due`,
`add_pet`, `update_pet`, `record_visit`, `record_vaccination`, `record_medication`, `record_condition`,
`record_measurement`, `import_document` (filename in the Pending folder), `list_documents`, `list_pet_clinics`, `add_pet_clinic`,
`update_pet_clinic` (a clinic's portal address, so "sync my vet records" knows where to go). A clinic PDF can be read into
candidates for review: `extract_pet_pdf_records` stages each proposed visit, vaccination, medication, condition or weight
beside its page and source line, and nothing is saved until `approve_pet_extraction_candidate` (with corrections for any
flagged value) or `reject_pet_extraction_candidate`; see [ADR-0026](docs/adr/0026-reviewed-pet-pdf-extraction.md). See
[ADR-0014](docs/adr/0014-pets-lens-and-veterinary-data-model.md). Set up the database with
[`scripts/setup-pets-database.ps1`](scripts/setup-pets-database.ps1) after installing PostgreSQL. It runs
locally only, without authentication, until the access work in ADR-0012 is done.

### Finance Lens (`GuardianEye.Lens.Finance`)

Links bank accounts through Plaid and keeps balances and transactions in the `finance` schema, hosted in-process by the Gateway (ADR-0016). `start_plaid_link` (remote, like the Health Lens's `start_health_connection`, ADR-0019) returns a one-use link to the Gateway's hosted Plaid Link page; the Gateway exchanges Plaid's public token server-side, stores the access token in Secrets Manager (the database keeps only its id) and runs the first sync. Plaid's `SYNC_UPDATES_AVAILABLE` webhook (signature-verified) and `sync_finance_item` run `/transactions/sync`; the merge is idempotent and keeps superseded and removed transactions as history (ADR-0009). Read tools: `list_plaid_connections`, `list_finance_accounts`, `get_account_balances`, `get_transactions`, and `get_spending_summary` (monthly categories and top merchants by currency). Access reuses the ADR-0017 model with `Domain = "finance"`. `IFinanceSource` is the Source seam named in ADR-0004; `PlaidFinanceSource` is its one implementation. Setup is in [the operations guide](docs/operations.md). A separate Finance process (#65) is planned.

A person can also import a manually obtained Equifax, Experian or TransUnion credit report: `start_credit_report_import` returns a one-use upload link, the page shows redacted extracted text for review, and only the reviewed text is kept as a snapshot (the PDF is never retained). `list_credit_reports`, `get_credit_report_data`, `search_credit_report_data` and `delete_credit_report` read and remove snapshots, and the Finance read tools remind when the newest report is at least 90 days past its as-of date.

### Call recordings (`GuardianEye.Lens.Health` tools, `GuardianEye.Data` service)

Phone call recordings are kept with the person or pet they concern. Put a `.m4a`, `.mp3` or `.wav` file in the
`Pending` folder and ask the local Claude Code to run `import_call_recording` (host only, never remote). The file's
header is checked, not just its extension, and its duration is read from that header. The audio is stored encrypted under
`<DocumentRoot>\recordings`, so the import is refused until `GuardianEye:Documents:EncryptionKeySecretId` is set. The
metadata (who, counterparty, call time, direction, how it was captured, a consent note, an optional expiry date) lives in
`core.call_recording`. `list_call_recordings` and `delete_call_recording` also work from the phone, and no tool returns audio.
Recordings are their own access domain: a person's recordings are visible to that person and their guardians, and to
others only through a `recordings` grant, so a health share never includes them. Pet recordings are visible to the whole household, as other pet records are.
Recording consent differs by place; the consent note is yours to keep, and a missing note never blocks an import. See
[docs/call-recordings.md](docs/call-recordings.md).

### Media Lens (`GuardianEye.Lens.Media`)

The Media Lens adds optional, read-only Immich search tools to the authenticated Gateway. When configured, `search_media` uses the caller's own Immich API key (with `asset.read`) for natural-language search and returns compact metadata; `get_media_link` returns a signed-in Immich viewer URL. It never sends media bytes through MCP. Immich is not required to run the Gateway unless `GuardianEye:Media:Immich:BaseUrl` is configured. See [the media architecture](docs/architecture/household-media-library-and-sharing.md) for per-user key setup and prototype boundaries.

### Shared library (`GuardianEye.Core`)

- **Secrets** — resolves configuration from Bitwarden Secrets Manager using a
  machine-account token, with .NET User Secrets as a development fallback. Run
  [`scripts/setup-bitwarden-secrets-manager.sh`](scripts/setup-bitwarden-secrets-manager.sh)
  (Git Bash) to create the organization, project, secrets, and token.
  The internet-facing gateway runs on its own, narrower machine account limited to
  a project that holds only the secrets it needs, never the host's broad token
  ([Gateway secrets access](docs/operations.md#gateway-secrets-access),
  [ADR-0025](docs/adr/0025-gateway-secrets-access.md)).
- **Logging** — shared Serilog configuration. MCP stdio mode does not write
  application logs to stdout.

## Architecture

<!-- repo-diagram:start -->
```mermaid
flowchart TD
    Clients["AI clients"] -->|"HTTPS MCP /mcp"| Gateway

    subgraph GatewayProcess["GuardianEye.Gateway process"]
        Gateway["Authenticated MCP Gateway"]
        Pets["Pets Lens tools"]
        Health["Health Lens tools"]
        Finance["Finance Lens tools"]
        Media["Optional Media Lens tools"]
        Gateway -->|"hosts"| Pets
        Gateway -->|"hosts"| Health
        Gateway -->|"hosts"| Finance
        Gateway -->|"hosts when configured"| Media
    end

    Gateway --> Core["GuardianEye.Core"]
    Gateway --> Data["GuardianEye.Data"]
    BillsClient["MCP client"] -->|"stdio"| Bills["Standalone Bills Lens"]
    Bills --> Core
    Bills --> Providers["Bill provider websites"]

    Pets -->|"pets schema"| PostgreSQL[("PostgreSQL")]
    Health -->|"health schema"| PostgreSQL
    Finance -->|"finance schema"| PostgreSQL
    Data -->|"core schema"| PostgreSQL
    Media -->|"when configured"| Immich["Immich"]
```

The HTTPS MCP Gateway hosts the Pets, Health, Finance and optional Media Lenses; Bills runs as a separate stdio MCP server.
<!-- repo-diagram:end -->

## Architecture decisions

- One domain Lens per life domain; provider adapters remain domain-specific.
- PostgreSQL is the persistent store on the household PC.
- Health data uses HL7 FHIR R4 (4.0.1) as its canonical interoperability model.
- Each record is scoped to a household and an explicit data subject (person, pet, or
  household).
- One isolated database/storage boundary per household; the current deployment is
  a single household.
- The household node is authoritative for authorization. Individual users
  authenticate separately; household membership does not automatically grant access
  to every adult's records.
- Original documents and source payloads are retained in encrypted storage with
  provenance and synchronization history.
- Tailscale Funnel is the initial candidate for remote HTTPS reachability, not an
  authentication or authorization mechanism.

See the [ADR index](docs/adr/README.md) for each decision and whether it is accepted, proposed, deferred or superseded.

## Planned implementation sequence

1. Add PostgreSQL, EF Core migrations, and the household/data-subject foundation.
2. Add individual authentication, trusted identity propagation, authorization, and
   audit logging.
3. Add ingestion metadata, encrypted document storage, deduplication, and sync history.
4. Build the Health Lens around FHIR R4 and the Firely .NET SDK.
5. Add the remote MCP Gateway path and validate mobile-client OAuth compatibility.
6. Persist Bills and Finance data; add Pets and other domain Lenses.
7. Automate backup/restore, health checks, and eventual mini-PC migration.

## Vendor integration notes

### Aisle Planner (wedding planning) — blocked

No public or private API, and no OAuth path for couple/client accounts. Zapier is their
only supported integration, and it exposes exactly three coarse, event-level triggers
("New Lead," "Project," "Payment Paid") — nothing for budget, vendor, invoice, timeline,
or checklist/task data, confirmed against their current [Zapier
listing](https://zapier.com/apps/aisle-planner/integrations). Their support team
confirmed richer API access is on their long-term roadmap but gave no timeline. No
Wedding/Events Lens work is planned until they expose something queryable; revisit
periodically.

The one practical path today is client-generated exports (budget spreadsheet, timeline PDF,
optional guest-list workbook, layout PDF), which could support a read-only, import-based
MVP for budget and timeline data without any live connection. Guest-list import would stay
off by default because it holds sensitive personal data. See the
[Aisle Planner integration investigation](docs/architecture/aisle-planner-integration.md).

## Security and availability boundaries

Only the authenticated MCP HTTPS endpoint should be remotely reachable. PostgreSQL,
Bitwarden access, document storage, admin interfaces, and individual Lens ports stay
private. The PC must remain awake and connected for remote queries to work. Encrypted
off-host backups and tested restoration are required before importing irreplaceable
records. The [security audit](docs/security-audit.md) summarizes what has been reviewed and how it is protected.

A cloud-hosted AI receives the information returned by its MCP tools. Keeping the
database at home does not mean data sent to an AI service remains exclusively local;
tool responses should be minimized and household members should understand this
boundary.
