# Forge Code Writer Handoff — `W-001` (Full DiCoPro MPC v1 System Build — Sequenced Verticals `V1`–`V10`)

## Project

- **PROJECT:** DiCoPro MPC — Digital Cooperative Management System
- **REPOSITORY:** `dicopro-mpc` (`C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`)
- **TECHNICAL AUTHORITY:** Engineer Kirch Ivan Balite

## Role

- **ROLE:** `CODE WRITER`
- **WRITER_ID:** `W-001`

## Mission

Under explicit Technical Authority authorization from Engineer Kirch Ivan Balite (2026-12-24), build the complete **DiCoPro MPC v1 Modular Monolith** end-to-end across all **10 ordered implementation verticals (`V1` through `V10`)** defined in [.forge/ENGINEERING_PLAN.md](../ENGINEERING_PLAN.md) in a single dedicated Code Writer session — **creating one clean, build-and-test-verified commit per vertical** on branch `feat/dicopro-core-system` so every `RISK-3` and `RISK-4` milestone remains cleanly auditable for subsequent independent frozen-SHA review and Technical Authority acceptance.

## Git authority

- **SOURCE_BRANCH:** `main`
- **EXACT_STARTING_SHA:** Supplied at launch via the pasted [001-bootstrap-packet.md](001-bootstrap-packet.md) `STARTING SHA` field (must match `git rev-parse HEAD` on `main` — never self-embedded in this committed handoff file)
- **TARGET_BRANCH:** `feat/dicopro-core-system`
- **EXPECTED_REMOTE:** `NONE` (local-only repository)

## Ownership

Owned paths `W-001` may create/edit:
- `.gitignore`, `.editorconfig`, `.env.example`, `docker-compose.yml`
- `DiCoPro.sln`, `Directory.Build.props`, `Directory.Packages.props`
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
- `tests/**`
- `ops/windows-service/**` (Windows Service install/uninstall & backup drill scripts)

## Dependencies / active work

- Sole active Code Writer (`W-001`, no parallel writers active; see [.forge/ACTIVE_WORK_LEDGER.md](../ACTIVE_WORK_LEDGER.md)).
- Expected integration order = `3` in [.forge/ACTIVE_WORK_LEDGER.md](../ACTIVE_WORK_LEDGER.md) (first implementation branch after governance branches `M-001` and `M-002`).

## Out of scope

`W-001` MUST NOT implement or modify:
- Parked v2 / Phase 2 features: multi-tenant SaaS hosting, live multi-branch sync, perpetual warehouse inventory & FIFO/weighted-average COGS (`5010`), Year-End Net Surplus / ISC Dividend & Patronage Refund payout engine, or ESC/POS thermal receipt printer drivers.
- Any edits to `docs/**`, `AGENTS.md`, or `.forge/**`.
- Any real cooperative PII, production credentials, `.env` secrets, or commits/merges to `main`.

## Accepted decisions / constraints

Follow strictly (do not re-litigate):
- [AGENTS.md](../../AGENTS.md)
- [.forge/ENGINEERING_PLAN.md](../ENGINEERING_PLAN.md)
- [.forge/ARCHITECTURE.md](../ARCHITECTURE.md)
- [.forge/SSOT_CURRENT.md](../SSOT_CURRENT.md)
- [.forge/GOVERNANCE.md](../GOVERNANCE.md)
- [.forge/decisions/ADR-0001-standalone-lan-deployment-and-packaging.md](../decisions/ADR-0001-standalone-lan-deployment-and-packaging.md)
- [.forge/decisions/ADR-0002-modular-monolith-tech-stack.md](../decisions/ADR-0002-modular-monolith-tech-stack.md)
- [.forge/decisions/ADR-0003-tiered-branch-head-policy-governance.md](../decisions/ADR-0003-tiered-branch-head-policy-governance.md)
- [.forge/decisions/ADR-0004-accounting-lending-and-commercial-invariants.md](../decisions/ADR-0004-accounting-lending-and-commercial-invariants.md)

