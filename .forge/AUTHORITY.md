# Authority Record

- **PROJECT:** DiCoPro MPC — Digital Cooperative Management System
- **REPOSITORY:** `dicopro-mpc` (`C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`)
- **TECHNICAL_AUTHORITY:** Engineer Kirch Ivan Balite
- **AUTHORITY_BRANCH:** `main`
- **AUTHORITY_SHA:** `6d96fdb1e176ee73b6581fa4d536295cb7e3e070`
- **CANDIDATE_NEST_BRANCH:** `forge/nest-init` (pending Technical Authority review and merge to `main`)
- **REMOTE:** `NONE` (local-only repository)
- **OBSERVED_AT:** 2026-12-24T17:40:00+08:00

## Delegations

- **ROLE:** Maintainer (`GLOBAL_SUPERVISED` / `L1_SUPERVISED`)
  - **SCOPE:** Discovery digestion, architecture locking, `NEST-2` Forge nesting on branch `forge/nest-init`, bounded Code Writer handoff generation, evidence inspection, and integration planning for `dicopro-mpc`.
  - **EXPIRY/CONDITION:** Active per supervised session; cannot merge to `main`, push/deploy, modify external Forge pin, or auto-promote memory/skills without separate Technical Authority approval.

- **ROLE:** Code Writer (`W-001` — `PLANNED`, not yet launched)
  - **SCOPE:** Strictly bounded to Phase 1 Foundation Scaffolding as defined in [.forge/handoffs/001-foundation-modular-monolith.md](handoffs/001-foundation-modular-monolith.md).
  - **EXPIRY/CONDITION:** Contingent on Engineer Kirch reviewing/merging `forge/nest-init` (or explicitly authorizing branching from `forge/nest-init`) and pasting [.forge/handoffs/001-bootstrap-packet.md](handoffs/001-bootstrap-packet.md) into a fresh Code Writer conversation with the exact starting SHA.

## Restrictions

- No direct commits, merges, or force pushes to `main`.
- No autonomous PR merges, self-approvals, branch deletions (`git branch -D`), or production/database resets.
- No modifications to the canonical OperationForge pin (`C:/Users/arane/.gemini/operationforge/repo` @ `86238cd6eb86aafa9477535014fab3e46a5573c7`) or global Antigravity permissions.
- Strict per-project isolation: never reuse authority, memory, fixtures, or credentials from any other commercial repository or `CIQ-R1`.
- Implementation never equals acceptance; all `RISK-3` / `RISK-4` financial, lending, accounting, policy-versioning, auth/PII, or migration changes require independent frozen-SHA review and real database/runtime evidence before acceptance.
