<div align="center">

<br />

<h1>DIMIAO-COOP-OFFICE.core-kirion</h1>

<h3>Sovereign Offline-First Cooperative Core-Banking &amp; Double-Entry Accounting Engine</h3>

<p>
  <strong>Zero-Cloud · Zero-Variance · ACID PostgreSQL 16 · Modular Monolith</strong><br />
  Engineered for Philippine Agricultural Multi-Purpose Cooperatives — starting with <strong>DiCoPro MPC (Dimiao, Bohol)</strong>
</p>

<br />

<!-- Core Runtime & Stack Badges -->
<p>
  <img src="https://img.shields.io/badge/.NET_10-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 10" />
  <img src="https://img.shields.io/badge/C%23_128--bit_Decimal-239120?style=for-the-badge&logo=sharp&logoColor=white" alt="C# 128-bit Decimal" />
  <img src="https://img.shields.io/badge/PostgreSQL_16-4169E1?style=for-the-badge&logo=postgresql&logoColor=white" alt="PostgreSQL 16" />
  <img src="https://img.shields.io/badge/React_19-20232A?style=for-the-badge&logo=react&logoColor=61DAFB" alt="React 19" />
  <img src="https://img.shields.io/badge/TypeScript-3178C6?style=for-the-badge&logo=typescript&logoColor=white" alt="TypeScript" />
  <img src="https://img.shields.io/badge/Tailwind_CSS-0F172A?style=for-the-badge&logo=tailwindcss&logoColor=38BDF8" alt="Tailwind CSS" />
  <img src="https://img.shields.io/badge/QuestPDF-1E3A5F?style=for-the-badge&logo=adobeacrobatreader&logoColor=white" alt="QuestPDF" />
</p>

<!-- Architecture, Regulatory & Security Badges -->
<p>
  <img src="https://img.shields.io/badge/Architecture-10--Module_Modular_Monolith-1E3A5F?style=flat-square" alt="10-Module Modular Monolith" />
  <img src="https://img.shields.io/badge/Projects-25_Assemblies-1E3A5F?style=flat-square" alt="25 Assemblies" />
  <img src="https://img.shields.io/badge/Subledger_Parity-8%2F8_Reconciled_(%E2%82%B10.00)-047857?style=flat-square" alt="8/8 Subledger Parity" />
  <img src="https://img.shields.io/badge/Verified_Tests-49%2F49_PG16_%2B_Arch_%2B_Unit-047857?style=flat-square" alt="49/49 Tests" />
  <img src="https://img.shields.io/badge/CDA_MC_2022--24-5--Digit_COA_%2B_CAPR-B45309?style=flat-square" alt="CDA MC 2022-24" />
  <img src="https://img.shields.io/badge/Compliance-RA_9520_%7C_RA_10173_%7C_RA_3765-B45309?style=flat-square" alt="RA 9520 RA 10173 RA 3765" />
  <img src="https://img.shields.io/badge/Auth-PBKDF2--SHA512_%2B_Offline_TOTP_MFA-7C2D12?style=flat-square" alt="PBKDF2-SHA512 + Offline TOTP MFA" />
  <img src="https://img.shields.io/badge/Backups-AES--256--GCM_%2B_Restore_Drill-7C2D12?style=flat-square" alt="AES-256-GCM Backups" />
  <img src="https://img.shields.io/badge/Governance-KIRION_Forge_NEST--2-111827?style=flat-square" alt="KIRION Forge NEST-2" />
</p>

<br />

> **Built to retire fragile cooperative spreadsheets permanently.**
> Replaces silent rounding drift, unposted ledgers, and copy-paste risk with deterministic 128-bit decimal accounting, PostgreSQL-enforced append-only immutability, offline cryptographic security, and continuous **₱0.00** subledger-to-GL parity across every peso in the office.

</div>

---

## Executive Proof Matrix

