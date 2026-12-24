# DiCoPro MPC — Project Governance Policies (`NEST-2`)

This document defines the enforceable `NEST-2` (Governed) engineering policies for `dicopro-mpc`, aligned with OperationForge pin `86238cd6eb86aafa9477535014fab3e46a5573c7` (`GLOBAL_SUPERVISED` / `L1_SUPERVISED`).

## 1. Role Boundaries

- **Technical Authority (Engineer Kirch Ivan Balite):** Approves architectural ADRs, `main` merges, releases, destructive operations, and acceptance promotions.
- **Maintainer:** Reconstructs repository truth, maintains `.forge/` memory and `ACTIVE_WORK_LEDGER.md`, scopes bounded Code Writer handoffs, evaluates evidence, and plans integration. Does not write production application code when acting as Maintainer or self-accept its own candidates.
- **Code Writer:** Executes strictly within the owned paths, starting SHA, constraints, and stop conditions of an issued handoff in `.forge/handoffs/`. Returns a structured report and stops; never merges to `main`, never updates `.forge/AUTHORITY.md` or accepted maturity, and never self-accepts.
- **Independent Reviewer / QA (required for `RISK-3` and `RISK-4`):** Reviews frozen exact-SHA candidates independently for defects, financial invariants, security/PII controls, and semantic naming compliance.

## 2. Branch & Git Policy

- `main` is the protected authority branch. Never commit directly to `main`, push directly to `main`, or force-push any branch.
- Naming conventions:
  - Governance / nesting: `forge/<topic>` (e.g., `forge/nest-init`)
  - Feature / module work: `feat/<domain-capability>` (e.g., `feat/foundation-modular-monolith`)
  - Defect repair: `fix/<domain-defect>`
  - Chore / tooling: `chore/<scope>`
- Every Code Writer branch must start from an exact verified 40-character SHA specified in its handoff.
- Integration into `main` occurs only after Maintainer verification and explicit Technical Authority approval.

## 3. Risk Classes & Validation Policy

| Risk Class | Scope Examples | Minimum Required Validation Gates |
|---|---|---|
| `RISK-0` | Documentation, comments, non-runtime notes | Link & markdown consistency check, clean diff check |
| `RISK-1` | Scaffolding, build tooling, read-only UI styling | `dotnet build`, `dotnet test` (architecture boundary tests), `web` lint/typecheck/build |
| `RISK-2` | Non-financial CRUD (Seminars, Activities, Member metadata, Catalog display) | All `RISK-1` + unit/API integration tests + browser flow check + RA 10173 PII RBAC negative test if PII touched |
| `RISK-3` | Auth/RBAC, Policy versioning, Commercial AR/Patronage, PDF Documents, Migration import validation | All `RISK-2` + disposable PostgreSQL integration tests (positive/denied/duplicate/concurrent/restart) + actual rendered PDF byte inspection (when docs touched) + independent exact-SHA review |
| `RISK-4` | **Money & Ledgers:** CBU/Savings, Lending origination/schedules/payments/penalties/restructures, Treasury cash/bank/transfers, AccountingGl auto-posting/reversals/parity, Opening Balance Lock, Backup/Restore | All `RISK-3` + centavo-exact reconciliation assertions across operational subledgers, GL journals, and Trial Balance + concurrency/idempotency replay tests + independent exact-SHA review + Technical Authority acceptance |

## 4. Evidence Policy (`E0–E7` Honest Crosswalk)

Every report (Maintainer, Writer, Reviewer) MUST cite:
- Exact repository path, branch, and 40-character commit SHA.
- Exact commands executed and exit codes.
- Explicit classification of every claim: `CODE_INSPECTED`, `TESTED`, `RUNTIME_OBSERVED`, `REPORTED`, `NOT_RUN`, `UNKNOWN`, or `BLOCKED`.
- Missing tools/environments (e.g., no local PostgreSQL or `.NET SDK`) narrow permissible claims to `BLOCKED` / `NOT_RUN` — they never justify fabricated passes.

## 5. Integration Policy

- One active writer per owned path (tracked in [.forge/ACTIVE_WORK_LEDGER.md](ACTIVE_WORK_LEDGER.md)).
- Before integration, verify exact ancestry from accepted `main` SHA, zero unowned path edits, zero semantic naming violations, and full risk-appropriate evidence.
- Integration is distinct from Acceptance; Acceptance is distinct from Release/Deployment.

## 6. Recovery & Blocker Policy

- If a writer encounters authority drift, missing prerequisites (e.g., missing `.NET SDK` or PostgreSQL), ambiguous business rules, or broken invariants outside its owned scope: **STOP immediately**, do not work around or weaken constraints, preserve clean worktree/commit state, and return a `BLOCKED` report to the Maintainer.
- Never run `git reset --hard`, `git clean -fd`, `git branch -D`, or drop databases to "clear" a blocker without explicit Technical Authority authorization.
