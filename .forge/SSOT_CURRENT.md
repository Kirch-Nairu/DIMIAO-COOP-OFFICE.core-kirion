# Current Project SSOT

- **LAST UPDATED:** 2026-12-24T23:25:00+08:00
- **UPDATED UNDER AUTHORITY:** Engineer Kirch Ivan Balite — Explicit Promotion of Independently Verified DiCoPro MPC v1 (`feat/dicopro-core-system@66a9e68c431b8926c30507668bc3d560af4fbb38`) into `main@c276b6d9547cc1e4da6c107112498372b247da90`

## Current authority

- **ACCEPTED BRANCH:** `main`
- **ACCEPTED SHA:** `c276b6d9547cc1e4da6c107112498372b247da90` (code merge SHA; governance memory commit appended cleanly on `main`)
- **CURRENT PHASE:** DiCoPro MPC v1 Core System Accepted on `main` → Live Local Browser UAT, UI/UX Polish & Pre-Deployment Office Pilot Readiness

## System purpose

**DiCoPro MPC — Digital Cooperative Management System** is a standalone, per-building / per-cooperative installable LAN web management system replacing fragile Excel workbooks for Philippine agricultural multi-purpose cooperatives (starting with DiCoPro MPC in Dimiao, Bohol — ~773 existing members, 1,200-member capacity).

## Architecture

- **Topology:** Standalone local office server installed per cooperative/branch building on office LAN (zero internet dependency during daily operations; automated AES-256-GCM encrypted `pg_dump` backups to local disk + removable USB + optional offsite sync). See [ADR-0001](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md).
- **Pattern:** Modular Monolith — single deployable ASP.NET Core host (`DiCoPro.Host`, `net10.0`) + single ACID PostgreSQL 16 database partitioned into 10 strictly bounded C# modules & 10 PostgreSQL schemas (`platform`, `policy`, `membership`, `capital`, `lending`, `commercial`, `treasury`, `accounting`, `audit`, `documents`) enforced by `DiCoPro.ArchitectureTests`. See [.forge/ARCHITECTURE.md](ARCHITECTURE.md), [.forge/ENGINEERING_PLAN.md](ENGINEERING_PLAN.md), and [ADR-0002](decisions/ADR-0002-modular-monolith-tech-stack.md).

## Frontend

- **Implemented (`web/`):** React + TypeScript (strict) + Vite + Tailwind CSS + TanStack Query SPA built statically into `src/DiCoPro.Host/wwwroot` (`94 modules`, 0 ESLint/tsc errors).
- **Surfaces:** AuthGate (Login, Offline RFC 6238 TOTP & Recovery Code challenge, Forced Password Rotation), Security/MFA management, Onboarding Setup, Branch-Head Policy Dashboard + Dry-Run Simulator, Membership + RA 10173 PII Reveal + MIGS Advisory, CBU & Savings, Lending (Origination, Payments, Past-Due Monitor, Manual Penalty Queue, Restructures), Commercial Patronage & AR + Official PDF downloads, Accounting GL & Treasury, and Hybrid Cut-Off Migration & Encrypted Backups.
- **LAN Safety:** HTTP-LAN-safe `crypto.getRandomValues` RFC 4122 v4 idempotency key generator, per-intent stable idempotency keys + disabled pending buttons, `qc.clear()` logout cache hygiene, `Asia/Manila` business date utility.

## Backend

- **Implemented (`src/`):** 25-project `.NET 10` solution (`DiCoPro.sln`, 0 warnings / 0 errors) with `DiCoPro.BuildingBlocks` (`Money`, `IBusinessClock`, `IUnitOfWork`, `SecurityContext`), 10 bounded `*.Contracts` + implementation modules, `DiCoPro.Host` (Minimal APIs `/api/v1/*`, Windows Service support, startup `.env` loader, atomic `Idempotency-Key` middleware, fail-closed auth & Same-Origin CSRF middleware, `CutOffMigrationService`, `EncryptedBackupService`, and Development-gated `DevCliCommands`).

## Data

- **Implemented:** Native PostgreSQL 16 schema migration installers across all 10 schemas, `NUMERIC(14,2)` monetary columns, `DATE` (`Asia/Manila`) vs `TIMESTAMPTZ` (UTC), DB `REVOKE UPDATE, DELETE, TRUNCATE` append-only immutability on audit/ledger/journal tables, `BEFORE INSERT OR UPDATE` balanced-journal & draft-only line triggers, partial unique index on active journal source events, and global canonical lock order (`capital -> treasury`).

## Authentication and authorization

