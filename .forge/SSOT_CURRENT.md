# Current Project SSOT

- **LAST UPDATED:** 2026-12-24T17:58:00+08:00
- **UPDATED UNDER AUTHORITY:** Engineer Kirch Ivan Balite — `NEST-2` Merged to `main` (`78b534b372b40b7f932637b6e68a4490d338376d`) + Master Plan & Full Sequenced Build Handoff (`W-001`) Authorized (2026-12-24)

## Current authority

- **ACCEPTED BRANCH:** `main`
- **ACCEPTED SHA:** `78b534b372b40b7f932637b6e68a4490d338376d`
- **ACTIVE CANDIDATE BRANCH:** `forge/plan-and-full-handoff` (committing `.forge/ENGINEERING_PLAN.md` + `001-dicopro-v1-full-build.md`)
- **CURRENT PHASE:** Pre-Implementation Governed Master Plan → Ready to Launch Code Writer `W-001` (`V1`–`V10` Sequenced Build)

## System purpose

**DiCoPro MPC — Digital Cooperative Management System** is a standalone, per-building / per-cooperative installable LAN management system replacing fragile Excel workbooks for Philippine agricultural multi-purpose cooperatives (starting with DiCoPro MPC in Dimiao, Bohol — ~773 existing members, 1,200-member capacity). It unifies Membership & NCFRS/Agri profiling, CBU & Savings ledgers, Credit/Lending, Commercial Trading & Patronage, Treasury, Double-Entry Accounting (CDA MC 2022-24), Printable Documents, and Data Privacy controls behind a guided onboarding flow and a tiered Branch-Head configurable business-logic dashboard.

## Architecture

- **Topology:** Standalone local office server installed per cooperative/branch building on office LAN (browser-accessible by multiple staff concurrently, zero internet dependency during operations, automated encrypted local + USB + optional cloud backups). See [ADR-0001](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md).
- **Pattern:** Modular Monolith — single deployable ASP.NET Core host + single ACID PostgreSQL database partitioned into 10 strictly bounded modules (`PlatformTenancy`, `PolicyRules`, `Membership`, `CapitalDeposits`, `Lending`, `CommercialPatronage`, `Treasury`, `AccountingGl`, `AuditPrivacy`, `Documents`). See [.forge/ARCHITECTURE.md](ARCHITECTURE.md) and [ADR-0002](decisions/ADR-0002-modular-monolith-tech-stack.md).

## Frontend

- **Target:** React + TypeScript SPA (`web/`) served statically by `DiCoPro.Host` on the same LAN origin.
- **Current State:** `NOT_IMPLEMENTED` (to be scaffolded in `W-001`).
- **Key Surfaces:** Guided Onboarding & Cut-Off Migration Wizard, Role-Scoped Operational Shell (Member 360°, CBU/Savings, Lending & Manual Penalty Review Queue, Trading/AR, Cash/Bank, GL/Trial Balance), and Tiered Branch-Head Policy Configuration Dashboard with Dry-Run Simulator.

## Backend

