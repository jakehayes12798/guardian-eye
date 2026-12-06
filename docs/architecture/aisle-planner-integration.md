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

## Confirmed client-facing export path

Aisle Planner's own Help Center documents useful exports that are available within its project tools:

- **Budget:** PDF or spreadsheet download. The spreadsheet includes formulas for section subtotals, column totals, and payment balances. The help article cautions users to verify formulas after modifying the downloaded workbook: https://help.aisleplanner.com/en/articles/2084552-downloading-your-budget
- **Guest list:** Excel workbook with individual guests and guest parties on separate tabs; a PDF final guest report is also available. The export includes personal data such as addresses, emails, phone numbers, meal selections, and notes, so it must be treated as sensitive: https://help.aisleplanner.com/en/articles/2130230-downloading-your-guest-list
- **Timeline:** PDF export of the primary or a filtered event timeline: https://help.aisleplanner.com/en/articles/2126612-downloading-the-timeline
- **Layout/seating:** PDF export, optionally including guest list information: https://help.aisleplanner.com/en/articles/2886680-how-to-download-your-layout-as-a-pdf
- **Couples' workflow:** Aisle Planner's couples guide confirms that couples use the Budget to track invoices/payments and the Contact Library to track vendor details; vendor invoice/payment information entered in contacts updates the budget: https://help.aisleplanner.com/en/articles/2094621-for-couples-managing-their-budget-and-vendor-contacts

This is enough to define a practical **export-based first release**. It does not prove that client accounts can authorize Zapier, provide a stable API, or export every project area. Vendor/contact export permissions and checklist/document exports still need verification.

## Recommended approach

1. **Start with client-generated exports.** Have the couple download the budget spreadsheet and timeline PDF from their own project. Add guest-list and layout imports only when needed and with explicit consent because they contain personal guest data.
2. **Inspect representative files before writing parsers.** Do not invent spreadsheet column names or PDF layouts. Obtain sanitized sample exports (remove names, addresses, emails, phone numbers, vendor contact details, and payment references) and build parsers against the actual formats.
3. **Ask the planner/Aisle Planner support whether client accounts can authorize Zapier or export project-level vendor/contact data, invoices, files, and checklist data.** The publicly documented Zapier actions do not establish read access to an existing client workspace.
4. **Prefer an official/authorized interface.** If client-account Zapier authorization works and offers the required read triggers/actions, evaluate a small, scoped Zapier MCP integration. Otherwise, keep the import workflow.
5. **Do not scrape the client portal by default.** Avoid reverse-engineering private endpoints, automating authenticated browser sessions, or storing planner credentials/cookies. Revisit browser automation only if Aisle Planner explicitly permits it and the client account's access rights are clear.
6. **Keep the integration read-only initially.** The first release should retrieve and normalize the couple's own wedding information. No edits, messages, vendor outreach, payments, contract signing, or publishing actions.
7. **Reconcile with Finance carefully.** Imported planned amounts and due dates are not transactions. Match actual bank transactions separately, preserve source provenance, and never count planned expenses as paid spending. Internal transfers remain excluded from household spending.

## Proposed first-release import workflow

1. User exports the budget spreadsheet and timeline PDF from Aisle Planner.
2. User places the files in GuardianEye's protected Pending import location (or explicitly supplies them through a future supported import interface).
3. A local-only import tool validates file type and size, computes a SHA-256 hash, records source filename/import time, and stores the original under the protected document store.
4. A parser extracts budget categories, line items, vendor labels, planned amounts, invoice/payment amounts, due dates, and timeline entries only when those fields are actually present in the source.
5. Imported values retain their source document ID, source sheet/page, import timestamp, and parser version. Unknown or ambiguous values are preserved as unparsed rather than guessed.
6. Re-importing the same file hash is idempotent. A changed export creates a new source version and a reconciliation preview; it must not silently overwrite prior imported values.
7. MCP tools expose read-only summaries and source references. A planned payment remains planned until a separate bank transaction is matched; a matching candidate is not automatically marked paid.

The initial MVP should prioritize budget spreadsheet + timeline PDF. Guest list imports are optional and should be disabled by default because they introduce substantially more personal data than the budget/timeline use case.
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