## Risk and validation

- **RISK_CLASS:** `RISK-4` (Highest risk across the 10 verticals: cooperative financial ledgers, lending math, GL auto-posting/reversals, maker-checker auth/PII, Opening Balance Lock, encrypted backups)
- **REQUIRED_GATES (Per-Vertical Milestone Discipline):**
  - Do NOT defer testing to the end. Each vertical (`V1` through `V10`) MUST pass its required build + test checks and be committed cleanly on `feat/dicopro-core-system` before starting the next vertical.
  - **Every Vertical:** `dotnet build DiCoPro.sln`, `dotnet test DiCoPro.sln` (including architecture-boundary & no-float tests), `npm --prefix web run lint`, `npm --prefix web run typecheck`, `npm --prefix web run build`.
  - **`RISK-3` & `RISK-4` Verticals (`V2`–`V10`):** Disposable PostgreSQL integration tests (via Testcontainers or local Docker PostgreSQL — NEVER fake PG transactional locking with SQLite!) proving the 6-Path Matrix (positive, unauthorized role denied, maker==checker denied, duplicate `Idempotency-Key` replay, concurrent `SELECT ... FOR UPDATE` race safety, and clean DB migration/restart).
  - **Golden Workbook Defect Regression Suite (`V4`, `V6`, `V7`, `V8`, `V9`):** Automated tests asserting exact closure of all 8 defects audited in `docs/source/dicopro-mpc-v2-workbook-export.csv` (`LOAN-EX-001..005`, `REST-EX-001`, `SCH-EX-006`, `BANK-EX-001/002`, `PAT-EX-005`, CBU/Savings GL parity).
  - **Real Rendered PDF Verification (`V9`):** Parse generated QuestPDF bytes (`PdfPig`) and verify exact rendered member name, serial numbers, and centavo totals match persisted DB state.
  - **End-to-End Runtime & Backup Drill (`V10`):** Verify 773-member synthetic cut-off import passing `TB == 0` + 5-way subledger parity, Opening Balance Lock enforcement, Playwright browser smoke across core flows (if Playwright/browsers are available), and real AES-256-GCM encrypted `pg_dump` backup + restore verification (if `pg_dump`/Postgres is available).
  - If any external tool (e.g., Docker/PostgreSQL, `pg_dump`, or Playwright browser binaries) is unavailable on the workstation, report that specific check honestly as `BLOCKED` / `NOT_RUN` — NEVER fabricate passes or downgrade PostgreSQL invariants silently.
- **EVIDENCE_MANIFEST_REQUIRED:** `YES` (structured per-vertical evidence table in the final Writer Report listing exact commit SHA, executed commands, exit codes, and `E0–E7` classifications for each of `V1`–`V10`).

## Primary tasks (Execute Strictly in Order — One Verified Commit per Vertical)