- **Target:** ASP.NET Core (.NET C#) modular monolith with native 128-bit `decimal` financial arithmetic, deterministic server-side A4/Half-Letter PDF generation, and Windows Service hosting + scheduled encrypted `pg_dump` backups.
- **Current State:** `NOT_IMPLEMENTED` (to be scaffolded in `W-001`).

## Data

- **Target:** PostgreSQL (ACID relational store, `NUMERIC(14,2)` monetary columns, explicit `DateOnly` `business_date` in `Asia/Manila` separate from UTC `DateTimeOffset` audit stamps, per-module schema isolation, append-only financial ledgers).
- **Current State:** `NOT_IMPLEMENTED` (Docker Compose dev Postgres + migration harness to be scaffolded in `W-001`).
- **Onboarding COA Default:** CDA MC 2022-24 (5-digit) preset + optional extended legacy 4-digit (`1010–6090`) preset with `legacy_account_code` mapping.

## Authentication and authorization

- Local staff authentication (offline-capable, Argon2id/PBKDF2 hashing, idle session timeout, zero cloud auth dependency).
- Role-based access control + maker-checker segregation (`Cashier`, `SalesClerk`, `LoanOfficer`, `Bookkeeper`, `BranchHead`, `AuditOversight`, `SystemAdmin`).
- Tiered Branch-Head policy authority (operational config direct; financial policies require Effective Date + Board Resolution Ref + Bookkeeper/Oversight second approval, with audited onboarding-only small-branch override). See [ADR-0003](decisions/ADR-0003-tiered-branch-head-policy-governance.md).
- RA 10173 Data Privacy Act PII masking and append-only access/export audit logging.

## Infrastructure and deployment

- **Production Target:** Windows-first native service installer + local PostgreSQL service on the office server PC/mini-PC, accessible over office LAN browsers; automated encrypted `pg_dump` backups to local disk, removable USB, and optional cloud sync when connectivity exists.
- **Development Target:** Local .NET SDK + Node.js + Docker Compose PostgreSQL (Linux/Windows compatible).
- **Current Deployment State:** `NONE`.

## External integrations

- **Runtime Mandatory:** `NONE` (strictly offline-capable LAN core).
- **Optional / Post-Core:** Cloud backup storage sync target (S3-compatible / encrypted offsite folder) when rural internet is available — `NOT_IMPLEMENTED`.

## Accepted capabilities

- Discovery workbook audit completed (`CODE_INSPECTED` + Python decimal verification against `docs/source/dicopro-mpc-v2-workbook-export.csv`).
- All 12 core architectural & product decisions locked by Engineer Kirch Ivan Balite (2026-12-24).
- Zero application runtime capabilities built or accepted yet.

## Known limitations

- No production code, database migrations, frontend shell, or automated tests exist yet.
- Real cooperative member roster (~773 rows) and active loan contracts have not been inspected (workbook contains fictional `SAMPLE-001..005` rows only); real legacy cut-off formatting must be validated with the Hybrid Migration Wizard's 10–20 member pilot gate before live rollout.
- Parked for v2 / Phase 2 (explicitly excluded from v1): multi-tenant SaaS, live multi-branch sync, perpetual warehouse inventory & COGS (`5010`), automated Year-End Net Surplus / ISC Dividend & Patronage Refund payout engine, and ESC/POS thermal receipt printers.

## Known risks

- **HIGH — Financial & Accounting Correctness:** Workbook export exhibited 8 systemic calculation/reconciliation defects (Net Proceeds overstating cash by uncollected interest across all 5 loans; 4% principal schedule shortfall; restructure interest-base bug; column shift hiding 66% of past-due arrears; Cash/Bank ignoring ₱4,500 bank transfers; OR/posting mismatch; missing partial-payment AR balance; unposted CBU/Savings under a "zero" TB diff). Mitigated by mandatory invariants in [ADR-0004](decisions/ADR-0004-accounting-lending-and-commercial-invariants.md) and disposable PostgreSQL ledger tests.
- **HIGH — Rural Power/Hardware Failure:** Standalone local office server faces sudden power loss and disk failure risks. Mitigated by PostgreSQL WAL durability, automated encrypted `pg_dump` + USB/offsite backup rotation, and documented restore drills.
- **HIGH — PII / RA 10173 Exposure:** Cooperative directory contains sensitive member & farm data. Mitigated by local RBAC, field masking, encrypted backups, and audit logs.
- **MEDIUM — Small-Branch Staffing Constraints:** Some offices may have overlapping staff roles; mitigated by explicit onboarding-only audited small-branch override rather than weakening core maker-checker defaults.

## Open work

1. **Immediate Gate:** Promote `forge/plan-and-full-handoff` into `main` so `.forge/ENGINEERING_PLAN.md` and `.forge/handoffs/001-dicopro-v1-full-build.md` are available to `W-001` at exact starting `main` SHA.
2. **Full v1 Sequenced Build (`W-001`, PLANNED on `feat/dicopro-core-system`):** Execute Verticals `V1` through `V10` per [.forge/ENGINEERING_PLAN.md](ENGINEERING_PLAN.md) with one build-and-test-verified commit per vertical, then return to Maintainer for independent frozen-SHA review (`RISK-4`) and Technical Authority acceptance.

## Closed decisions

- [ADR-0001: Standalone Per-Building LAN Deployment, Packaging & Backup](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md) (`ACCEPTED` — D1, D2, D12)
- [ADR-0002: Modular Monolith Tech Stack & Printable Document Strategy](decisions/ADR-0002-modular-monolith-tech-stack.md) (`ACCEPTED` — D3, D10)
- [ADR-0003: Tiered Branch-Head Policy Governance & Hybrid Cut-Off Migration](decisions/ADR-0003-tiered-branch-head-policy-governance.md) (`ACCEPTED` — D4, D11)
- [ADR-0004: Accounting, Lending, Commercial Patronage & MIGS Invariants](decisions/ADR-0004-accounting-lending-and-commercial-invariants.md) (`ACCEPTED` — D5, D6, D7, D8, D9)

## Current evidence

- `CODE_INSPECTED`: `AGENTS.md`, `docs/discovery/WORKBOOK_DIGEST.md`, `docs/architecture/INITIAL_BRAINSTORM_BRIEF.md`, `docs/source/dicopro-mpc-v2-workbook-export.csv` (verified with read-only Python decimal arithmetic audit, exit `0`, at `main@6d96fdb1e176ee73b6581fa4d536295cb7e3e070`).
- `NOT_RUN`: Build, unit/integration tests, browser QA, and installer verification (no application code exists yet).