| Pillar | Engineering Guarantee | Verification Pedigree |
|---|---|---|
| **Financial Precision** | `128-bit decimal` / PostgreSQL `NUMERIC(14,2)` exclusively — zero `float`/`double` types anywhere in financial modules (enforced by automated Architecture Tests). | **8/8 Subledger-to-GL Parity (`₱0.00` variance)** continuously enforced across Cash/Bank vaults, CBU, Savings, Loans Receivable, and Commercial Trade AR. |
| **Philippine Regulatory Core** | **RA 9520** (CBU cash withdrawal protection + Debt Offset), **CDA MC 2022-24** (5-digit COA, Statement of Financial Condition, Statement of Operations, 5 CAPR CSV exports), **RA 3765** (Loan Disclosure Statements), **RA 10173** (8-field default PII masking + password-confirmed reveal). | Deterministic A4/Half-Letter **QuestPDF** documents byte-verified with `UglyToad.PdfPig` + physical **BIR OR/SI/CV/PN** serial deduplication & permanent `VOIDED` burning. |
| **Zero-Cloud Security** | Single-origin LAN Windows Service (zero internet dependency). Fail-closed `HttpOnly` cookie sessions, Same-Origin CSRF, **100% offline Google Authenticator RFC 6238 TOTP MFA** (scannable local QR + 8 single-use recovery codes), DB-level `REVOKE UPDATE, DELETE, TRUNCATE` on ledgers & audit logs. | **AES-256-GCM** encrypted `pg_dump` backups with SHA-256 digests and automated disposable PostgreSQL 16 restore drills. |
| **Verification Discipline** | `25` `.NET 10` assemblies · `10` logical PostgreSQL 16 schemas · strict `*.Contracts`-only cross-module boundaries (`0` cross-schema SQL leaks). | **49/49 passing tests** (`6` Arch + `9` Unit + `34` native PG16 Integration) · Dual independent `RISK-4` frozen-SHA reviews **`PASS`** · Full **5-Role Cooperative Business Day Live Browser Simulation** **`PASS`**. |

---

## System Architecture Topology

```mermaid
flowchart TB
    subgraph LAN["Office Local Area Network (Zero Internet Required)"]
        BH["Branch Head"]
        BK["Bookkeeper"]
        LO["Loan Officer"]
        CA["Cashier"]
        SC["Sales Clerk"]
        AU["Audit Oversight"]
    end

    subgraph HOST["DiCoPro.Host · ASP.NET Core (.NET 10 Windows Service · Single Origin)"]
        SPA["React 19 + TypeScript SPA<br/>Role-Aware Workspace · Offline QR MFA"]
        MW["Fail-Closed Auth · Same-Origin CSRF<br/>Atomic Idempotency-Key Middleware"]
        OPS["Host Orchestrators<br/>Cut-Off Migrator · CBU Debt Offset · CAPR Exports · AES-256-GCM Backups"]
    end

    subgraph MODULES["10 Bounded Modules (Strictly Isolated via *.Contracts)"]
        M1["PlatformTenancy<br/>Auth · RBAC · TOTP MFA · Onboarding"]
        M2["PolicyRules<br/>Versioned Tier-1/2 · Dry-Run Simulator"]
        M3["Membership<br/>Member 360° · NCFRS · MIGS · RA 10173"]
        M4["CapitalDeposits<br/>CBU · Savings · RA 9520 Locks"]
        M5["Lending<br/>Flat/Diminishing · Servicing · Restructure"]
        M6["CommercialPatronage<br/>Agri Trading · Trade AR · Patronage"]
        M7["Treasury<br/>Vaults/Banks · Cash Count · Bank Recon"]
        M8["AccountingGl<br/>Double-Entry GL · Period Locks · CDA Reports"]
        M9["Documents<br/>QuestPDF Docs · BIR Serial Registry"]
        M10["AuditPrivacy<br/>Append-Only Audit & PII Access Logs"]
    end

    subgraph PG["PostgreSQL 16 (Loopback 127.0.0.1 Only · ACID)"]
        DB[("10 Logical Schemas · Least-Privilege dicopro_app<br/>REVOKE UPDATE/DELETE/TRUNCATE on Ledgers & Audit<br/>GL Immutability Triggers · SELECT ... FOR UPDATE Locks")]
    end

    LAN -->|HTTP LAN| SPA
    SPA -->|Same-Origin Cookies| MW
    MW --> OPS
    MW --> MODULES
    OPS --> MODULES
    MODULES --> DB
```

---

## Why This Exists — Eliminating Cooperative Spreadsheet Risk

Every invariant in `DIMIAO-COOP-OFFICE.core-kirion` directly closes real accounting and operational failure modes discovered in live Philippine agricultural cooperative workbooks:

