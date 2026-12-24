# ADR-0003: Tiered Branch-Head Policy Governance & Hybrid Cut-Off Migration

- **STATUS:** `ACCEPTED`
- **DATE:** 2026-12-24
- **OWNER:** Engineer Kirch Ivan Balite (Technical Authority)
- **SUPERSEDES:** None
- **SUPERSEDED_BY:** None

## Context

Because every cooperative office or branch installs the product standalone, local leaders must configure their own loan terms, fees, trading catalog, posting templates, and approval thresholds without code edits. At the same time, the DiCoPro MPC workbook repeatedly stresses Board Resolution governance, Bookkeeper sign-off on COA/posting rules, non-retroactive Promissory Note terms, and a "PILOT FIRST" (10–20 members) reconciliation before migrating ~773 existing members.

## Decision

1. **Tiered Branch-Head Policy Governance (D4):**
   - **Tier 1 (Branch Head Unilateral — Versioned, Effective-Dated & Audited):** Commercial product/service catalog & unit prices, controlled dropdown lists, reminder thresholds, operational queues.
   - **Tier 2 (Dual-Controlled Financial Governance):** Loan product rates, terms, service charges, mandatory savings/CBU retentions, penalty formulas & waivers, restructure caps, COA & Posting Rule templates, Opening Balance Lock, and high-value approval thresholds require **Effective Date + Board Resolution Reference + Bookkeeper/Oversight second sign-off**.
   - **Audited Small-Branch Override:** A cooperative with minimal staffing may enable a single-approver override **strictly during initial Onboarding**, which records a permanent high-visibility audit flag on every Tier 2 publication.
2. **Non-Retroactive Contract Snapshots & Dry-Run Simulator (D4):**
   - Policy edits create immutable version `N+1`; rollback creates version `N+2` referencing `N`.
   - Originating a loan freezes a `contract_policy_snapshot` (`policy_version_id`) on the loan contract; future policy edits never retroactively mutate signed Promissory Notes unless formally restructured.
   - Every financial policy or posting rule draft must pass a live **Dry-Run Simulation** (sample `₱10,000` transaction showing exact Dr/Cr entries and zero balance diff) before publication.
3. **Hybrid Guided Cut-Off Migration Wizard (D11):**
   - Provides downloadable standardized **Excel/CSV templates** (with strict schema, type, column-shift, duplicate Member ID, and duplicate OR validation + dry-run diff preview) alongside **guided manual entry** for paper-only records.
   - Enforces the **"PILOT FIRST"** gate: 10–20 pilot members + opening balances must be imported and signed off against paper ledgers before full ~773-member cut-off migration.
   - Enforces the **Opening Balance Lock Gate**: live daily operations remain locked until `Trial Balance Diff == ₱0.00` AND all subledger-to-GL parity checks (`Loans`, `CBU`, `Savings`, `Cash/Bank`, `Trade AR`) pass as of the single cut-off date.

## Consequences

- **Positive:** Eliminates hardcoded cooperative rules while preventing unauthorized rate tampering, silent retroactive contract edits, and garbage-in spreadsheet migrations.
- **Tradeoffs:** Slightly longer initial setup flow before first live transaction, intentionally trading five minutes of wizard discipline for audit-clean books.

## Alternatives considered

- **Unilateral Branch-Head control over all financial rules:** Rejected because single-actor control over interest rates, posting rules, and penalty waivers weakens cooperative fraud controls.
- **Direct parser for arbitrary legacy 17-sheet Excel workbooks:** Rejected as primary ingestion path because real-world sheets suffer formula drift and shifted columns (observed directly in `SCH-EX-006`).

## Evidence / references

- [docs/source/dicopro-mpc-v2-workbook-export.csv](../../docs/source/dicopro-mpc-v2-workbook-export.csv) (Governance rules: `LOAN CONTROL`, `OPENING BALANCES`, `PILOT FIRST`; `SCH-EX-006` column shift)
- Grill Decisions D4, D11 locked with Engineer Kirch Ivan Balite (2026-12-24)
