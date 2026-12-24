# DiCoPro MPC — Initial Product & Architecture Brainstorm Brief

**Authority:** Engineer Kirch Ivan Balite  
**Phase:** Discovery, Product Design & Modular Monolith Architecture Brainstorming (NO production coding yet)  
**Target Architecture:** **Modular Monolith** with **Branch-Head Configurable Business Logic Dashboard** and **Guided Cooperative Onboarding**

---

## 1. Core Architectural Direction (Approved Intent to Refine)

### A. Modular Monolith Topology
Single deployable application + single ACID relational database (strict schema/module boundaries, internal domain events, zero premature microservice overhead), cleanly partitioned into cohesive modules:

1. **`Platform / Onboarding & Tenancy`** — Cooperative profile, multi-branch topology (Branch Head scope vs. HQ/Main Office governance), guided setup wizard, cut-off opening balance migration, pilot verification mode.
2. **`Policy & Business Rules Engine` (Branch-Head Configurable Dashboard)** — Versioned, effective-dated configuration for:
   - Loan Products (interest formula: Flat vs. Diminishing, monthly/annual rates, terms, service charge %, CBU/savings retention %, penalty rules, manual vs. suggested penalty gate, max restructures, maturity penalty clauses).
   - Controlled Taxonomies (Membership types/statuses, agri flags, products/services catalog for patronage, training categories, payment methods).
   - Posting Rule Templates (mapping every operational transaction type to CDA-compliant or cooperative-approved COA accounts).
   - Approval Thresholds & Maker-Checker Matrices (Cashier / Encoder → Loan Officer → Bookkeeper → Branch Head → Board/Credit Committee).
   - **Safety Invariant:** Every policy edit requires an effective date + optional Board Resolution reference and NEVER mutates active signed Promissory Notes retroactively.
3. **`Membership & Member 360°`** — Permanent Member IDs (`DCP-0001`), Regular/Associate lifecycle, Agri/Farmer profiling (NCFRS, Coconut/Rice, Farm Area/Location), KYC documents, Seminars & Trainings, General Assembly / Committee Participation, unified Member 360° view.
4. **`Capital & Deposits (CBU & Savings)`** — Share Capital (CBU) subscriptions/deposits/adjustments, Member Savings deposits/withdrawals, running balances, automatic patronage/dividend eligibility inputs.
5. **`Credit & Lending`** — Application → Credit Evaluation → Approval → Release (atomic net proceeds + deductions) → Auto-Generated Installment Schedule → Collections & Allocation → Past-Due Monitor (manual Loan Officer penalty review queue) → Restructure (preserving original history + Board Resolution Ref) → Closure/Write-Off.
6. **`Commercial Operations & Patronage`** — Multi-purpose trading & service billing (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, custom products), Paid / Partially Paid receivables tracking, automatic Member Patronage accrual for annual patronage refunds.
7. **`Treasury & Cash Management`** — Cash on Hand, Petty Cash, multiple Bank Accounts, Cash Receipts, Cash Disbursements, Inter-Account Bank Deposits/Transfers (non-income/expense), physical cash count & bank reconciliation.
8. **`Accounting & Double-Entry General Ledger`** — Event-driven automatic journal generation (`Draft → Reviewed → Posted`, immutable reversals only), Chart of Accounts (CDA MC 2022-24 ready + legacy starter COA mapping), Subsidiary Ledger reconciliation checks, Trial Balance, and CDA Financial Statements.
9. **`Audit, Privacy & Data Governance`** — Immutable audit trail (who prepared, approved, posted, reversed), Data Privacy Act (RA 10173) access controls, backup/export hygiene.

### B. Guided Cooperative Onboarding Flow ("Configure Everything Before First Live Transaction")
A stateful, resumable, auditable onboarding wizard executed by HQ Admin / Branch Head + Bookkeeper:
1. **Cooperative & Branch Setup** — Name, CDA Reg No., branches, fiscal year, Member ID format (`DCP-0001`), target capacity.
2. **Module Activation** — Toggle Cooperative lines of business (Credit/Lending, CBU, Savings, Agri/NCFRS Profiling, Trading/Patronage, Seminars & Governance).
3. **Business Logic & Policy Seeding** — Choose preset (e.g., *DiCoPro MPC Baseline* or *Custom*), configure loan rates, deductions, penalty governance (manual Loan Officer review vs. rule-assisted), restructure caps, and Controlled Lists.
4. **Chart of Accounts & Automated Posting Rules** — Adopt CDA MC 2022-24 standard COA or customize starter COA, add Cash/Bank accounts, verify debit/credit posting templates for every transaction event.
5. **Staff Roles & Approval Thresholds** — Assign Cashier, Loan Officer, Bookkeeper, Sales Clerk, Branch Head, Audit Committee, and maker-checker limits.
6. **Cut-Off Date, Pilot Import & Opening Balance Lock** — Import 10–20 pilot members first (per DiCoPro's "PILOT FIRST" rule), validate balances against paper ledgers, import full ~773 member roster + opening CBU/Savings/Loans/Cash/Bank balances as of one single cut-off date, confirm `Trial Balance = 0` & subledger parity, then unlock live operations!

---

## 2. Key Open Questions for Maintainer Brainstorming with Engineer Kirch

1. **Deployment & Offline Topology:** Is DiCoPro MPC strictly cloud-hosted (web), local-first/on-prem office server with intermittent rural Bohol internet, or hybrid multi-branch sync?
2. **Multi-Branch Scope:** Is this tailored specifically for DiCoPro MPC first (1 main office + future branches) or designed from day 1 as a multi-tenant / multi-cooperative SaaS product where each coop/branch configures its own rules?
3. **Branch Head vs. HQ/Board Authority:** Which business rules can a **Branch Head** modify unilaterally vs. which require **Board Resolution / HQ Admin** dual approval (e.g., interest rates, penalty waivers, COA edits)?
4. **Tech Stack Choice for Production Modular Monolith:** Preferred backend/frontend stack (e.g., Laravel/PHP, ASP.NET Core/C#, or TypeScript/Node + Postgres)?
5. **Accounting Cut-Off & CDA Standards:** Should the default onboarding COA strictly follow **CDA MC 2022-24** (5-digit) with a mapping bridge from DiCoPro's 4-digit starter COA (`1010`–`6090`)?
6. **Trading / Inventory Depth:** For `Bukid Rice`, `Coco Peat`, `Coco Coir`, and `Trucking Services`, do we need full stock/inventory costing (COGS `5010`) or lightweight sales/patronage invoicing in v1?
