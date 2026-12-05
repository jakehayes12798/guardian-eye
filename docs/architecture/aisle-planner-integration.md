# Aisle Planner integration (client account)

Status: feasibility investigation; no provider connection is implemented yet.

## Goal

Make the couple's Aisle Planner client workspace available to GuardianEye through a dedicated MCP Lens, so the household can ask about its wedding plan, timeline, vendor information, documents, and payment schedule alongside its existing household planning and finance data.

The account available to this household is a **client/couple account**, not an Aisle Planner Pro planner/business account. This distinction is a hard integration boundary.

## Findings (checked 2026-12-05)

- Aisle Planner does not currently advertise a public, general-purpose developer API or an official Aisle Planner MCP server for client accounts.
- Aisle Planner's Zapier integration is surfaced through Zapier MCP. The publicly listed actions include Create Event, Create Lead, and Create Wedding/Project. The available documentation does not establish that a couple/client login can authorize those actions or read an existing client workspace.
- A third-party MCP/browser integration (Cotlet) describes itself as operating against a signed-in Aisle Planner Pro account and explicitly says client logins are out of scope. It is therefore **not a fit for this account**.
- Aisle Planner's AP Connect email/calendar integration is a separate possibility, but it does not by itself provide a read interface for the client workspace.

References:
- https://zapier.com/mcp/aisle-planner
- https://zapier.com/apps/aisle-planner/integrations
- https://cotlet.dev/blog/how-to-connect-aisleplanner-to-chatgpt-claude
- https://cotlet.dev/integrations/mcp/aisleplanner

These are third-party product descriptions and should be revalidated before implementation. Do not treat marketing claims as proof of client-account permissions.

## Recommended approach

1. **Validate supported access first.** In the couple's own account, inspect available integrations, exports, and shared project capabilities. Ask the planner/Aisle Planner support whether client accounts can authorize Zapier or export project-level data (budget, vendors, events/timeline, invoices/payment schedule, files, and task/checklist data).
2. **Prefer an official/authorized interface.** If client-account Zapier authorization works and offers the required read triggers/actions, evaluate a small, scoped Zapier MCP integration. If Aisle Planner provides a supported client export, build an import/sync source from that export instead.
3. **Do not scrape the client portal by default.** Avoid reverse-engineering private endpoints, automating authenticated browser sessions, or storing planner credentials/cookies. Revisit browser automation only if Aisle Planner explicitly permits it and the client account's access rights are clear.
4. **Keep the integration read-only initially.** The first release should retrieve and normalize the couple's own wedding information. No edits, messages, vendor outreach, payments, contract signing, or publishing actions.
5. **Reconcile with Finance carefully.** Imported planned amounts and due dates are not transactions. Match actual bank transactions separately, preserve source provenance, and never count planned expenses as paid spending. Internal transfers remain excluded from household spending.

## Proposed GuardianEye shape (subject to interface validation)

- A dedicated `GuardianEye.Lens.Wedding` project, with its own provider/source boundary and MCP tools.
- A client-account connection configuration stored in the household's secret store; never commit credentials, session cookies, exports containing personal data, or real project data.
- Explicit source metadata and sync timestamps. Preserve raw source documents in the existing protected document store only after the household's storage/retention rules are applied.
- Tools should clearly distinguish `planned`, `invoiced`, `paid`, and `bank-reconciled` amounts.
- Access should be limited to authorized household members. Wedding information can contain names, contact details, guest information, addresses, and contracts; minimize tool output and avoid exposing guest data unless specifically needed.

## Acceptance criteria for a first implementation

- Confirmed, documented authorization path for a **client/couple** account.
- Read-only retrieval of at least project name/date, budget or payment schedule, vendor list, and event timeline (or a documented explanation of which are unavailable).
- Clear source and last-synced timestamp on every imported dataset.
- No credentials or sensitive project data in logs or repository.
- Tests for duplicate imports, stale data, missing fields, and planned-vs-paid reconciliation.
- No write/payment capabilities in the first release.

## Current decision

Create this branch as a place for the integration work, but do not add a speculative browser scraper or pretend the planner-facing Zapier actions can read a client workspace. The next implementation step depends on confirming what the client account can authorize or export.
