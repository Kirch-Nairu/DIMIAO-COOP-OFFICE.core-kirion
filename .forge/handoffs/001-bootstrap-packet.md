# KIRION Forge Bootstrap Packet — Code Writer `W-001`

> **Maintainer Note for Engineer Kirch:** Before pasting this packet into a fresh Code Writer conversation, merge `forge/nest-init` into `main` (or approve starting directly from `forge/nest-init`) and replace `<SUBSTITUTE_EXACT_40_CHAR_POST_NEST_SHA>` with the exact `git rev-parse HEAD` SHA.

---

- **ROLE:** `CODE WRITER` (`W-001`)
- **FORGE SOURCE:** `C:/Users/arane/.gemini/operationforge/repo` (`https://github.com/Kirjane/Operation-FORGE.kirion` @ `86238cd6eb86aafa9477535014fab3e46a5573c7`)
- **TARGET REPOSITORY:** `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc`
- **PROJECT NEST:** `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc/.forge` (`NEST-2 — Governed`)
- **TECHNICAL AUTHORITY:** Engineer Kirch Ivan Balite
- **CURRENT PHASE:** Phase 1 — Modular Monolith Foundation Scaffolding (`RISK-1`)

- **SOURCE BRANCH:** `main`
- **STARTING SHA:** `<SUBSTITUTE_EXACT_40_CHAR_POST_NEST_SHA>`
- **TARGET BRANCH:** `feat/foundation-modular-monolith`

## Handoff

Read and execute strictly within the bounded handoff file:
- `C:/Users/arane/.gemini/antigravity/scratch/dicopro-mpc/.forge/handoffs/001-foundation-modular-monolith.md`

## Startup procedure

1. Load KIRION Forge bootstrap (`C:/Users/arane/.gemini/operationforge/repo/BOOTSTRAP.md`) and `kirion-core` + `kirion-dispatch` (load only relevant stack/worker skills as needed).
2. Enter the `CODE WRITER` (`W-001`) role.
3. Read target repository `AGENTS.md`.
4. Read `.forge/SSOT_CURRENT.md`, `.forge/AUTHORITY.md`, `.forge/ARCHITECTURE.md`, and `.forge/GOVERNANCE.md`.
5. Read only ADRs relevant to `W-001`:
   - `.forge/decisions/ADR-0001-standalone-lan-deployment-and-packaging.md`
   - `.forge/decisions/ADR-0002-modular-monolith-tech-stack.md`
6. Verify repository, `SOURCE BRANCH`, clean working tree, and exact 40-character `STARTING SHA` (`git rev-parse HEAD`). **If `STARTING SHA` is still a placeholder or does not match, STOP immediately and report `BLOCKED`.**
7. Perform writer preflight (`C:/Users/arane/.gemini/operationforge/repo/checklists/writer-preflight.md`) and check local toolchain (`.NET SDK`, `Node.js/npm`, `Docker`).
8. Create branch `feat/foundation-modular-monolith` and execute ONLY the owned scope in `.forge/handoffs/001-foundation-modular-monolith.md`.
9. Run all required build, architecture-boundary test, and frontend lint/typecheck/build validations; report actual exit codes and honest `E0–E7` evidence classifications (never fabricate passes).
10. Commit cleanly on `feat/foundation-modular-monolith`, return the structured Writer Report, and stop.
11. Do NOT edit `AGENTS.md`, `.forge/**`, or `docs/**`; do NOT commit/merge to `main`; do NOT self-accept or start Phase 2.
