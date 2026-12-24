# KIRION Forge Bootstrap Packet — Code Writer `W-001` (Full System Build `V1`–`V10`)

> **Maintainer Note for Engineer Kirch:** Paste this packet into a **fresh chat** with `C:\Users\arane\.gemini\antigravity\scratch\dicopro-mpc` set as the active workspace (recommended with `/goal` so the writer completes all 10 verticals cleanly). Ensure `STARTING SHA` matches `git rev-parse main`.

---

- **ROLE:** `CODE WRITER` (`W-001`)
- **FORGE SOURCE:** `C:/Users/arane/.gemini/operationforge/repo` (`https://github.com/Kirjane/Operation-FORGE.kirion` @ `86238cd6eb86aafa9477535014fab3e46a5573c7`)
- **TARGET REPOSITORY:** `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`
- **PROJECT NEST:** `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc/.forge` (`NEST-2 — Governed`)
- **TECHNICAL AUTHORITY:** Engineer Kirch Ivan Balite
- **CURRENT PHASE:** Full DiCoPro MPC v1 Sequenced Vertical Build (`V1`–`V10`, `RISK-4`)

- **SOURCE BRANCH:** `main`
- **STARTING SHA:** `<SUBSTITUTE_EXACT_40_CHAR_POST_PLAN_MAIN_SHA>`
- **TARGET BRANCH:** `feat/dicopro-core-system`

## Handoff

Read and execute strictly within the bounded handoff and master engineering plan:
- `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc/.forge/handoffs/001-dicopro-v1-full-build.md`
- `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc/.forge/ENGINEERING_PLAN.md`

## Startup procedure

1. Load KIRION Forge bootstrap (`C:/Users/arane/.gemini/operationforge/repo/BOOTSTRAP.md`) and `kirion-core` + `kirion-dispatch` (load relevant worker, architecture, business-logic, security, and frontend skills progressively as needed).
2. Enter the `CODE WRITER` (`W-001`) role.
3. Read target repository `AGENTS.md`.
4. Read `.forge/ENGINEERING_PLAN.md`, `.forge/SSOT_CURRENT.md`, `.forge/AUTHORITY.md`, `.forge/ARCHITECTURE.md`, and `.forge/GOVERNANCE.md`.
5. Read all 4 accepted ADRs:
   - `.forge/decisions/ADR-0001-standalone-lan-deployment-and-packaging.md`
   - `.forge/decisions/ADR-0002-modular-monolith-tech-stack.md`
   - `.forge/decisions/ADR-0003-tiered-branch-head-policy-governance.md`
   - `.forge/decisions/ADR-0004-accounting-lending-and-commercial-invariants.md`
6. Verify repository, `SOURCE BRANCH`, clean working tree, and exact 40-character `STARTING SHA` (`git rev-parse HEAD`). **If `STARTING SHA` is still a placeholder or does not match `git rev-parse HEAD`, STOP immediately and report `BLOCKED`.**
7. Perform writer preflight (`C:/Users/arane/.gemini/operationforge/repo/checklists/writer-preflight.md`) and verify local toolchain (`.NET SDK 8.0+`, `Node.js 20+` / `npm`, `Docker`, `pg_dump`).
8. Create branch `feat/dicopro-core-system` and execute Verticals `V1` through `V10` sequentially per `.forge/handoffs/001-dicopro-v1-full-build.md` and `.forge/ENGINEERING_PLAN.md`, producing **one build-and-test-verified commit per vertical**.
9. Run all required build, architecture-boundary, disposable PostgreSQL integration, golden workbook regression, `PdfPig` rendered-PDF byte, and frontend lint/typecheck/build validations; report actual exit codes, semantic-naming self-check, and honest `E0–E7` classifications (never fabricate passes or silently swap PostgreSQL tests for SQLite).
10. Return the complete structured Writer Report (with per-vertical commit SHAs and evidence table) and stop.
11. Do NOT edit `AGENTS.md`, `.forge/**`, or `docs/**`; do NOT commit/merge to `main`; do NOT self-accept.
