# Student-loan provider feasibility: Nelnet and Sallie Mae

- Research date: 2026-12-12
- Related issues: [#220](https://github.com/jakehayes12798/guardian-eye/issues/220) (Nelnet); [#221](https://github.com/jakehayes12798/guardian-eye/issues/221) (the Sallie Mae research was first tracked there; on 2026-12-13 it was retitled "Import and review manually obtained credit reports")
- Status: historical evidence. [ADR-0023](../adr/0023-liability-ingestion-from-credit-reports.md) decides against live provider connections for liabilities and uses reviewed credit report uploads instead. This document records why no provider was chosen.

## Executive decision

Do not implement either servicer as a production integration yet. Mastercard Open Finance US (the current Finicity product) is the strongest provider to investigate commercially because Mastercard publishes a dedicated student-loan data offering. However, public evidence does not establish that GuardianEye can obtain production access for a consumer-directed household PFM use case, nor that the exact Nelnet federal-servicer and Sallie Mae portals can be connected reliably today.

Plaid is not a universal shortcut:

- Plaid's current changelog says it discontinued Liabilities support for federal student-loan providers including Nelnet. Older launch announcements and institution directories should not override this current product notice.
- Plaid's Liabilities API documentation contains Sallie Mae-specific balance semantics, but that schema behavior does not prove that Sallie Mae is currently selectable or connectable in Plaid Link. A third-party connector monitor currently reports the Sallie Mae Plaid connection as unavailable. Treat Plaid as a conditional candidate only after a live Link proof of concept.

Until provider access and exact institution coverage are confirmed, keep the Nelnet feature issue (#220) open, track Sallie Mae live sync in its own issue (none exists since #221 was repurposed), and do not ship credential-based portal scraping.

## Existing GuardianEye architecture

The repository already has a Finance Lens backed by Plaid. It stores linked Plaid Items, bank/card accounts, balances and transaction history. Its `IFinanceSource` seam is specifically shaped around Plaid Link, public-token exchange, accounts, transaction-sync cursors and Plaid webhook keys. It is not a general loan-liability abstraction and should not be stretched to imply it supports student loans.

Student loans should be modeled as persistent liabilities, not bills or ordinary deposit/credit-card accounts. The canonical model needs loan-level identity and history: current principal/payoff balance, accrued interest (with source-specific inclusion semantics), APR/rate type, loan type/status, required payment, due date, repayment plan, source-effective time, retrieval time and provenance. Preserve multiple loans under one servicer login. Keep payment initiation and repayment-setting changes out of scope.

A provider-neutral `ILiabilitySource` boundary (named for liabilities in general, see ADR-0023) should be separate from `IFinanceSource`. Provider adapters can be selected later without coupling the domain model to Plaid or Mastercard.

## Provider findings

### Plaid

**Nelnet federal student loans: not supported by Plaid Liabilities according to the current changelog.**

Plaid's changelog states that Liabilities support for federal student-loan providers, including Nelnet, was discontinued. Plaid's API product docs remain useful for understanding the former liability schema, but must not be read as proof of current institution availability.

**Sallie Mae: conditional candidate, not confirmed.**

Plaid's Liabilities API docs describe Sallie Mae-specific balance handling: the reported student-loan balance includes principal plus outstanding interest, and the separate outstanding-interest amount is null in that documented case. If this provider is ever enabled, the normalizer must not add the interest twice. A third-party connector-status page currently reports the Sallie Mae Plaid connector unavailable; confirm directly in a live Plaid Link session before relying on it.

Sources:
- [Plaid changelog](https://plaid.com/docs/changelog/)
- [Plaid Liabilities API](https://plaid.com/docs/api/products/liabilities/)
- [Sallie Mae / Plaid connector status (third-party)](https://fintable.io/coverage/banks/United%20States/30895_sallie-mae)

### Mastercard Open Finance US (Finicity)

**Product fit: promising. Commercial access and exact coverage: unconfirmed.**

Mastercard publishes a dedicated *Finicity Manage for Student Loan Data* product brief. It describes normalized student-loan account, group and loan-level data, payment details, payoff information, repayment-plan information and historical transaction/statement data. It explicitly directs interested parties to contact a Finicity business representative.

This is a commercial product offering, not evidence that a personal household application can self-serve production credentials or use every student-loan endpoint. Mastercard's developer portal exposes onboarding documentation and a sandbox workflow. Production use requires Mastercard's partner onboarding/contract process; public production pricing is not published as a simple self-serve price.

Important coverage caveat: a third-party directory lists a Finicity institution called **NelNet Student Loan** with domain `secure.nelnet.com` and institution ID `5640`, but currently marks the connector unavailable/not supported by that directory. This is not the same domain as the Department of Education's current federal servicer portal, `nelnet.studentaid.gov`. Do not infer federal Nelnet coverage from a similarly named private/commercial connector.

For Sallie Mae, a third-party aggregator directory reports Mastercard Open Finance coverage, but that is not a Mastercard guarantee and does not confirm availability of the dedicated student-loan data product for GuardianEye's use case.

Sources:
- [Mastercard Open Finance US developer resources](https://www.mastercard.com/content/mccom/global/en/business/open-finance/developer.html)
- [Mastercard developer onboarding](https://developer.mastercard.com/open-banking-us/documentation/onboarding/)
- [Finicity Manage for Student Loan Data product brief (PDF)](https://finweb-frontend-us-cf.openbanking.mastercard.com/wp-content/uploads-new/2024/04/24093431/Student_Loan_Data.pdf)
- [NelNet Student Loan / Finicity connector status (third-party)](https://fintable.io/coverage/banks/United%20States/3116_nelnet-student-loan)
- [Sallie Mae / Mastercard Open Finance listing (third-party)](https://www.openbankingtracker.com/mastercard-open-banking/sallie-mae)

### Sallie Mae first-party authorization

No public self-service developer API or public OpenAPI specification was identified in this research. Sallie Mae publishes an Information Release Form that lets a borrower authorize disclosure of loan information to a named third party. This may be a manual, case-by-case route for obtaining records, but it is not a scalable live-sync API and should not be represented as one.

Source: [Sallie Mae Information Release Form (PDF)](https://www.salliemae.com/content/dam/slm/writtencontent/Forms/OLS/forms_ols_informationRelease.pdf)

### Other aggregators

MX can be evaluated as a secondary candidate, but current public connection-status monitoring reports Nelnet connectivity unavailable across providers. This monitoring is third-party evidence, not an authoritative MX commitment. Do not invest in an MX adapter until MX confirms the exact institution/portal, permitted consumer-PFM use and required data fields in writing.

Source: [US Open Banking connectivity status (third-party)](https://oran-dev.com/usobconn/)

## Vendor diligence checklist

Before implementation, obtain written answers from Mastercard/Finicity (and any fallback provider) to all of the following:

1. Can GuardianEye, a small consumer-directed household PFM application, be approved for the student-loan data product? Is the product limited to lenders, loan originators, employers or other approved business categories?
2. What are the production onboarding requirements, minimum commitments, per-consumer/per-connection/report charges, refresh charges and ongoing minimums?
3. Can a consumer link the exact **federal Nelnet StudentAid.gov servicer portal** (`nelnet.studentaid.gov`), not merely a similarly named `secure.nelnet.com` connection?
4. Can a consumer link Sallie Mae's borrower portal, and does the connection return student-loan records rather than only a generic deposit account?
5. Are multiple loans returned separately, including stable loan identifiers?
6. Which fields are actually returned for each servicer: principal, payoff balance, accrued interest, interest rate/type, loan status, payment amount, next due date, repayment plan, transactions and source-as-of timestamps?
7. What does each balance include? In particular, is accrued interest already included in total balance?
8. What are consent duration, refresh cadence, MFA/re-authentication behavior, revocation semantics, retention limits and permitted data uses?
9. Is there a production test path with synthetic or explicitly consented test accounts before committing to a contract?

A provider is not accepted based only on a bank-directory listing or a successful sandbox call. The gate is a successful, consented production-like connection to the exact target portal, with multiple loan-level records and field semantics verified.

## Recommended delivery sequence

1. Complete vendor diligence and request commercial access details. Do not create production credentials until cost and permitted use are acceptable.
2. Run a small proof of concept for Nelnet and Sallie Mae independently. Capture only synthetic/test evidence or explicitly consented test data; never commit borrower data or credentials.
3. Define the provider-neutral student-loan model and source contract after the real payloads are known.
4. Implement the provider adapter(s), consent/link flow, secure token storage, sync history, idempotent loan upserts and read-only MCP tools.
5. Add secure statement/document import and manual balance reconciliation as a fallback if a servicer cannot be connected.
6. Keep the Nelnet feature issue (#220), and a Sallie Mae issue once one is filed, open until the exact account links and normalized loan records pass end-to-end verification.

## Explicit non-goals

- No portal scraping, browser automation, credential collection or MFA circumvention.
- No payment initiation, autopay changes, repayment-plan changes or loan servicing actions.
- No assumption that a bank-account connector's generic account balance is equivalent to a complete loan-level liability record.
- No double-counting accrued interest when the provider's total balance already includes it.
