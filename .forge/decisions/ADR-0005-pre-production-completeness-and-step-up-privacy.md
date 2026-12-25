# ADR-0005: Pre-Production Cooperative Completeness, Progressive Onboarding, and Password-Confirmed RA 10173 Privacy

- **Date:** 2026-12-26
- **Status:** Accepted
- **Technical Authority:** Engineer Kirch Ivan Balite
- **Promoted Code Merge SHA:** `main@2614a4c668313a483828a293a5748eadc5f6930c` (from `feat/pre-production-completeness@f8de8b60a0fe0d54982e869984bba5bbfe79c601`)

## Context

Following acceptance of `v1 Core` (`main@c276b6d9`) and `v1 UX Overhaul` (`main@774c3caf`), a pre-deployment audit and interactive `/grill-me` alignment locked 11 operational cooperative requirements for Philippine CDA-regulated agricultural multi-purpose cooperatives (DiCoPro MPC), followed by hands-on first-bootstrap usability testing and a 5-role live business day simulation.

## Decisions

1. **Full Cooperative Operations Completeness (`W-006` + `W-007`):**
   - **Staff Lifecycle Recovery & Hierarchy:** `PUT /api/v1/platform/users/{id}`, `/unlock`, `/reset-password` (forcing rotation), and non-self `/reset-mfa`, with strict `SystemAdmin` hierarchy guards (non-`SystemAdmin` cannot create/escalate/mutate `SystemAdmin`) and `ORDER BY id ASC FOR UPDATE` last-admin protection.
   - **RA 9520 Share Capital Protection & Debt Offset:** CBU cash withdrawal requires inactive/withdrawn/deceased membership and zero open loan/Trade AR obligations; active members may settle obligations via coordinated `POST /api/v1/capital/debt-offset` allocating `Penalty -> Due Interest -> Principal` with balanced GL lines.
   - **Full Lending Lifecycle:** `PN` serial registration, co-makers/collateral, reject/under-collection/follow-up/write-off states, configurable restructure arrears (`CASH_FIRST_ONLY`/`DUAL_WAIVER`/`CAPITALIZE`), configurable grace/maturity penalty deduplication, and `PRORATED_UNEARNED_REBATE` Early Full Payoff with persisted `interest_rebated` for lossless reversal.
   - **Dual-Control Coordinated Reversals & Permanent BIR Serial Voiding:** Maker-checker reversals across Loan Payments, Capital Deposits, Commercial Invoices (`VOIDED`), and Treasury Transactions preserving `0.00` 5-way subledger parity and permanently burning `VOIDED` BIR OR/SI/CV serials.
   - **Accounting & Treasury Controls:** Non-control COA expense disbursements, custom COA & Cash/Bank account CRUD (restricted to cash/bank/zero-balance GL accounts), High-Value Disbursement approval queue, Draft JV line inspector, Monthly/Annual Fiscal Period Locks (`422 ACCOUNTING_PERIOD_CLOSED`), CDA Statement of Financial Condition & Statement of Operations, GL Account Ledger Card, Daily Physical Cash Count, and point-in-time Bank Reconciliation.
   - **25-Column Migration & Audited CAPR Exports:** 25-column workbook CSV + multi-loan + opening Trade AR migration, post-migration `membership.member_code_seq` auto-sync, enriched QuestPDF documents downloaded in-place without blank popup tabs, and 5 role-gated RA 10173-audited CAPR CSV exports with formula-injection neutralization.
2. **Progressive 6-Step First-Bootstrap Onboarding:**
   - First-time admin bootstrap displays a concise 3-step overview; Setup Mode hides Backups on `/` and renders strictly one active step at a time across all 6 inline steps (`Office Profile -> Modules -> Policy Baseline -> COA & Bank -> Staff & Roles -> 6A/6B/6C/6D Pilot & Cut-Off Lock`) with paired Download/Upload CSV cards and a concise Setup Guide on every step.
3. **Password-Confirmed RA 10173 PII Reveal for All Active Staff Roles:**
   - Common member view (`GET /api/v1/members/{id}`) keeps full names readable while always masking all 8 sensitive demographic/agricultural fields (`Birthdate`, `Contact`, `Email`, `Street Address`, `NCFRS #`, `Farm Location`, `Emergency Contact`, `Spouse/Next of Kin`) with zero query-string bypass.
   - Every active authenticated staff role (including `Cashier` and `Sales Clerk`) may uncover masked fields via `POST /api/v1/members/{id}/reveal-pii` by confirming their own login password (verified via constant-time PBKDF2-SHA512 through `IPlatformTenancyService.VerifyCurrentUserPasswordAsync`) plus a documented reason (`min 4 chars`), recorded immutably in `audit.pii_access_logs`.

## Consequences

- DiCoPro MPC reaches full day-to-day Philippine cooperative operational readiness with verified `0.00` 8/8 subledger-to-GL parity, immutable auditability, and 49/49 passing native PostgreSQL 16 tests.
- All 5 cooperative roles (`BranchHead`, `Bookkeeper`, `LoanOfficer`, `Cashier`, `SalesClerk`) are verified end-to-end across a full simulated business day in the live browser.