| Legacy Spreadsheet Failure Mode | `DIMIAO-COOP-OFFICE.core-kirion` Hard Guarantee |
|---|---|
| **Net Proceeds interest overstatement** (interest accidentally deducted upfront from cash release) | Atomic `Net Proceeds = Principal − Service Charge − CBU/Savings Retention` with automatic subledger crediting and **frozen contract snapshots** per loan. |
| **4% amortization principal shortfall** from naive monthly rounding | Exact `128-bit decimal` Flat Add-On & Diminishing Annuity schedules with **final-installment centavo residual absorption** (`SUM(principal_due) == Principal` to the exact centavo). |
| **Hidden bank transfers breaking Cash vs. Trial Balance** (`TB Diff == 0` while Cash/Bank disagrees) | Concrete `treasury.cash_bank_accounts` bound 1:1 to GL accounts with **8/8 continuous Subledger-to-GL Parity** + point-in-time Bank Reconciliation & Daily Physical Cash Count. |
| **Silent retroactive policy edits** mutating active borrower contracts | **Versioned, effective-dated Tier-1/Tier-2 Policy Engine** with `₱10,000` Dry-Run Simulator, mandatory `Board Resolution Ref`, dual sign-off, and immutable rollback. |
| **Silent auto-posted penalties** causing borrower disputes | Derived **Past-Due Monitor** feeding a **Manual Penalty Review Queue** — every overdue penalty is explicitly approved or dual-control waived before posting. |
| **Uncontrolled edits, deletions, or BIR OR/CV reuse** | **Append-only PostgreSQL ledgers**, **dual-control coordinated reversals** across all 4 operational modules, and a **BIR OR/SI/CV/PN Serial Registry** that permanently burns `VOIDED` serials. |
| **Unprotected member personal data** visible to everyone on shared office PCs | **RA 10173** 8-field default PII masking (full names readable on common view; birthdate/contact/address/NCFRS/farm/emergency masked) + **password-confirmed step-up reveal** logged immutably for all staff roles. |
| **Manual cut-over errors on ~773 existing members** | **Progressive 6-Step Guided Setup Wizard** with downloadable 25-column CSV templates, RFC-4180 Dry-Run Validator, mandatory **10–20 Member Pilot Sign-Off**, and dual-controlled **Opening Balance Lock**. |

---

## Cooperative RBAC & Maker-Checker Matrix (7 Roles)

| Role | Primary Office Responsibility | Maker-Checker & Privacy Boundary |
|---|---|---|
| **Branch Head** | Second-approver authority across Tier-2 policies, loan approvals, withdrawals, high-value disbursements, fiscal period locks, opening balance lock, staff management, and encrypted backups. | Cannot self-approve own drafts; cannot create/escalate/modify `SystemAdmin` accounts. |
| **System Admin** | Technical administration, staff lifecycle recovery (`unlock`, `reset-password`, non-self `reset-mfa`), backups, and office setup. | Last-active-admin row-locked (`FOR UPDATE`) to prevent accidental lockout. |
| **Bookkeeper** | Chart of Accounts, manual Draft JVs, loan releases, non-control expense disbursements, Daily Cash Count verification, Bank Reconciliation, Fiscal Period close requests, CDA Statements & CAPR exports. | Prepares cut-off balances and Tier-2 policy drafts; requires second sign-off for posting/locks. |
| **Loan Officer** | Member onboarding & profiling, loan origination, co-makers/collateral, early payoff quotes, restructure proposals, and RA 3765 Loan Disclosure PDFs. | Cannot self-approve or disburse loans. |
| **Cashier** | Counter cash receipts, CBU/Savings deposits, loan repayments, Payment Slip PDFs, and Daily Physical Cash Count submission. | Strictly scoped counter view (zero `403` dead-ends; Bank Recon & aging CSV hidden). |
| **Sales Clerk** | Commercial trading invoices (`Coco Peat`, `Coco Coir`, `Bukid Rice`, `Trucking Services`), partial-payment Trade AR creation, and AR collection. | Financial CBU/Savings/Loan balances display `Restricted` on Member 360°; catalog pricing read-only. |
| **Audit Oversight** | Full read-only inspection of General Ledger, Trial Balance, CDA Statements, Operational Audit Trail, RA 10173 PII Access Logs, CAPR CSVs, and Backup Restore Drills. | Zero operational write authority; independent compliance oversight. |

> **Universal RA 10173 Step-Up Rule:** Every active authenticated staff role can read full member names on the common view and uncover masked personal/agricultural fields only by **re-entering their own login password + documented business reason**, recorded immutably in `audit.pii_access_logs`.

---

## Progressive 6-Step Guided Office Onboarding & Cut-Off Protocol

