# Liability ingestion from reviewed credit reports

- Status: Accepted
- Date: 2026-12-12, revised 2026-12-15 before acceptance. The source changed from a live provider connection to reviewed credit report uploads.
- Related: [Reviewed credit report import #225](https://github.com/jakehayes12798/guardian-eye/issues/225) (delivered); [Reviewed credit-report liabilities #220](https://github.com/jakehayes12798/guardian-eye/issues/220)
- Evidence: [Student-loan provider feasibility](../architecture/student-loan-provider-research.md), which records why live provider connections were not chosen

## Context

The Finance Lens integrates Plaid for bank and card accounts, balances and transactions. Its `IFinanceSource` contract is shaped around Plaid Link, transaction cursors and webhook verification. Liabilities such as student loans, and later mortgages, auto loans and credit cards, have different identity, balance, interest and repayment semantics and should not be forced into the bank-account model.

Live provider connections for liabilities were investigated and not chosen. Plaid's changelog says federal student-loan Liabilities support, including Nelnet, was discontinued. Mastercard Open Finance US (Finicity) publishes a student-loan data offering, but production eligibility, pricing and servicer coverage need commercial confirmation and a proof of concept.

The household has a path that needs neither provider. A person gets their own report from AnnualCreditReport.com, uploads one bureau's text-based PDF through the gateway's one-use page, reviews the redacted extracted text, and only the reviewed text is kept as a snapshot. The PDF is never retained. That flow is built: `start_credit_report_import`, `list_credit_reports`, `get_credit_report_data`, `search_credit_report_data` and `delete_credit_report`.

## Decision

- Create a separate liability domain boundary in the Finance Lens with a liability-neutral source contract, `ILiabilitySource`. It is not specific to student loans, so other liabilities can use it later. Do not extend `IFinanceSource` with liability assumptions. Under ADR-0004 this contract belongs to the Finance Lens and is not shared with other Lenses.
- The first source is the reviewed credit report. Liabilities are read from a confirmed credit report snapshot, never from a live provider connection.
- Each liability keeps its source: the bureau, the report's as-of date, the import time and the snapshot it came from. Chat can then say where a figure came from and how old it is (ADR-0009, ADR-0015).
- Treat every figure as as-of the report date, not live. Show its age, and keep the existing reminder when the newest report is at least 90 days past its as-of date.
- Represent each liability as a persistent record with an identity that lets a later report match the same debt (for example by creditor and masked account number), subject and household ownership, a balance history by report, and type-specific repayment details when the report supplies them. A later report adds a new observation and does not overwrite the earlier one.
- Preserve source-specific balance semantics explicitly. A reported balance may already include accrued interest, and normalization must not add the same interest twice.
- Keep liability payment obligations distinct from ordinary bills, while allowing a later read model to show upcoming required payments when a report states them.
- Enforce per-person authorization and audit reads and writes with the existing Finance access rules. Deleting a report also removes the liability observations derived from it.
- Keep all behavior read-only. No payment or repayment-setting actions.
- Do not add a live aggregator for liabilities, whether Plaid, Mastercard Open Finance or another. A later ADR would have to supersede this one, and the provider would first have to pass the vendor diligence and exact-institution proof-of-concept gate in the research document.
- Statement and document import with manual reconciliation remain the fallback when a report lacks a liability or is out of date.

## Consequences

- Liability data is only as fresh as the latest uploaded report and depends on the person uploading it. Accuracy depends on the best-effort extraction, which the person reviews before anything is kept.
- The household takes on no aggregator terms, pricing or servicer coverage.
- The liability model is independent of how a figure arrives, so another source can implement `ILiabilitySource` later without changing it.
- Confirming a report adds dated observations. Older confirmed reports are indexed on the first authorized liability read or the next confirmed import.
- Match a debt automatically only when its normalized creditor and visible account ending identify one candidate without a competing observation. The person or an active guardian can explicitly resolve a pending match or identify a separate account.
- The source reads identifiable labeled tradelines. Extraction depends on the layout of the reviewed text, and the original reviewed snapshot remains available for checking partial results.
