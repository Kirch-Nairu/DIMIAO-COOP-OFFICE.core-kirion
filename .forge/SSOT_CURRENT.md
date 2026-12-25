# Current Project SSOT

- **LAST UPDATED:** 2026-12-26T02:05:00+08:00
- **UPDATED UNDER AUTHORITY:** Engineer Kirch Ivan Balite — Explicit Promotion of Verified Pre-Production Completeness, Progressive Onboarding UX & Password-Confirmed Privacy (`feat/pre-production-completeness@f8de8b60a0fe0d54982e869984bba5bbfe79c601`) into `main@2614a4c668313a483828a293a5748eadc5f6930c`

## Current authority

- **ACCEPTED BRANCH:** `main`
- **ACCEPTED SHA:** `2614a4c668313a483828a293a5748eadc5f6930c` (code merge SHA; followed by post-merge `.forge/` acceptance & ADR-0005 commit on `main`)
- **CURRENT PHASE:** **DiCoPro MPC v1 Pre-Production Complete & Verified on `main`** → Ready for Private Git Remote Push, Target Office Windows Service Staging, and Physical Dimiao 10–20 Member Pilot

## System purpose

**DiCoPro MPC — Digital Cooperative Management System** is a standalone, per-building / per-cooperative installable LAN web management system replacing fragile Excel workbooks for Philippine agricultural multi-purpose cooperatives (starting with DiCoPro MPC in Dimiao, Bohol — ~773 existing members, 1,200-member capacity).

## Architecture

- **Backend:** 25-project `.NET 10` Modular Monolith (`DiCoPro.Host` + `DiCoPro.BuildingBlocks` + 10 bounded `*.Contracts` / implementation modules) on a single ACID **PostgreSQL 16** database (10 logical schemas). See [.forge/ARCHITECTURE.md](ARCHITECTURE.md), [.forge/ENGINEERING_PLAN.md](ENGINEERING_PLAN.md), and [ADR-0001](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md)–[ADR-0005](decisions/ADR-0005-pre-production-completeness-and-step-up-privacy.md).
- **Frontend:** Role-aware Cooperative Banking & ERP Workspace (`web/src/**`: deep navy `#1E3A5F` sidebar shell, warm slate `#F7F7F5` canvas, progressive 6-step First-Bootstrap Guided Setup Wizard, 12 operational/governance screens, Member 360° with password-confirmed RA 10173 reveal & Loan Detail/Schedule drawers, offline QR MFA, in-place PDF downloads, zero HTTP 403 dead-ends). See [.forge/FRONTEND_ARCHITECTURE.md](FRONTEND_ARCHITECTURE.md).

## Accepted capabilities

- **Core Cooperative System (`main@c276b6d9`):** All 10 vertical slices (`V1`–`V10`), all 8 V2 workbook defects closed on PostgreSQL 16, all 5 official QuestPDF documents, 773-member cut-off migration + AES-256-GCM backup/restore drill, offline TOTP MFA, and Dev CLI. See [ACCEPTANCE_REPORT_v1_core.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md).
- **Cooperative Office UX Overhaul (`main@774c3caf`):** Complete role-aware 12-screen cooperative office workspace, offline QR MFA, instant Sign-In/Sign-Out, and operator [README.md](../README.md). See [ACCEPTANCE_REPORT_v1_ux.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_ux.md).
- **Pre-Production Completeness, Progressive Onboarding & Password-Confirmed Privacy (`main@2614a4c6`):** Staff lifecycle recovery & SystemAdmin hierarchy protection, Member editing + full seminar/activity workbook fields + post-migration `member_code_seq` auto-sync, server-side pagination + SQL dashboard summary, RA 9520 CBU withdrawal protection + CBU debt offset, full loan lifecycle + Early Payoff + lossless reversal, dual-control coordinated reversals across all 4 modules with permanent `VOIDED` BIR serial burning, non-control expense disbursements, custom COA & Cash/Bank CRUD, High-Value Disbursement queue, Fiscal Period Locks, CDA Balance Sheet & Income Statement, Daily Cash Count, point-in-time Bank Reconciliation, 25-column workbook migration, 5 audited CAPR CSV exports, progressive 6-step onboarding wizard with paired CSV cards, in-place PDF downloads, and password-confirmed RA 10173 PII reveal for all staff roles. See [ACCEPTANCE_REPORT_v1_preprod.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_preprod.md).

## Known limitations & parked v2 scope

- **Pre-Production Physical Staging Still Pending:** Configure private Git remote (`REMOTE: NONE`), run target office Windows Service install (`ops/install-service.ps1`) + backup/restore drill on the office PC, and execute the real 10–20 DiCoPro MPC member pilot reconciliation against physical paper passbooks/ledgers.
- **Parked for v2 / Phase 2 (by design):** Multi-tenant SaaS, live multi-branch sync, perpetual warehouse inventory & COGS (`5010`), automated Year-End Net Surplus / ISC Dividend & Patronage Refund payout engine, and ESC/POS thermal receipt printer drivers.

## Current evidence

- `TESTED` (`exit 0` on `f8de8b60` -> merged `main@2614a4c6`): `npm --prefix web run lint / typecheck / build` (0 warnings/0 errors), `dotnet build DiCoPro.sln --no-incremental` (0 warnings/0 errors), **49/49 xUnit tests** (6 Architecture + 9 Unit + 34 native PostgreSQL 16 Integration).
- `CODE_INSPECTED`: Dual independent `RISK-4` frozen-SHA reviews **`PASS`**; Semantic Naming & Readability **`PASS`** (0 violations).
- `RUNTIME_OBSERVED`: 4-role browser UAT + full **5-Role Cooperative Business Day Live Browser Simulation** (`branchhead`, `loanofficer`, `cashier`, `salesclerk`, `bookkeeper`) confirmed `8/8` subledgers reconciled (`₱0.00`), balanced Trial Balance (`₱383,375.00`), balanced CDA Statements (`₱371,258.34`, Net Surplus `₱708.34`), password-confirmed PII reveals in Audit Trail, in-place PDF downloads with zero white tabs, AES-256-GCM encrypted backup, and zero HTTP `403` errors.
