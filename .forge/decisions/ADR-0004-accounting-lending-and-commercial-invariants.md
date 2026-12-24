# ADR-0004: Accounting, Lending, Commercial Patronage & MIGS Invariants

- **STATUS:** `ACCEPTED`
- **DATE:** 2026-12-24
- **OWNER:** Engineer Kirch Ivan Balite (Technical Authority)
- **SUPERSEDES:** None
- **SUPERSEDED_BY:** None

## Context

Python decimal verification of [dicopro-mpc-v2-workbook-export.csv](../../docs/source/dicopro-mpc-v2-workbook-export.csv) exposed 8 systemic accounting and lending defects:
1. Net Proceeds formula added uncollected future interest across all 5 sample loans (`LOAN-EX-001`: ₱10,850 vs. ₱9,650), conflicting with `CD-EX-002` (₱9,700) and `JV-EX-002` (₱10,000).
2. All standard loan schedules charged `16%` principal/month instead of `1/6`, leaving 4% of principal unscheduled.
3. Restructure `REST-EX-001` computed flat `₱3,710/mo` while `SCH-EX-006` charged `₱70` interest (`2% × ₱3,500` single slice instead of balance).
4. `SCH-EX-006` column shift hid 66% of past-due arrears from the dashboard (`1` row reported vs. `2` actual).
5. `Cash & Bank Position` ignored `₱4,500` in bank deposits, producing three conflicting cash/bank balances while `Trial Balance Diff = 0`.
6. `CR-EX-003` (`OR-EX-103`) credited `1100 Loans Receivable` without principal/interest split, contradicting `PAY-EX-001` (`OR-EX-001`) and `JV-EX-003/004`.
7. `PAT-EX-005` (`Partially Paid`) had no `amount_paid` / `balance_due` or Trade AR account.
8. Starter 4-digit COA (`1010–6090`) lacked critical accounts and needed CDA MC 2022-24 alignment.

## Decision

1. **Chart of Accounts Standard (D5):** Ship **CDA MC 2022-24 (5-digit)** as the default onboarding COA preset, alongside an optional **extended Legacy 4-digit (`1010–6090`)** preset (augmented with `Accounts Receivable - Trade`, `Loan Service Fee Income`, `Penalty Income`, `Patronage Refund / ISC Payable`) and a `legacy_account_code` mapping column. Bind concrete `cash_bank_accounts` entities 1:1 to COA accounts.
2. **Operational-to-GL Posting Mode (D6):** Approved operational events (Loan Releases, Loan Payments, CBU/Savings Deposits & Withdrawals, Commercial Sales & AR Settlements, Cash Disbursements, Bank Transfers) **atomically auto-post balanced General Journal entries** within the same database transaction. Manual JVs, adjustments, reversals, and non-automated expenses always pass through `Draft → Bookkeeper/Branch Head Review → Posted`. Provide an optional Branch Policy toggle allowing an office to stage operational JVs as `Draft` for end-of-day Bookkeeper review. Enforce continuous GL-vs-Subledger parity checks.
3. **Lending Engine & Deduction Invariants (D7):**
   - Support both **Flat Add-On** (DiCoPro baseline preset) and **Diminishing Balance** as selectable policy methods per loan product and restructure.
   - Enforce `Net Cash Proceeds = Principal − Service Charge − Mandatory Savings/CBU Retention`, atomically crediting the member's Savings/CBU subledger and GL liability/equity account inside the loan release transaction.
   - Generate exact centavo schedules server-side with rounding residual in the final installment; supersede prior unpaid schedule rows cleanly on Restructure with `Board Resolution Ref`.
   - Derive delinquency strictly from `unpaid_due > 0 && due_date < business_date`.
   - Default to **Manual Penalty Review Queue** (suggested penalty computed; zero silent auto-posting without Loan Officer + approver action) and configurable payment allocation waterfall (`Penalty → Interest → Principal → Other`).
4. **Commercial Trading & Receivables Depth (D8):** Implement **lightweight Sales, Partial-Payment AR (`amount_paid`, `balance_due`, settlement ledger), and Patronage Billing** in v1 (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, custom catalog). Park perpetual warehouse inventory & COGS (`5010`) accounting for v2.
5. **Patronage, Dividends & MIGS Scope (D9):** Capture all source inputs and expose **Member 360° + configurable MIGS Advisory Indicators** in v1 (commercial patronage + configurable toggle to include loan interest paid, CBU history, seminar/GA attendance logs). Defer the Year-End Net Surplus / ISC Dividend & Patronage Refund payout engine to Phase 2.

## Consequences

- **Positive:** Mathematically closes all 8 workbook defects by construction; keeps v1 sharply scoped to core daily cooperative operations while capturing 100% of clean audit-grade inputs needed for Phase 2 surplus distribution and inventory.
- **Tradeoffs:** Cooperatives needing full warehouse stock costing or automated year-end dividend distribution must wait for Phase 2 modules (cleanly bounded via `CommercialPatronage` and `CapitalDeposits` contracts).

## Alternatives considered

- **Always-Draft operational posting only:** Rejected as default because intraday subledger-vs-GL lag recreates manual reconciliation fatigue (kept as an opt-in Branch Policy toggle).
- **Full perpetual inventory + year-end dividend payout in v1:** Rejected to avoid delaying core lending, CBU/savings, treasury, and GL cut-off delivery.

## Evidence / references

- [docs/discovery/WORKBOOK_DIGEST.md](../../docs/discovery/WORKBOOK_DIGEST.md)
- Read-only Python decimal audit of [docs/source/dicopro-mpc-v2-workbook-export.csv](../../docs/source/dicopro-mpc-v2-workbook-export.csv) (2026-12-24)
- Grill Decisions D5, D6, D7, D8, D9 locked with Engineer Kirch Ivan Balite (2026-12-24)
