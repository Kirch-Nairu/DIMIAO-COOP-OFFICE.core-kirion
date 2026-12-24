# Forge Code Writer Handoff — `W-001` (Modular Monolith Foundation Scaffolding)

> **STATUS: SUPERSEDED (2026-12-24)** — Superseded by [001-dicopro-v1-full-build.md](001-dicopro-v1-full-build.md) per explicit Technical Authority directive from Engineer Kirch Ivan Balite authorizing `W-001` to access [.forge/ENGINEERING_PLAN.md](../ENGINEERING_PLAN.md) and execute all 10 sequenced verticals (`V1`–`V10`) in one continuous session with one verified commit per vertical. Retained for historical audit traceability.

## Project

- **PROJECT:** DiCoPro MPC — Digital Cooperative Management System
- **REPOSITORY:** `dicopro-mpc` (`C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`)
- **TECHNICAL AUTHORITY:** Engineer Kirch Ivan Balite

## Role

- **ROLE:** `CODE WRITER`
- **WRITER_ID:** `W-001`

## Mission

Establish the clean, compiling, test-verified **Modular Monolith foundation** for DiCoPro MPC:
- `.NET` solution (`DiCoPro.sln`) + centralized build properties (`Directory.Build.props`, nullable enabled, warnings clean, semantic naming).
- `src/DiCoPro.Host` (ASP.NET Core web host + Windows Service hosting support + `/api/v1/health` endpoint checking PostgreSQL connectivity + static SPA serving hook).
- Skeleton assemblies + `*.Contracts` boundaries for all 10 bounded modules (`PlatformTenancy`, `PolicyRules`, `Membership`, `CapitalDeposits`, `Lending`, `CommercialPatronage`, `Treasury`, `AccountingGl`, `AuditPrivacy`, `Documents`) plus a shared minimal `DiCoPro.BuildingBlocks` kernel (exact money/clock abstractions, transactional module registration, in-process domain event dispatcher interface — zero business rules).
- `web/` React + TypeScript + Vite SPA skeleton wired to proxy `/api/v1/*` in dev and build cleanly into `DiCoPro.Host` static assets.
- `docker-compose.yml` for local developer PostgreSQL 16 + `.env.example` (secret names/placeholders only — zero real secrets) + `.gitignore`.
- `tests/` containing automated **module-boundary architecture tests** (proving no module assembly references another module's internal assembly) and a **Host healthcheck test** (`WebApplicationFactory` or integration check).

## Git authority

- **SOURCE_BRANCH:** `main` *(after Engineer Kirch merges `forge/nest-init`; or `forge/nest-init` ONLY if explicitly authorized by Engineer Kirch)*
- **EXACT_STARTING_SHA:** Supplied at launch via the pasted [001-bootstrap-packet.md](001-bootstrap-packet.md) `STARTING SHA` field (must be the exact 40-character post-merge `main` SHA, or explicitly authorized `forge/nest-init` SHA — never self-embedded in this committed handoff file)
- **TARGET_BRANCH:** `feat/foundation-modular-monolith`
- **EXPECTED_REMOTE:** `NONE` (local-only repository)

## Ownership

Owned paths `W-001` may create/edit:
- `.gitignore`, `.editorconfig`, `.env.example`, `docker-compose.yml`
- `DiCoPro.sln`, `Directory.Build.props`, `Directory.Packages.props` (if using Central Package Management)
- `src/DiCoPro.BuildingBlocks/**`
- `src/DiCoPro.Host/**`
- `src/Modules/PlatformTenancy/**`
- `src/Modules/PolicyRules/**`
- `src/Modules/Membership/**`
- `src/Modules/CapitalDeposits/**`
- `src/Modules/Lending/**`
- `src/Modules/CommercialPatronage/**`
- `src/Modules/Treasury/**`
- `src/Modules/AccountingGl/**`
- `src/Modules/AuditPrivacy/**`
- `src/Modules/Documents/**`
- `web/**`
- `tests/DiCoPro.ArchitectureTests/**`
- `tests/DiCoPro.Host.Tests/**`

## Dependencies / active work

- Depends on `M-001` (`forge/nest-init`) being merged into `main` (see [.forge/ACTIVE_WORK_LEDGER.md](../ACTIVE_WORK_LEDGER.md)).
- No parallel writers active; expected integration order = `2`.

## Out of scope

`W-001` MUST NOT implement:
- Domain tables, EF Core migrations for business entities, loan formulas, GL posting logic, COA seeding, auth/login flows, PDF templates, or CSV/Excel importers (all belong to subsequent bounded handoffs).
- Any edits to `docs/**`, `AGENTS.md`, or `.forge/**`.
- Any production installer scripts (WiX/MSI) or backup encryption implementation (only clean service-hosting hooks/config placeholders in `DiCoPro.Host`).

## Accepted decisions / constraints

Follow strictly (do not re-litigate):
- [AGENTS.md](../../AGENTS.md)
- [.forge/ARCHITECTURE.md](../ARCHITECTURE.md)
- [.forge/decisions/ADR-0001-standalone-lan-deployment-and-packaging.md](../decisions/ADR-0001-standalone-lan-deployment-and-packaging.md)
- [.forge/decisions/ADR-0002-modular-monolith-tech-stack.md](../decisions/ADR-0002-modular-monolith-tech-stack.md)
- [.forge/GOVERNANCE.md](../GOVERNANCE.md)

## Risk and validation

- **RISK_CLASS:** `RISK-1` (Foundation scaffolding, build tooling, module boundary enforcement; zero financial/auth mutations yet)
- **REQUIRED_GATES:** Clean build, automated module-boundary architecture tests, host health test, frontend lint/typecheck/production build.
- **REQUIRED_COMMANDS_OR_SCENARIOS:**
  1. Toolchain preflight: `dotnet --info`, `node --version`, `npm --version`, `docker --version` (report honestly if any is missing and STOP if `.NET SDK` or `Node.js` is absent).
  2. Backend build & tests: `dotnet build DiCoPro.sln` and `dotnet test DiCoPro.sln` (must include passing module-boundary tests proving strict isolation across all 10 modules).
  3. Frontend build & quality: `npm --prefix web run lint`, `npm --prefix web run typecheck`, `npm --prefix web run build`.
  4. Runtime smoke (if Docker/Postgres is available): verify `/api/v1/health` returns HTTP `200` with explicit DB connectivity status; if Docker/Postgres is unavailable, report live DB check as `NOT_RUN` / `BLOCKED` and still verify in-memory/test-host health endpoint honestly.
- **EVIDENCE_MANIFEST_REQUIRED:** `NO` (structured Writer Report with exact commands, exit codes, and `E0–E7` classifications is mandatory).

## Primary tasks

1. Perform preflight: verify exact starting SHA, clean worktree, `.NET SDK` / `Node.js` / `Docker` versions, and create branch `feat/foundation-modular-monolith`.
2. Scaffold `DiCoPro.sln`, `Directory.Build.props`, `.gitignore`, `.editorconfig`, `docker-compose.yml` (PostgreSQL 16 + healthcheck), and `.env.example` (placeholder variable names only).
3. Create `src/DiCoPro.BuildingBlocks` with minimal domain primitives: `Money` (backed strictly by `decimal`, PHP default currency, rounding helpers), `IBusinessClock` (separating `DateOnly` `Asia/Manila` business date from UTC `DateTimeOffset`), `IDomainEvent` / `IDomainEventDispatcher`, and `IModuleInstaller`.
4. Create all 10 bounded module project pairs (`DiCoPro.Modules.<Name>.Contracts` + `DiCoPro.Modules.<Name>`) under `src/Modules/<Name>/`, each declaring its owned PostgreSQL schema constant and `IModuleInstaller` registration stub.
5. Create `src/DiCoPro.Host` wiring all 10 module installers, Windows Service support (`Microsoft.Extensions.Hosting.WindowsServices`), structured logging, `/api/v1/health` endpoint (with Npgsql connectivity probe), and static file hosting for the built SPA.
6. Scaffold `web/` (React + TypeScript + Vite) with clean minimal shell displaying application title, `/api/v1/health` connectivity probe, and clean `lint` / `typecheck` / `build` scripts.
7. Add `tests/DiCoPro.ArchitectureTests` (verifying no `DiCoPro.Modules.<A>` references `DiCoPro.Modules.<B>` directly — only `*.Contracts` and `BuildingBlocks` permitted — and no `float`/`double` properties on `Money` primitives) and `tests/DiCoPro.Host.Tests` (testing `/api/v1/health` contract).
8. Execute all validation commands, inspect `git status` and `git diff --stat`, commit cleanly on `feat/foundation-modular-monolith`, and return the structured Writer Report.

## Required behavior

- `dotnet build DiCoPro.sln` succeeds with zero errors.
- `dotnet test DiCoPro.sln` passes all architecture-boundary and host tests.
- `npm --prefix web run lint`, `typecheck`, and `build` succeed with zero errors.
- `DiCoPro.Host` exposes `GET /api/v1/health` returning structured JSON (`status`, `service`, `businessDateManila`, `utcNow`, `database`).
- Zero phase/sprint/wave/mission/agent labels in any permanent file, namespace, class, or route name.

## Forbidden behavior

- Do NOT modify `AGENTS.md`, `.forge/**`, or `docs/**`.
- Do NOT implement business domain entities, migrations, or financial calculations outside `Money` / `IBusinessClock` primitives.
- Do NOT commit real secrets, `.env`, `bin/`, `obj/`, or `node_modules/`.
- Do NOT commit to `main`, merge to `main`, force-push, self-accept, or inflate `NOT_RUN`/`BLOCKED` checks into `PASS`.

## Preflight

Verify exact starting SHA, active branch, clean working tree, and `C:/Users/arane/.gemini/operationforge/repo/checklists/writer-preflight.md` before writing any file.

## Stop conditions

Stop immediately, preserve state, and return a `BLOCKED` report to the Maintainer if:
- The launch Bootstrap Packet `STARTING SHA` is missing/placeholder or does not match `git rev-parse HEAD`.
- `.NET SDK` (8.0+) or `Node.js` (20+) is not installed on the workstation.
- Any requirement conflicts with `AGENTS.md` or `ADR-0001..0004`.

## Sandbox recovery

- **CAPSULE_REQUIRED_ON_BLOCKER:** `NO` (standard structured `BLOCKED` Writer Report is sufficient unless mid-flight recovery state must be handed off).
- **ARTIFACT_LOCATION_IF_REQUIRED:** N/A

## Commit / push policy

- **COMMIT_EXPECTATION:** Clean local commit(s) on `feat/foundation-modular-monolith`.
- **PERMITTED_REMOTE_BRANCH:** `NONE` (local-only repository; do not add remotes or push).
- **FORCE_PUSH:** `NO`

## Expected report

Return a concise structured Writer Report containing:
- Repository, branch (`feat/foundation-modular-monolith`), exact starting SHA, and exact candidate HEAD SHA.
- Commit list and changed files summary.
- Exact validation commands run, exit codes, and `E0–E7` classifications (`TESTED`, `RUNTIME_OBSERVED`, `NOT_RUN`, `BLOCKED`).
- Explicit semantic-naming self-check covering all changed paths and newly introduced permanent identifiers/namespaces/schemas/routes per OperationForge `AGENTS.md` (zero temporary phase/sprint/wave/mission/agent labels).
- Any toolchain limitations, open notes, or failure classes.
- Explicit return of authority to Maintainer / Engineer Kirch.

## Return of authority

Stop immediately after returning the Writer Report. Do not start Phase 2 or merge your branch without a new explicit handoff/authorization.
