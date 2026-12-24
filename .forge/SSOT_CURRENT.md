# Current Project SSOT

- **LAST UPDATED:** 2026-12-25T04:18:00+08:00
- **UPDATED UNDER AUTHORITY:** Engineer Kirch Ivan Balite — Explicit Promotion of Independently Verified Cooperative Office UX Overhaul (`feat/cooperative-ux-overhaul@6a50e20303d4a3826b6eb001e913b0c5ee1c8357`) into `main@774c3caf3218fff18d0b536607862bdadcb9a6f7` + Durable Delivery Documentation

## Current authority

- **ACCEPTED BRANCH:** `main`
- **ACCEPTED SHA:** `774c3caf3218fff18d0b536607862bdadcb9a6f7` (code merge SHA; followed by post-merge acceptance memory & `README.md` commit on `main`)
- **CURRENT PHASE:** **DiCoPro MPC v1 Complete & Verified on `main`** → Ready for Office Pilot Rehearsal, Windows Service Packaging & Optional Private Git Remote Backup

## System purpose

**DiCoPro MPC — Digital Cooperative Management System** is a standalone, per-building / per-cooperative installable LAN web management system replacing fragile Excel workbooks for Philippine agricultural multi-purpose cooperatives (starting with DiCoPro MPC in Dimiao, Bohol — ~773 existing members, 1,200-member capacity).

## Architecture

- **Backend:** 25-project `.NET 10` Modular Monolith (`DiCoPro.Host` + `DiCoPro.BuildingBlocks` + 10 bounded `*.Contracts` / implementation modules) on a single ACID **PostgreSQL 16** database (10 logical schemas). See [.forge/ARCHITECTURE.md](ARCHITECTURE.md), [.forge/ENGINEERING_PLAN.md](ENGINEERING_PLAN.md), and [ADR-0001](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md)–[ADR-0004](decisions/ADR-0004-accounting-lending-and-commercial-invariants.md).
- **Frontend:** Role-aware Cooperative Banking & ERP Workspace (`web/src/**`: deep navy `#1E3A5F` sidebar shell, warm slate `#F7F7F5` canvas, 12 dedicated operational/governance pages, right-hand Member 360° & Loan Detail/Schedule drawers, 100% offline Google Authenticator QR code, instant Sign-In/Sign-Out, zero HTTP 403 dead-ends). See [.forge/FRONTEND_ARCHITECTURE.md](FRONTEND_ARCHITECTURE.md).

## Accepted capabilities

- **Core Cooperative System (`main@c276b6d9`):** All 10 vertical slices (`V1`–`V10`), all 8 V2 workbook defects closed and regression-tested on PostgreSQL 16, all 5 official A4/Half-Letter QuestPDF documents byte-verified with `UglyToad.PdfPig`, 773-member synthetic cut-off migration + Opening Balance Lock + real AES-256-GCM `pg_dump`/`pg_restore` drill, offline RFC 6238 TOTP MFA, and Development-gated Dev CLI. See [ACCEPTANCE_REPORT_v1_core.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md).
- **Cooperative Office UX Overhaul (`main@774c3caf`):** Complete role-aware 12-screen office workspace, 2 read-only RBAC endpoints (`GET /api/v1/platform/users`, `GET /api/v1/treasury/transactions`), offline scannable QR code MFA, instant Sign-In/Sign-Out, and multi-role live browser verification (`branchhead`, `bookkeeper`, `salesclerk`). See [ACCEPTANCE_REPORT_v1_ux.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_ux.md).
- **Operator Delivery Documentation:** Complete local dev, Windows Service installation, encrypted backup/restore drill, and testing guide in [README.md](../README.md).

## Known limitations & parked v2 scope

- **Pre-Production Office UAT Still Pending:** Target office Windows Service SCM install (`ops/windows-service/install-service.ps1`), real 10–20 DiCoPro MPC member pilot reconciliation against physical paper ledgers, and private Git remote backup (`REMOTE: NONE`).
- **Parked for v2 / Phase 2 (by design):** Multi-tenant SaaS, live multi-branch sync, perpetual warehouse inventory & COGS (`5010`), automated Year-End Net Surplus / ISC Dividend & Patronage Refund payout engine, and ESC/POS thermal receipt printer drivers.
- **Minor Post-v1 Maintenance Items:** Optional at-rest encryption of `totp_secret_base32`, two-step restructure preparer tracking, and automatic TTL expiry on orphaned `IN_PROGRESS` idempotency claims after abrupt power loss.

## Current evidence

- `TESTED` (`exit 0` on `6a50e203` -> merged `main@774c3caf`): `npm --prefix web run lint / typecheck / build` (0 warnings/0 errors), `dotnet build DiCoPro.sln --no-incremental` (0 warnings/0 errors), **36/36 xUnit tests** (6 Architecture + 9 Unit + 21 native PostgreSQL 16 Integration).
- `CODE_INSPECTED`: Independent frozen-SHA reviews **`PASS`** across both `v1 Core` (`66a9e68c`) and `v1 UX Overhaul` (`6a50e203`); Semantic Naming & Readability **`PASS`** (0 material violations).
- `RUNTIME_OBSERVED`: Live browser multi-role UAT at `http://127.0.0.1:5080` (`1280x800`) confirmed instant Sign-In/Sign-Out, pinned `Security & MFA`, zero HTTP 403 errors across `BranchHead`, `Bookkeeper`, and `SalesClerk`, and clean rendering across all 12 screens.