1. **Preflight:** Verify exact `STARTING SHA` from launch Bootstrap Packet (`git rev-parse HEAD`), clean worktree, toolchain (`dotnet --info` 8.0+, `node --version` 20+, `npm --version`, `docker --version`, `pg_dump --version`), and create branch `feat/dicopro-core-system`.
2. **Vertical 1 (Foundation):** Solution scaffold, `DiCoPro.BuildingBlocks` (`Money`, `IBusinessClock`, `IUnitOfWork`, `IDomainEvent`, `IModuleInstaller`), all 10 bounded module `*.Contracts` + implementation skeletons, `DiCoPro.Host` (`/api/v1/health` + Windows Service hooks + static SPA serving), `web/` React+TS+Vite+Tailwind shell, `docker-compose.yml` (PG 16), `.env.example`, and `tests/DiCoPro.ArchitectureTests` (module isolation + no-float guard). Verify & commit.
3. **Vertical 2 (`PlatformTenancy` + `AuditPrivacy`):** Office/branch profile, local Argon2id/PBKDF2 auth, RBAC roles, server-side cookie sessions + idle timeout + lockout, `Idempotency-Key` transactional middleware, append-only `AuditPrivacy` + PII access log (with DB immutability enforcement), Onboarding Steps 1–2 API + UI. Verify & commit.
4. **Vertical 3 (`PolicyRules`):** Tier 1 unilateral vs. Tier 2 dual-controlled effective-dated versioned policies (`Board Resolution Ref`, audited onboarding-only small-branch override), Controlled Lists, Approval Thresholds, live Dry-Run Simulator (sample ₱10,000 Dr/Cr preview + validation), Branch-Head Policy Dashboard UI + Onboarding Step 3. Verify & commit.
5. **Vertical 4 (`AccountingGl` + `Treasury`):** CDA MC 2022-24 5-digit & Extended Legacy 4-digit COA presets (`legacy_account_code`), Posting Rule Engine, atomic auto-post + `Draft -> Review -> Posted -> Reversed` manual/exception queue (plus optional Branch Policy draft-staging toggle), Trial Balance, 5-way Subledger Parity Engine, concrete `cash_bank_accounts` 1:1 COA binding, Cash Receipts/Disbursements, Inter-Account Bank Transfers (`BANK-EX-001/002` regression), Accounting & Treasury UI + Onboarding Step 4. Verify & commit.
6. **Vertical 5 (`Membership`):** Member Master Directory (`DCP-0001`), NCFRS & Agri profiling (Coconut/Rice, farm area/location), Seminars & Trainings, Activities/GA participation, RA 10173 PII masking + `pii_access_logs`, Member 360° & configurable MIGS Advisory Dashboard API + UI. Verify & commit.
7. **Vertical 6 (`CapitalDeposits`):** CBU Share Capital & Member Savings accounts, append-only deposits/withdrawals/adjustments/retention-credits, overdraft protection, maker-checker controls, atomic GL + Treasury posting, CBU/Savings subledger-to-GL parity tests + UI. Verify & commit.
8. **Vertical 7 (`Lending` Core):** Applications, approval threshold enforcement, atomic Loan Release freezing `contract_policy_snapshot` (`Net Proceeds = Principal - Service Charge - Savings/CBU Retention`, auto-crediting member Savings/CBU subledger + GL + Treasury in one ACID tx), Flat Add-On & Diminishing Balance schedule engine with final-installment centavo residual, Loan Payments + configurable allocation waterfall, `LOAN-EX-001..005` golden regressions + UI. Verify & commit.
9. **Vertical 8 (`Lending` Servicing):** Derived Past-Due & Delinquency Monitor (`SCH-EX-006` immune to text shifts), Loan Officer Manual Penalty Review Queue (suggested penalties, zero silent auto-posting, dual-approved waivers), Immutable Loan Restructures (`Board Resolution Ref`, superseded schedule versioning, full remaining balance interest base) + UI. Verify & commit.
10. **Vertical 9 (`CommercialPatronage` + `Documents`):** Trading/services catalog (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, custom SKUs), Cash & Partial-Payment AR invoicing + settlement ledger (`PAT-EX-005` regression + Trade AR parity), patronage accrual (with configurable loan-interest patronage toggle), QuestPDF server-side A4/Half-Letter PDFs (Payment Slip/Receipt, Cash Voucher, Loan Disclosure & Amortization Schedule, Member SOA, Trial Balance) + `PdfPig` byte verification + physical BIR OR/CV/PN serial registry & deduplication + UI. Verify & commit.
11. **Vertical 10 (Hybrid Migration Wizard + Windows Service & Encrypted Backups):** Downloadable standardized Excel/CSV migration templates + strict validator (column-shift, duplicate ID, duplicate OR checks + dry-run preview) + guided manual entry + mandatory 10–20 Member Pilot sign-off gate + full ~773-member cut-off import + Opening Balance Lock hard gate (`TB == 0` & 5-way subledger parity) + `ops/windows-service/` service install scripts + scheduled AES-256-GCM encrypted `pg_dump` backup worker + `--verify-backup` restore-drill command + full final verification & commit.

