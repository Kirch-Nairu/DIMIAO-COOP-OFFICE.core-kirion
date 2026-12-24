# DiCoPro MPC — Modular Monolith Architecture

- **STATUS:** `ACCEPTED` (Blueprint locked by Engineer Kirch Ivan Balite on 2026-12-24; pre-implementation)
- **TARGET TOPOLOGY:** Standalone per-cooperative / per-branch LAN office server
- **RUNTIME STACK:** ASP.NET Core (.NET C#) + PostgreSQL + React/TypeScript SPA

---

## 1. High-Level Runtime Topology

Each cooperative office or branch runs one **standalone installation** on a dedicated Windows (or Linux) office PC/mini-server connected to the office LAN:

```text
[Office LAN Browsers: Cashier | Loan Officer | Bookkeeper | Sales Clerk | Branch Head | Audit]
                                         │
                             HTTP/HTTPS on Office LAN
                                         ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  DiCoPro.Host (Single ASP.NET Core Process / Windows Service)              │
│  ├── Embedded React + TypeScript SPA (static assets on same origin)        │
│  ├── REST API (/api/v1/*) with local RBAC & Idle Session Security          │
│  ├── 10 Strictly Bounded C# Modular Monolith Assemblies                    │
│  ├── In-Process Transactional Domain Event Dispatcher (same ACID tx)       │
│  ├── Deterministic Server-Side PDF Renderer (A4 / Half-Letter)             │
│  └── Scheduled Encrypted pg_dump Backup Worker (Local + USB + Opt. Cloud)  │
└───────────────────────────────────────┬────────────────────────────────────┘
                                        │ ACID Local Connection
                                        ▼
┌────────────────────────────────────────────────────────────────────────────┐
│  PostgreSQL (Single Instance, Per-Module Logical Schemas)                  │
│  platform | policy | membership | capital | lending |                      │
│  commercial | treasury | accounting | audit | documents                    │
└────────────────────────────────────────────────────────────────────────────┘
```

---

## 2. Solution & Module Boundaries (10 Modules)

Strict compile-time enforcement via C# project references + automated architecture boundary tests:
- Each module exposes a thin `*.Contracts` surface (commands, queries, DTOs, domain events) and keeps its `Domain`, `Application`, and `Infrastructure/Persistence` internal.
- **Rule:** No module may reference another module's `Infrastructure` project or issue SQL directly against another module's PostgreSQL schema (read-only cross-module views such as `Member 360°` compose via explicit module query contracts or dedicated read projections).

| # | Module (`src/Modules/...`) | PG Schema | Owned Responsibilities | Key Downstream Consumers |
|---|---|---|---|---|
| 1 | `PlatformTenancy` | `platform` | Office/Cooperative profile, branch metadata, staff users, local RBAC roles, Onboarding Wizard state machine (`SETUP → PILOT → LOCKED_LIVE`), environment mode gate. | All modules (auth context, onboarding gate) |
| 2 | `PolicyRules` | `policy` | Versioned, effective-dated policies (Loan products, interest methods, fees/retentions, penalty gates, restructure caps, controlled taxonomies, posting rule templates, approval thresholds, MIGS rules); tiered approval workflow; Dry-Run Simulator. | `Lending`, `CommercialPatronage`, `Treasury`, `AccountingGl`, `Membership` |
| 3 | `Membership` | `membership` | Permanent Member IDs (`DCP-0001`), Regular/Associate lifecycle, NCFRS & Agri profile (Coconut/Rice, farm area/location), Seminars & Trainings, Activities/GA participation, Member 360° & MIGS advisory read model. | `CapitalDeposits`, `Lending`, `CommercialPatronage`, `Documents` |
| 4 | `CapitalDeposits` | `capital` | Share Capital (CBU) and Member Savings accounts, append-only deposit/withdrawal/adjustment/retention ledgers, running balances, dividend/CBU eligibility snapshots. | `Lending` (retention auto-credits), `AccountingGl`, `Membership` (360°) |
| 5 | `Lending` | `lending` | Loan applications, credit evaluation & approvals, atomic release with frozen `contract_policy_snapshot`, Flat Add-On & Diminishing Balance schedule engine, payment allocation waterfall, derived past-due detection, Manual Penalty Review Queue, Restructures (preserving original history + Board Resolution Ref). | `CapitalDeposits`, `Treasury`, `AccountingGl`, `Documents`, `Membership` |
| 6 | `CommercialPatronage` | `commercial` | Trading & services catalog (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, custom SKUs), sales/service billing, partial-payment Accounts Receivable & settlement rows, member patronage accrual (with configurable loan-interest patronage toggle). | `Treasury`, `AccountingGl`, `Documents`, `Membership` |
| 7 | `Treasury` | `treasury` | Concrete `cash_bank_accounts` entities bound 1:1 to COA accounts, Cash Receipts, Cash Disbursements, Inter-Account Bank Deposits & Transfers (non-income/expense), physical cash count & bank reconciliation workspaces. | `AccountingGl`, `Documents` |
| 8 | `AccountingGl` | `accounting` | Chart of Accounts (CDA MC 2022-24 5-digit default + extended 4-digit legacy preset with `legacy_account_code`), atomic event-driven journal posting (`Draft → Reviewed → Posted → Reversed`), manual JVs, mandatory GL-vs-Subledger parity verification, Trial Balance, CDA Financial Statements. | Reports, `Documents`, Onboarding Opening Balance Lock |
| 9 | `AuditPrivacy` | `audit` | Append-only immutable audit log (actor, role, timestamp, entity, before/after diff, board resolution ref), RA 10173 PII read/export log, backup execution & restore drill log. | All modules (cross-cutting interceptor/service) |
| 10 | `Documents` | `documents` | Deterministic server-side A4/Half-Letter PDF generation (Payment Receipt/Slip, Cash Voucher, Loan Disclosure & Amortization Schedule, Member Statement of Account, Trial Balance) + physical pre-numbered BIR OR/CV/PN serial cross-tracking & deduplication. | `Lending`, `CapitalDeposits`, `CommercialPatronage`, `Treasury`, `AccountingGl` |

---

## 3. Core Transactional & Domain Invariants

### A. Single-Source Atomic Event-to-GL Flow
```text
Trigger (Authorized Role + Idempotency Key)
  → Domain Validation & Policy Version Lookup
  → Persist Operational Ledger Row(s) (append-only, business_date + UTC recorded_at)
  → Cross-Module Side Effects in SAME ACID TX (e.g., Loan Release auto-credits Member Savings)
  → Resolve Active Posting Rule Template in AccountingGl
  → Write Balanced Journal Entry (Sum(Dr) == Sum(Cr), Posted or Draft per Branch Policy)
  → Append AuditPrivacy Entry
  → Commit PostgreSQL Transaction
```
- **Zero double-encoding:** Operational registers and GL can never drift out of sync (closing the 3-way Cash/Bank and unposted CBU/Savings defects observed in the V2 workbook).
- **Mandatory Parity Gate:** Financial reporting and Onboarding Go-Live continuously assert:
  - `Trial Balance: Sum(Debits) == Sum(Credits)`
  - `GL Loans Receivable == Sum(Active Loan Subledger Principal Balances)`
  - `GL Members' Share Capital == Sum(Member CBU Subledger Balances)`
  - `GL Members' Savings Deposits == Sum(Member Savings Subledger Balances)`
  - `GL Trade AR == Sum(Open Commercial Patronage Receivables)`
  - `GL Cash/Bank Accounts == Treasury Account Calculated Balances`

### B. Atomic Loan Origination & Exact Schedule Engine
- `Net Cash Proceeds = Principal − Service Charge − Mandatory Savings/CBU Retention` (closing the workbook bug that added uncollected future interest into cash proceeds).
- Example (`₱10,000` principal, `3%` service charge, `0.5%` savings retention, `2%/mo` × `6` mos Flat Add-On):
  - `Dr Loans Receivable (CDA / 1100): ₱10,000.00`
  - `Cr Cash/Bank Account: ₱9,650.00`
  - `Cr Service Charge / Loan Fee Income: ₱300.00`
  - `Cr Members' Savings Deposits (CDA / 2020): ₱50.00` (atomically writes a `+₱50.00` retention credit row in `capital.savings_ledger`!)
- Schedule generator supports **Flat Add-On** (DiCoPro default) and **Diminishing Balance**, computes exact centavo rows, and places any rounding residual strictly on the final installment (closing the 4% principal shortfall defect).
- Restructures explicitly snapshot their calculation method, link `supersedes_schedule_version`, require `Board Resolution Ref`, and supersede old unpaid installments cleanly (closing the `SCH-EX-006` ₱70 interest-base defect).
- Delinquency (`Days Past Due`, `Unpaid Due`) is strictly derived from `installment.unpaid_due > 0 && installment.due_date < current_business_date` — never driven by editable status strings (closing the `SCH-EX-006` hidden-arrears column shift).

### C. Tiered Branch-Head Policy Versioning
- **Tier 1 (Branch Head Unilateral — Effective-Dated & Audited):** Commercial catalog items & unit prices, controlled dropdown lists, collection reminder thresholds, operational queues.
- **Tier 2 (Branch Head + Effective Date + Board Resolution Ref + Bookkeeper/Oversight Second Approval):** Loan rates/terms/fees/retentions, penalty formulas & waivers, restructure caps, COA accounts & posting rule templates, Opening Balance Lock, high-value disbursement thresholds.
- **Small-Branch Override:** Configurable **only** during initial Onboarding; loudly logged in `AuditPrivacy` on every single-signoff Tier 2 publish.
- **Dry-Run Simulator:** Every financial policy or posting rule draft executes a live preview (e.g., sample `₱10,000` loan release + payment + Dr/Cr entries) and blocks activation if unbalanced or mapped to an invalid/inactive account.

### D. Guided Onboarding & Cut-Off Migration State Machine
```text
STEP 1: Office & Branch Profile (Name, CDA Reg No., Fiscal Year, Member ID Pattern)
  → STEP 2: Module Activation (Credit, CBU, Savings, Agri/NCFRS, Commercial/Patronage, Governance)
  → STEP 3: Policy Seeding (DiCoPro MPC Baseline Preset or Custom; confirm all policy clauses)
  → STEP 4: COA & Bank Setup + Posting Rule Dry-Run Verification (CDA MC 2022-24 or Legacy 4-digit)
  → STEP 5: Staff Accounts, Roles, Maker-Checker Limits (+ optional audited Small-Branch Override)
  → STEP 6A: Hybrid Pilot Import (10–20 members via validated Excel/CSV templates or manual entry)
             + Paper-Ledger Verification Sign-Off ("PILOT FIRST")
  → STEP 6B: Full Cut-Off Import (~773 members, CBU, Savings, Active Loans, Cash/Bank as of Cut-Off Date)
  → STEP 6C: Opening Balance Lock Gate (TB == 0 AND all Subledger-to-GL Parity Checks PASS)
  → LIVE OPERATIONS UNLOCKED
```

---

## 4. Security, Privacy (RA 10173) & Backup Operations

- **Authentication:** Local username + Argon2id/PBKDF2 password hash, HTTP-only secure session cookies (or LAN HTTPS / trusted LAN profile), configurable idle timeout, account lockout on brute force, mandatory password rotation on initial admin seed.
- **PII Protection:** Member sensitive attributes (`birthdate`, `address`, `contact_number`, `email`, `emergency_contact`, `spouse_next_of_kin`, `ncfrs_number`, `farm_location`) are permission-scoped and logged on bulk view/export in `audit.pii_access_log`.
- **Backups:** Built-in Windows Service scheduled worker runs compressed `pg_dump`, encrypts with AES-256-GCM (operator-managed key stored outside DB/Git), writes to configured local directory + optional removable USB path + optional offsite cloud sync when online, verifies backup checksum, and logs every backup/restore drill to `AuditPrivacy`.