```mermaid
flowchart LR
    S0["Step 0<br/>Bootstrap Admin"] --> S1["Step 1<br/>Office & CDA Profile"]
    S1 --> S2["Step 2<br/>Module Activation"]
    S2 --> S3["Step 3<br/>Policy Baseline"]
    S3 --> S4["Step 4<br/>CDA COA & Vaults"]
    S4 --> S5["Step 5<br/>Staff & Roles"]
    S5 --> S6A["6A. Pilot Batch<br/>(10–20 CSV)"]
    S6A --> S6B["6B. Parity Check<br/>& Pilot Sign-Off"]
    S6B --> S6C["6C. Full Cut-Off<br/>Remaining CSV"]
    S6C --> S6D["6D. Opening Lock<br/>(Board Res + ₱0.00)"]
    S6D --> LIVE(("LIVE<br/>OPERATIONS"))
```

Every step renders one screen at a time with an inline **Setup Guide**, live readiness badges, and paired **Download Template (.csv) → Fill in Excel → Upload Filled CSV** cards so office staff can migrate from spreadsheets safely without guesswork.

---

## Module Capability Deep-Dive

<details>
<summary><strong>1. Membership, Member 360°, NCFRS &amp; Governance</strong></summary>

- Permanent Member IDs (`DCP-0001` format, configurable prefix/padding, automatic `member_code_seq` advancement past CSV-imported codes).
- Full 25-column workbook demographics, **RSBSA/NCFRS** registration, coconut/rice farmer flags, farm hectares & location, emergency contact, and spouse/next-of-kin.
- Server-side paginated search (`X-Total-Count`) + reusable `MemberAutocomplete` built for 800–1,200+ members.
- Member 360° slide-over drawer with live CBU, Savings, Active Loans, Commercial Patronage, server-authoritative **MIGS Good-Standing Advisory**, Seminars & Trainings, General Assembly / Cooperative Activities, Member Edit modal, and in-place **Member SOA PDF**.

</details>

<details>
<summary><strong>2. Share Capital (CBU), Savings &amp; RA 9520 Debt Offset</strong></summary>

- Append-only capital/deposit ledgers with row-level `SELECT ... FOR UPDATE` overdraft locking and maker-checker withdrawal approval queues.
- **RA 9520 CBU Protection:** Blocks cash withdrawal of Share Capital for active members or members with open loans/Trade AR; supports controlled **CBU Debt Offset** (`POST /api/v1/capital/debt-offset`) allocating `Penalty → Due Interest → Principal` with balanced GL entries.
- Configurable `SavingsRetentionHoldMode` (`ALLOW_WITHDRAWAL` vs. `HOLD_UNTIL_LOAN_PAID_OFF`) and Board-authorized adjustments protected against custom Treasury bank GL accounts.

</details>

<details>
<summary><strong>3. Credit, Lending, Servicing &amp; Early Full Payoff</strong></summary>

- Dynamic policy-driven Loan Products (`REGULAR_LOAN`, `DIMINISHING_LOAN`, or custom Board-approved products), `PN` physical serial registration, co-makers/collateral, and full workflow states (`APPLIED` → `APPROVED` → `ACTIVE` / `PAST_DUE` / `RESTRUCTURED` / `UNDER_COLLECTION` / `WRITTEN_OFF` / `PAID_OFF` / `REJECTED`).
- Chronological installment waterfall (`Penalty → Interest → Principal`), **Manual Penalty Review Queue** with grace-period & per-period deduplication, and **Immutable Loan Restructuring** (`CASH_FIRST_ONLY` / `DUAL_WAIVER` / `CAPITALIZE` arrears modes).
- **Early Full Payoff Calculator & Settlement** with `PRORATED_UNEARNED_REBATE` and persisted `interest_rebated` column enabling lossless dual-control payment reversal.

</details>

<details>
<summary><strong>4. Commercial Trading, Trade AR &amp; Annual Patronage</strong></summary>

- Configurable catalog (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, plus custom products/services with per-item `allowPriceOverride`).
- Member or walk-in billing, partial-payment **Trade AR** tracking with configurable `MaxMemberTradeArLimit`, inline AR settlement collection, dual-control invoice voiding (burning `VOIDED` BIR OR/SI serials), and fiscal-year **Annual Member Patronage Summaries** (excluding opening cut-off AR).

</details>

<details>
<summary><strong>5. Cash, Treasury, General Ledger, Period Locks &amp; CDA Reports</strong></summary>

