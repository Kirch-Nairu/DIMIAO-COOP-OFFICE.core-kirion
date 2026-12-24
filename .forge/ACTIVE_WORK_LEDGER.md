# Active Work Ledger

| WRITER_ID | ROLE | BRANCH | SOURCE_SHA | OWNERSHIP | DEPENDENCIES | STATUS | BLOCKERS | EXPECTED_INTEGRATION_ORDER |
|---|---|---|---|---|---|---|---|---|
| `M-001` | MAINTAINER | `forge/nest-init` | `6d96fdb1e176ee73b6581fa4d536295cb7e3e070` | `AGENTS.md`, `.forge/**` | None | `INTEGRATED` | None (merged to `main@78b534b372b40b7f932637b6e68a4490d338376d`) | 1 |
| `M-002` | MAINTAINER | `forge/plan-and-full-handoff` | `78b534b372b40b7f932637b6e68a4490d338376d` | `AGENTS.md`, `.forge/**` | `M-001` | `INTEGRATED` | None (merged to `main@676d5db449cb3e4f33eb2060292379c825bb9284`) | 2 |
| `W-001` | CODE WRITER | `feat/dicopro-core-system` | `676d5db449cb3e4f33eb2060292379c825bb9284` | Full v1 V1–V10 (`src/**`, `web/**`, `tests/**`, `ops/**`, root build) | `M-002` | `INTEGRATED` | Reworked by `W-002` & `W-003`; merged to `main@c276b6d9547cc1e4da6c107112498372b247da90` | 3 |
| `W-002` | CODE WRITER | `feat/dicopro-core-system` | `f31e5711bb13f33b92565e0d78a7796b6b6cf72a` | `RISK-4` rework, offline TOTP MFA, Dev CLI (`src/**`, `web/**`, `tests/**`, `ops/**`) | `W-001` | `INTEGRATED` | Finalized by `W-003`; merged to `main@c276b6d9547cc1e4da6c107112498372b247da90` | 4 |
| `W-003` | CODE WRITER | `feat/dicopro-core-system` | `92922c446639884af57970b5a07b4ce0178824bb` | Final surgical MFA/deadlock/Dev CLI rework (`66a9e68c`) | `W-002` | `INTEGRATED` | Accepted (`PASS` x2 + 35/35 PG16 tests); merged to `main@c276b6d9547cc1e4da6c107112498372b247da90` | 5 |

Allowed statuses: `PLANNED`, `ACTIVE`, `BLOCKED`, `CANDIDATE_READY`, `ACCEPTED`, `REJECTED`, `QUARANTINED`, `INTEGRATED`.