- Local PBKDF2-SHA512 (`210_000` iterations) staff auth with constant-time dummy verification, 5-attempt 15-minute lockout (covering both password and TOTP/recovery MFA challenges), forced initial password rotation, 12h absolute + sliding HTTP-only `SameSite=Strict` cookie sessions, offline RFC 6238 Google Authenticator TOTP MFA with 8 single-use hashed recovery codes, 7 RBAC roles, tiered maker-checker governance, and RA 10173 full 8-field PII masking + `audit.pii_access_logs` + watermarked PDFs.

## Infrastructure and deployment

- **Production Packaging:** Windows Service scripts (`ops/windows-service/{install,uninstall}-service.ps1`, `backup-restore-drill.ps1`), startup `.env` loader, and scheduled fail-closed AES-256-GCM `pg_dump` backups (`DICOPRO_BACKUP_KEY_BASE64` / salted PBKDF2-SHA512).
- **Development Tooling:** `docker-compose.yml` (PG 16) + Development-only `ops/dev-cli.ps1` (`--dev-db-status`, `--dev-seed`, `--dev-stage-cutoff`, `--dev-reset` with loopback-only & `-ConfirmReset` guards).
- **Current Deployment State:** Accepted locally on `main`; target office host installation not yet executed.

## External integrations

- **Runtime Mandatory:** `NONE` (100% offline-capable LAN core, including offline Google Authenticator TOTP).

## Accepted capabilities

- Complete DiCoPro MPC v1 across all 10 vertical slices (`V1`–`V10`), all 8 V2 workbook defects closed and regression-tested on native PostgreSQL 16, all 5 official A4/Half-Letter QuestPDF documents byte-verified with `UglyToad.PdfPig`, 773-member synthetic cut-off migration + Opening Balance Lock + real `pg_dump`/`pg_restore` encrypted restore drill verified, offline RFC 6238 TOTP MFA, and Development-gated Dev CLI. See [.forge/evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md).

## Known limitations

- Live browser Playwright/manual UAT, Docker Compose full-stack boot, and live Windows Service SCM installation (`install-service.ps1`) have not yet been executed (`NOT_RUN` at merge time; live browser UAT starting next).
- Parked for v2 / Phase 2 (by design): multi-tenant SaaS, live multi-branch sync, perpetual warehouse inventory & COGS (`5010`), automated Year-End Net Surplus / ISC Dividend & Patronage Refund payout engine, and ESC/POS thermal receipt drivers.
- Minor non-blocking items tracked for post-v1 maintenance: optional at-rest encryption of `totp_secret_base32`, two-step restructure preparer tracking, and TTL expiry on orphaned `IN_PROGRESS` idempotency claims after abrupt power loss.

## Known risks

- **MEDIUM — Rural Office Hardware / Backup Discipline:** Standalone local PC requires UPS protection and verified daily USB/offsite backup rotation via `backup-restore-drill.ps1`.
- **MEDIUM — Real Legacy Cut-Off Data Shape:** Real ~773 DiCoPro MPC paper/Excel records have not yet been imported; must execute the 10–20 Member Pilot sign-off gate before full cut-off lock.
- **LOW — No Remote Git Backup Yet:** Repository is currently local-only (`REMOTE: NONE`); pushing to a private remote is recommended before office rollout.

## Open work

1. **Immediate (Active):** Boot local `DiCoPro.Host` + seeded native PostgreSQL 16 and perform live browser UAT & UI/UX visual inspection.
2. **Next:** Polish any UX/visual issues found in live browser UAT, set up a private Git remote + CI workflow, and test Windows Service installer + real 10–20 member pilot migration.

## Closed decisions

- [ADR-0001](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md) (`ACCEPTED` — D1, D2, D12)
- [ADR-0002](decisions/ADR-0002-modular-monolith-tech-stack.md) (`ACCEPTED` — D3, D10)
- [ADR-0003](decisions/ADR-0003-tiered-branch-head-policy-governance.md) (`ACCEPTED` — D4, D11)
- [ADR-0004](decisions/ADR-0004-accounting-lending-and-commercial-invariants.md) (`ACCEPTED` — D5, D6, D7, D8, D9)

## Current evidence

- `TESTED` (`exit 0` on `66a9e68c` -> merged `main@c276b6d9`): `dotnet build --no-incremental` (0 warnings/0 errors), **35/35 xUnit tests** (6 Architecture + 9 Unit + 20 native PostgreSQL 16 Integration), `npm --prefix web run lint / typecheck / build`.
- `CODE_INSPECTED`: Dual independent frozen-SHA `RISK-4` reviews **`PASS`** (0 Critical, 0 Material; Semantic Naming **`PASS`**). See [.forge/evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md](evidence/acceptance/ACCEPTANCE_REPORT_v1_core.md).