## Required behavior

- Every permanent file, namespace, class, table, column, route, and test follows OperationForge **Semantic Naming & Readability** (zero temporary phase, sprint, benchmark, wave, mission, repair-round, issue-number, or agent labels in permanent code artifacts; `/api/v1/*` protocol versioning is permitted).
- Exact 128-bit `decimal` / PostgreSQL `NUMERIC(14,2)` math everywhere; zero floats on money/rates/balances.
- Zero broken module boundaries (`tests/DiCoPro.ArchitectureTests` passing on final commit).
- All 10 verticals compile, pass automated tests, and build a working SPA served cleanly by `DiCoPro.Host`.

## Forbidden behavior

- Do NOT modify `AGENTS.md`, `.forge/**`, or `docs/**`.
- Do NOT commit real secrets, `.env`, `bin/`, `obj/`, or `node_modules/`.
- Do NOT commit to `main`, merge to `main`, force-push, self-accept, or inflate `NOT_RUN`/`BLOCKED` checks into `PASS`.
- Do NOT implement out-of-scope v2 features (multi-tenant SaaS, warehouse inventory/COGS, year-end dividend/patronage payout engine, ESC/POS thermal drivers).

## Preflight

Verify exact starting SHA, active branch, clean working tree, and `C:/Users/arane/.gemini/operationforge/repo/checklists/writer-preflight.md` before writing any file.

## Stop conditions

Stop immediately, preserve clean committed milestone state, and return a `BLOCKED` report to the Maintainer if:
- The launch Bootstrap Packet `STARTING SHA` is missing/placeholder or does not match `git rev-parse HEAD`.
- `.NET SDK` (8.0+) or `Node.js` (20+) is not installed on the workstation.
- Any requirement conflicts with `AGENTS.md` or `ADR-0001..0004`.
- An unrecoverable toolchain or environment blocker prevents verifying a `RISK-4` vertical (commit cleanly up to the last verified vertical and report exact blocker + `NOT_RUN` items honestly).

## Sandbox recovery

- **CAPSULE_REQUIRED_ON_BLOCKER:** `YES` (if blocked mid-sequence after completing some verticals, preserve exact last verified commit SHA and remaining vertical checklist in the Writer Report so a follow-up writer can resume cleanly from that exact SHA).
- **ARTIFACT_LOCATION_IF_REQUIRED:** Report inline in structured Writer Report (do not mutate `.forge/**`).

## Commit / push policy

- **COMMIT_EXPECTATION:** 10 clean, semantically named, test-verified local commits (one per vertical `V1`–`V10`) on `feat/dicopro-core-system`.
- **PERMITTED_REMOTE_BRANCH:** `NONE` (local-only repository; do not add remotes or push).
- **FORCE_PUSH:** `NO`

## Expected report

Return a concise structured Writer Report containing:
- Repository, branch (`feat/dicopro-core-system`), exact starting SHA, and exact final candidate HEAD SHA.
- Per-vertical commit table (`V1`–`V10`: commit SHA, modules touched, executed validation commands, exit codes, and `E0–E7` classifications).
- Explicit semantic-naming self-check covering all changed paths and newly introduced permanent identifiers/namespaces/schemas/routes per OperationForge `AGENTS.md`.
- Complete list of any `NOT_RUN` / `BLOCKED` checks (e.g., if Docker/PostgreSQL or Playwright was unavailable), limitations, and unverified claims.
- Explicit return of authority to Maintainer / Engineer Kirch.

## Return of authority

Stop immediately after returning the Writer Report. Do not merge to `main` or self-accept; return authority to the Maintainer and Technical Authority for independent frozen-SHA review and acceptance.
