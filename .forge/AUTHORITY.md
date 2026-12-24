# Authority Record

- **PROJECT:** DiCoPro MPC — Digital Cooperative Management System
- **REPOSITORY:** `dicopro-mpc` (`C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`)
- **TECHNICAL_AUTHORITY:** Engineer Kirch Ivan Balite
- **AUTHORITY_BRANCH:** `main`
- **AUTHORITY_SHA:** `78b534b372b40b7f932637b6e68a4490d338376d`
- **CANDIDATE_GOVERNANCE_BRANCH:** `forge/plan-and-full-handoff` (committing `.forge/ENGINEERING_PLAN.md` and full-build `W-001` handoff per Technical Authority directive)
- **REMOTE:** `NONE` (local-only repository)
- **OBSERVED_AT:** 2026-12-24T17:58:00+08:00

## Delegations

- **ROLE:** Maintainer (`GLOBAL_SUPERVISED` / `L1_SUPERVISED`)
  - **SCOPE:** Discovery digestion, architecture locking, `NEST-2` Forge nesting on branch `forge/nest-init`, bounded Code Writer handoff generation, evidence inspection, and integration planning for `dicopro-mpc`.
  - **EXPIRY/CONDITION:** Active per supervised session; cannot merge to `main`, push/deploy, modify external Forge pin, or auto-promote memory/skills without separate Technical Authority approval.

- **ROLE:** Code Writer (`W-001` — `PLANNED`, authorized for full `V1`–`V10` sequenced build)
  - **SCOPE:** Sequenced execution of Verticals `V1`–`V10` (one verified commit per vertical on `feat/dicopro-core-system`) as defined in [.forge/handoffs/001-dicopro-v1-full-build.md](handoffs/001-dicopro-v1-full-build.md) and [.forge/ENGINEERING_PLAN.md](ENGINEERING_PLAN.md).
  - **EXPIRY/CONDITION:** Contingent on pasting [.forge/handoffs/001-bootstrap-packet.md](handoffs/001-bootstrap-packet.md) with the exact post-merge `main` SHA into a fresh Code Writer conversation; stops upon completion of `V10` or any stop condition without merging to `main` or self-accepting.

## Restrictions

- No direct commits, merges, or force pushes to `main`.
- No autonomous PR merges, self-approvals, branch deletions (`git branch -D`), or production/database resets.
- No modifications to the canonical OperationForge pin (`C:/Users/arane/.gemini/operationforge/repo` @ `86238cd6eb86aafa9477535014fab3e46a5573c7`) or global Antigravity permissions.
- Strict per-project isolation: never reuse authority, memory, fixtures, or credentials from any other commercial repository or `CIQ-R1`.
- Implementation never equals acceptance; all `RISK-3` / `RISK-4` financial, lending, accounting, policy-versioning, auth/PII, or migration changes require independent frozen-SHA review and real database/runtime evidence before acceptance.