- Custom COA creation + **CDA MC 2022-24 (5-digit)** & Legacy COA presets; custom Cash/Bank account CRUD strictly restricted to zero-balance cash/bank GL accounts.
- Non-control operating expense disbursements (Utilities, Salaries, Office Supplies, etc.), **High-Value Disbursement Approval Queue**, Inter-Account Bank Transfers, **Daily Physical Cash Count** (with maker-checker verification), and point-in-time **Bank Reconciliation**.
- Manual Draft JV staging + **Draft Line Inspector**, **Monthly/Annual Fiscal Period Locking** (`422 ACCOUNTING_PERIOD_CLOSED` on backdated entries), **Date-Filtered Trial Balance**, **CDA Statement of Financial Condition** (`Assets == Liabilities + Equity + Net Surplus`), **CDA Statement of Operations**, and **GL Account Ledger Card**.

</details>

<details>
<summary><strong>6. Official QuestPDF Documents, CAPR CSV Exports &amp; Encrypted Backups</strong></summary>

- **5 DB-Bound QuestPDF Documents** (downloaded in-place with zero blank popup tabs, RA 10173 footer watermarks, SHA-256 registry):
  1. Itemized Payment Slip (`Principal / Interest / Penalty + Remaining Balance`)
  2. Cash Voucher
  3. **RA 3765 Loan Disclosure Statement & Amortization Schedule** (`PN Ref`, co-makers, signature blocks)
  4. Enriched **Member Statement of Account (SOA)** (active loans, recent ledger, overdue arrears)
  5. **Trial Balance PDF**
- **5 Role-Gated, RA 10173-Audited CAPR CSV Exports** (with formula-injection neutralization): Members Registry, CBU & Savings Balances, Loans Aging & Portfolio, Annual Member Patronage, and Date-Filtered Trial Balance.
- **AES-256-GCM Encrypted Backups:** Scheduled & on-demand local/USB `.dcbackup` archives with SHA-256 checksums and automated disposable PostgreSQL 16 restore-drill verification.

</details>

---

## Quick Local Development Run

### Prerequisites
- **`.NET 10 SDK`** (`dotnet --info`)
- **`Node.js 20+`** & `npm`
- **PostgreSQL 16** (local service, isolated `postgres.exe` cluster, or `docker compose up -d postgres`)

### 1. Configure `.env` (Never Commit `.env` to Git)
Copy `.env.example` to `.env` and generate a cryptographic 32-byte AES-256-GCM backup key in PowerShell:

```powershell
[Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
```

### 2. Build, Seed & Launch (`Development` Only)
`ops/dev-cli.ps1` is strictly gated to `ASPNETCORE_ENVIRONMENT=Development` and loopback PostgreSQL hosts:

```powershell
# Build frontend into src/DiCoPro.Host/wwwroot and compile the 25-project .NET 10 solution
npm --prefix web install
npm --prefix web run build
dotnet build DiCoPro.sln

# Option A: Start completely blank for First-Time Progressive Bootstrap Testing
.\ops\dev-cli.ps1 reset -ConfirmReset

# Option B: Seed 30 live members, 7 active loans, CDA COA, Cash/Bank vaults & LIVE_OPERATIONS
.\ops\dev-cli.ps1 seed-live -Members 30

# Inspect live database & 8/8 subledger parity
.\ops\dev-cli.ps1 status

# Launch local LAN server at http://127.0.0.1:5080
dotnet run --project src/DiCoPro.Host --no-build --no-launch-profile
```

**Optional Dev-Seeded Accounts (`DevPassword123!`):** `branchhead` · `bookkeeper` · `loanofficer` · `cashier` · `salesclerk`

---

## Production Office Server Deployment (Dedicated USB Installer → Windows Service)

