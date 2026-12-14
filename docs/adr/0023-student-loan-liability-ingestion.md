# Student-loan liability ingestion and provider boundary

- Status: Proposed
- Date: 2026-12-12
- Related: [Nelnet integration #220](https://github.com/jakehayes12798/guardian-eye/issues/220); the Sallie Mae research was first tracked in [#221](https://github.com/jakehayes12798/guardian-eye/issues/221), which on 2026-12-13 was retitled "Import and review manually obtained credit reports" and no longer tracks a live Sallie Mae integration
- Research: [Student-loan provider feasibility](../architecture/student-loan-provider-research.md)

## Context

The Finance Lens currently integrates Plaid for bank/card accounts, balances and transactions. Its `IFinanceSource` contract is shaped around Plaid Link, transaction cursors and webhook verification. Student-loan liabilities have different identity, balance, interest and repayment semantics and should not be forced into the bank-account model.

Provider feasibility is unresolved. Plaid's current changelog says federal student-loan Liabilities support, including Nelnet, was discontinued. Plaid documents Sallie Mae-specific balance semantics, but that does not establish current Link availability. Mastercard Open Finance US (Finicity) publishes a dedicated student-loan data offering, but production eligibility, pricing and exact servicer portal coverage require commercial confirmation and proof of concept.

## Proposed decision

- Create a separate student-loan liability domain boundary and a provider-neutral source contract (provisionally `IStudentLoanSource`); do not extend `IFinanceSource` with servicer-specific assumptions.
- Represent each loan as a persistent liability with stable provider identity, subject/household ownership, balance history, source and retrieval timestamps, and loan-specific repayment metadata.
- Preserve provider-specific balance semantics explicitly. A total balance may already include accrued interest; normalization must not add the same interest twice.
- Keep student-loan payment obligations distinct from ordinary bills while allowing a later read model to show upcoming required payments.
- Store provider tokens only through the existing secret-management boundary; persist secret identifiers, not credentials. Enforce per-person authorization and audit reads/writes.
- Keep all integration behavior read-only. No payment or repayment-setting actions.
- Do not select a production provider until it passes the vendor diligence and exact-institution proof-of-concept gate in the research document.
- Provide secure statement/document import and manual reconciliation as the fallback when live connectivity is unavailable.

## Consequences

- The student-loan model remains independent of the aggregator selected for each servicer.
- A shared provider adapter may eventually support both servicers, but only if actual product coverage and payloads confirm it.
- Provider onboarding cost and terms become explicit product dependencies rather than hidden implementation assumptions.
- Feature issue #220 remains open until live account linking and loan-level sync are verified. Live Sallie Mae sync has no tracking issue since #221 was repurposed for credit-report import; file one through Issue intake if it is still wanted.
