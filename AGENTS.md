# DiCoPro MPC — Digital Cooperative Management System (`AGENTS.md`)

## Project identity

- **PROJECT:** DiCoPro MPC — Digital Cooperative Management System
- **REPOSITORY:** `dicopro-mpc` (`C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`, local-only)
- **TECHNICAL AUTHORITY:** Engineer Kirch Ivan Balite
- **FORGE NEST LEVEL:** `NEST-2` (Governed — accepted on `main` @ `78b534b372b40b7f932637b6e68a4490d338376d`)
- **CANONICAL FORGE PIN:** `https://github.com/Kirjane/Operation-FORGE.kirion` @ `86238cd6eb86aafa9477535014fab3e46a5573c7` (`GLOBAL_SUPERVISED` / `L1_SUPERVISED`)

## Purpose

DiCoPro MPC is a **standalone, per-cooperative / per-branch installable** LAN web management system designed for Philippine agricultural multi-purpose cooperatives (starting with DiCoPro MPC in Dimiao, Bohol — ~773 existing members, 1,200-member capacity).

**What this repository builds (v1):**
- Standalone local office server (**ASP.NET Core .NET C# + PostgreSQL + React/TypeScript SPA**) running on an office LAN with zero internet dependency and automated encrypted local/USB/optional-cloud backups.
- Guided Cooperative Onboarding & Hybrid Cut-Off Migration Wizard (enforcing a 10–20 member pilot sign-off and `Trial Balance = 0` + subledger parity lock before go-live).
- Tiered Branch-Head Configurable Business Logic Dashboard with effective-dated, versioned rules and Board Resolution + Bookkeeper/Oversight dual control on financial policies.
- Membership + NCFRS/Agri profiling, Seminars & Governance participation, Member 360° & MIGS advisory indicators.
- CBU (Share Capital) & Member Savings ledgers, Lending (Flat Add-On & Diminishing Balance, atomic origination deductions, schedule engine, Manual Penalty Review Queue, Restructures), Lightweight Commercial Trading/Patronage & Partial-Payment AR (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`), Treasury (Cash/Bank registers & transfers), Atomic Double-Entry General Ledger (CDA MC 2022-24 default + legacy 4-digit bridge), Deterministic A4/Half-Letter PDF Documents + BIR OR/CV cross-tracking, and RA 10173 PII/Audit governance.

**Explicitly out of scope for v1 (parked for v2 / Phase 2):**
- Multi-tenant cloud SaaS hosting or cross-branch live distributed sync.
- Perpetual warehouse inventory & FIFO/weighted-average COGS (`5010`) accounting.
- Automated Year-End Net Surplus Allocation / Dividend (ISC) & Patronage Refund payout engine.
- ESC/POS thermal receipt printer drivers.

## Current authority

- **DEFAULT BRANCH:** `main`
- **CURRENT ACCEPTED BRANCH:** `main`
- **CURRENT ACCEPTED SHA:** `774c3caf3218fff18d0b536607862bdadcb9a6f7`
- **CURRENT PHASE:** DiCoPro MPC v1 Core + Cooperative Office UX Overhaul Accepted on `main` → Ready for Office Pilot & Deployment

## Architecture invariants

All agents and writers MUST preserve these invariants unless Engineer Kirch explicitly authorizes an ADR superseding them:

1. **Modular Monolith Boundaries:** Single deployable ASP.NET Core host + single ACID PostgreSQL database, partitioned into 10 domain/infrastructure modules (`PlatformTenancy`, `PolicyRules`, `Membership`, `CapitalDeposits`, `Lending`, `CommercialPatronage`, `Treasury`, `AccountingGl`, `AuditPrivacy`, `Documents`). Modules must NOT reach directly into another module's internal tables/entities; cross-module interaction goes through explicit module service interfaces or in-process transactional domain events.
2. **Exact Money & Calendar Math:** Store and compute all PHP monetary values with `decimal` (128-bit in C#) and `NUMERIC(14,2)` in PostgreSQL — never `float`/`double`. Keep business-local calendar dates (`business_date`, `Asia/Manila`, `DateOnly`) distinct from UTC audit timestamps (`recorded_at`, `posted_at`, `confirmed_at`, `DateTimeOffset`).
3. **Append-Only Financial Immutability:** Posted ledger rows (CBU, Savings, Loan Releases, Payments, Restructures, Cash Receipts/Disbursements, Bank Transfers, General Journal lines) are immutable. Corrections happen exclusively via documented reversal/adjustment entries. Never `DELETE` or silently mutate posted financial state.
4. **Non-Retroactive Policy Snapshots:** Every policy edit creates a new immutable version with `effective_from` timestamp (plus `board_resolution_ref` and dual approval for financial rules). Originating a loan freezes a `contract_policy_snapshot` (`policy_version_id`) on the loan contract; future policy edits never retroactively change signed Promissory Notes unless formally restructured.
5. **Single-Source Atomic GL Posting:** Approved operational financial events emit balanced General Ledger entries inside the **same ACID database transaction** (with an optional Branch Policy toggle to stage operational JVs as `Draft` for end-of-day Bookkeeper batch post). Double-encoding between operational registers and GL is forbidden.
6. **Atomic Loan Origination & Exact Schedules:** `Net Cash Proceeds = Principal − Service Charge − Savings/CBU Retention`. Mandatory savings/CBU deductions must atomically credit the member's subledger and corresponding GL liability/equity account. Schedules are server-generated with rounding residuals placed strictly in the final installment.
7. **Manual Penalty Governance:** Penalties are never silently auto-posted by default; overdue installments surface in the Loan Officer Manual Penalty Review Queue with derived delinquency (`unpaid_due > 0 && due_date < business_date`), never free-text status strings.
8. **Semantic Naming:** Name permanent files, namespaces, classes, tables, routes, and tests after stable cooperative/domain responsibility. Never embed phase, sprint, wave, issue number, repair-round, or agent labels into permanent code artifacts.

## Repository boundaries

- `docs/source/`, `docs/discovery/`, `docs/architecture/` — Canonical discovery inputs (read-only historical record; do not rewrite discovery exports).
- `.forge/` — OperationForge durable project memory, authority, ADRs, governance, continuity, handoffs, and evidence (Maintainer-owned; writers never self-promote or alter accepted authority).
- `src/DiCoPro.BuildingBlocks/` — Shared minimal kernel primitives (`Money`, `IBusinessClock`, `IDomainEvent`, `IModuleInstaller`; zero business rules).
- `src/DiCoPro.Host/` — ASP.NET Core composition root, Windows Service entrypoint, SPA host, backup scheduler.
- `src/Modules/<ModuleName>/` — Bounded Modular Monolith assemblies (each owns its domain, persistence/migrations, and explicit contracts).
- `web/` — React + TypeScript SPA frontend.
- `tests/` — Unit, architecture-boundary, disposable PostgreSQL integration, and browser E2E tests.
- `ops/windows-service/` — Windows Service install/uninstall and encrypted backup restore-drill scripts.

## Security boundaries

- **Local Auth & RBAC:** Offline-capable local staff authentication (Argon2id/PBKDF2 password hashing, idle session timeout, zero cloud auth dependency). Distinct roles (`Cashier`, `SalesClerk`, `LoanOfficer`, `Bookkeeper`, `BranchHead`, `AuditOversight`, `SystemAdmin`) with maker-checker enforcement.
- **RA 10173 Data Privacy Act Compliance:** Member PII (`birthdate`, `address`, `contact_number`, `email`, `emergency_contact`, `spouse_next_of_kin`, `ncfrs_number`, `farm_location`) must be role-gated, masked where not needed, and access/export-logged in `AuditPrivacy`.
- **Secrets Hygiene:** Never commit database passwords, backup encryption keys, JWT/cookie signing keys, or real member data into Git. Document secret names/purposes only.
- **Destructive Actions Forbidden Without Separate Explicit Authority:** Force pushes, direct pushes/merges to `main`, branch deletion (`git branch -D`), dropping/resetting production or office databases, or bypassing Opening Balance Lock / maker-checker gates.

## Validation expectations

- Authoritative local verification commands (all verified `exit 0` on `main@774c3caf3218fff18d0b536607862bdadcb9a6f7`):
  - `dotnet build DiCoPro.sln --no-incremental -v minimal` (0 warnings, 0 errors, `net10.0`)
  - `dotnet test DiCoPro.sln --no-build --verbosity normal` (6 ArchitectureTests + 9 UnitTests + 21 native PostgreSQL 16 IntegrationTests)
  - `npm --prefix web run lint` + `npm --prefix web run typecheck` + `npm --prefix web run build`
  - Actual rendered PDF byte inspection (`UglyToad.PdfPig`) for receipt/voucher/schedule changes
  - Browser runtime verification for UI/workflow changes
  - Required verification gates scale by risk class (`RISK-0` to `RISK-4`, defined in [.forge/GOVERNANCE.md](.forge/GOVERNANCE.md)).

## Git policy

- Exact 40-character starting SHA required for every bounded Code Writer handoff.
- All work occurs on dedicated feature/chore branches; never commit directly to or push/merge `main` autonomously.
- No force push, no silent history rewriting, preserve unrelated work.
- Code Writers never self-approve, self-accept, or self-promote their own candidate.

## Forge memory

- **NEST RECORD:** [.forge/NEST.md](.forge/NEST.md)
- **SSOT:** [.forge/SSOT_CURRENT.md](.forge/SSOT_CURRENT.md)
- **AUTHORITY:** [.forge/AUTHORITY.md](.forge/AUTHORITY.md)
- **ARCHITECTURE:** [.forge/ARCHITECTURE.md](.forge/ARCHITECTURE.md)
- **FRONTEND ARCHITECTURE:** [.forge/FRONTEND_ARCHITECTURE.md](.forge/FRONTEND_ARCHITECTURE.md)
- **ENGINEERING PLAN:** [.forge/ENGINEERING_PLAN.md](.forge/ENGINEERING_PLAN.md)
- **GOVERNANCE:** [.forge/GOVERNANCE.md](.forge/GOVERNANCE.md)
- **DECISIONS (ADRs):** [.forge/decisions/](.forge/decisions/)
- **ENGINEERING LOG:** [.forge/ENGINEERING_LOG.md](.forge/ENGINEERING_LOG.md)
- **CONTINUITY:** [.forge/CONTINUITY.md](.forge/CONTINUITY.md)
- **ACTIVE WORK LEDGER:** [.forge/ACTIVE_WORK_LEDGER.md](.forge/ACTIVE_WORK_LEDGER.md)
- **HANDOFFS:** [.forge/handoffs/](.forge/handoffs/)
- **EVIDENCE:** [.forge/evidence/](.forge/evidence/)

## Prohibited behavior

- Never use floating-point math for money or interest schedules.
- Never allow a policy change to mutate existing active loan contracts retroactively.
- Never delete or overwrite posted ledger/journal rows.
- Never fabricate test passes, runtime checks, or account/CI evidence when tools or environments are unavailable (`NOT_RUN` / `BLOCKED` must be reported honestly).
- Never leak credentials, encryption keys, or real cooperative member PII into Git or logs.
- Never cross-contaminate authority, memory, or fixtures from any other project or CIQ-R1.