Each cooperative office runs one self-contained standalone installation on a dedicated office Windows PC connected to the office LAN (**zero internet required**), cleanly split into read-only binaries (`C:\Program Files\DiCoProMPC\`) and NTFS-hardened runtime config & backups (`C:\ProgramData\DiCoProMPC\`).

### Option A — Dedicated Technician USB Installer Kit (Recommended for On-Site Installs)
1. **Build the Offline USB Kit (on your dev machine):**
   ```powershell
   .\ops\usb-installer\Build-UsbKit.ps1
   # Or write directly onto your technician USB stick:
   .\ops\usb-installer\Build-UsbKit.ps1 -OutputDir "E:\DiCoProMPC-Installer"
   ```
   *(Optional: drop `postgresql-16.x-windows-x64.exe` inside `prerequisites\` on the USB stick for 100% zero-internet installation on fresh PCs.)*
2. **Install On-Site (Client Office PC):**
   - Plug in the dedicated USB stick and double-click **`Install-DiCoPro.bat`** (auto-elevates UAC).
   - The guided installer verifies `SHA256SUMS.txt`, launches PostgreSQL 16 setup if needed, provisions least-privilege `dicopro_app` & `dicopro_mpc` (upgrade-safe — never drops existing data), mirrors self-contained binaries to `C:\Program Files\DiCoProMPC\`, generates a fresh 32-byte AES-256-GCM key & NTFS-locked `C:\ProgramData\DiCoProMPC\.env` (plus `VAULT-RECOVERY-SHEET.txt`), registers the `DiCoProMPC` Windows Service + Private-LAN Firewall rule + Desktop shortcut, verifies `/api/v1/health`, and opens the browser straight to **First-Time Admin Bootstrap**.
3. **Prove Disaster Recovery Before Handover:**
   - Print & seal `C:\ProgramData\DiCoProMPC\VAULT-RECOVERY-SHEET.txt` inside the cooperative vault, delete the plaintext `.txt`, run one encrypted backup in the app, and double-click **`Verify-Backup-Drill.bat`** on the USB stick.

### Option B — Manual Windows Service Deployment
```powershell
npm --prefix web ci
npm --prefix web run build
dotnet publish src/DiCoPro.Host/DiCoPro.Host.csproj -c Release -r win-x64 --self-contained true -o "C:\Program Files\DiCoProMPC"
.\ops\windows-service\install-service.ps1 -InstallDir "C:\Program Files\DiCoProMPC" -DataDir "C:\ProgramData\DiCoProMPC" -LanPort 5080
.\ops\windows-service\backup-restore-drill.ps1
```

---

## Verification & Automated Test Suite

```powershell
# Frontend static quality & production bundle
npm --prefix web run lint
npm --prefix web run typecheck
npm --prefix web run build

# Full clean .NET 10 build + 49-test suite (6 Architecture + 9 Unit + 34 native PostgreSQL 16 Integration)
dotnet build DiCoPro.sln --no-incremental -v minimal
dotnet test DiCoPro.sln --no-build --verbosity normal
```

---

## KIRION Forge Governance & Architectural Decision Trail

- [AGENTS.md](AGENTS.md) — Repository invariants, module boundaries, and non-negotiable financial/security rules
- [.forge/ARCHITECTURE.md](.forge/ARCHITECTURE.md) — 10-module Modular Monolith backend blueprint
- [.forge/FRONTEND_ARCHITECTURE.md](.forge/FRONTEND_ARCHITECTURE.md) — Frontend architecture, design system, RBAC matrix, and user flows
- [.forge/ENGINEERING_PLAN.md](.forge/ENGINEERING_PLAN.md) — Systems design, relational schema blueprint, and verification strategy
- **Accepted Architecture Decision Records:**
  - [ADR-0001](.forge/decisions/ADR-0001-standalone-lan-deployment-and-packaging.md) — Standalone LAN Deployment & Windows Service Packaging
  - [ADR-0002](.forge/decisions/ADR-0002-modular-monolith-tech-stack.md) — `.NET 10` Modular Monolith + PostgreSQL 16 + React/TS Stack
  - [ADR-0003](.forge/decisions/ADR-0003-tiered-branch-head-policy-governance.md) — Tiered Branch-Head Policy Governance & Contract Snapshots
  - [ADR-0004](.forge/decisions/ADR-0004-accounting-lending-and-commercial-invariants.md) — Accounting, Lending & Commercial Domain Invariants
  - [ADR-0005](.forge/decisions/ADR-0005-pre-production-completeness-and-step-up-privacy.md) — Pre-Production Completeness, Progressive Onboarding & Password-Confirmed Privacy
- **Formal Acceptance Reports:**
  - [v1 Core Cooperative System](.forge/evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md)
  - [v1 Cooperative Office UX Overhaul](.forge/evidence/acceptance/ACCEPTANCE_REPORT_v1_ux.md)
  - [v1 Pre-Production Completeness & 5-Role Business Day Simulation](.forge/evidence/acceptance/ACCEPTANCE_REPORT_v1_preprod.md)

---

<div align="center">
  <sub>Built under <strong>KIRION Forge (<code>NEST-2</code>)</strong> · Technical Authority: <strong>Engineer Kirch Ivan Balite</strong> · Dimiao, Bohol, Philippines</sub>
</div>
