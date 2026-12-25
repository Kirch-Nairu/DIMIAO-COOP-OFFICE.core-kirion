# Active Work Ledger

| WRITER_ID | ROLE | BRANCH | SOURCE_SHA | OWNERSHIP | DEPENDENCIES | STATUS | BLOCKERS | EXPECTED_INTEGRATION_ORDER |
|---|---|---|---|---|---|---|---|---|
| `M-001` | MAINTAINER | `forge/nest-init` | `6d96fdb1e176ee73b6581fa4d536295cb7e3e070` | `AGENTS.md`, `.forge/**` | None | `INTEGRATED` | None (merged `main@78b534b3`) | 1 |
| `M-002` | MAINTAINER | `forge/plan-and-full-handoff` | `78b534b372b40b7f932637b6e68a4490d338376d` | `AGENTS.md`, `.forge/**` | `M-001` | `INTEGRATED` | None (merged `main@676d5db4`) | 2 |
| `W-001` | CODE WRITER | `feat/dicopro-core-system` | `676d5db449cb3e4f33eb2060292379c825bb9284` | Full v1 V1–V10 (`src/**`, `web/**`, `tests/**`, `ops/**`) | `M-002` | `INTEGRATED` | Reworked by `W-002`/`W-003`; merged `main@c276b6d9` | 3 |
| `W-002` | CODE WRITER | `feat/dicopro-core-system` | `f31e5711bb13f33b92565e0d78a7796b6b6cf72a` | `RISK-4` hardening, offline TOTP MFA, Dev CLI | `W-001` | `INTEGRATED` | Finalized by `W-003`; merged `main@c276b6d9` | 4 |
| `W-003` | CODE WRITER | `feat/dicopro-core-system` | `92922c446639884af57970b5a07b4ce0178824bb` | Final surgical MFA/deadlock/Dev CLI rework (`66a9e68c`) | `W-002` | `INTEGRATED` | Accepted (`PASS` x2 + 35/35 PG16); merged `main@c276b6d9` | 5 |
| `W-004` | CODE WRITER | `feat/cooperative-ux-overhaul` | `c97c74fe055244723f91900242e4ad48e44bddaf` | Cooperative Office UX Overhaul + 2 read-only RBAC endpoints (`051a2750`) | `W-003` | `INTEGRATED` | Finalized by `W-005`; merged `main@774c3caf` | 6 |
| `W-005` | CODE WRITER | `feat/cooperative-ux-overhaul` | `051a275077d254492edfccf2055199ce8daa3de9` | Frontend Architecture Conformance & RBAC/Sign-In Polish (`6a50e203`) | `W-004` | `INTEGRATED` | Accepted (`PASS` + 36/36 PG16 + Live Multi-Role Browser UAT); merged `main@774c3caf` | 7 |
| `W-006` | CODE WRITER | `feat/pre-production-completeness` | `a778814d2710003a68c031669833812c4db0823f` | Pre-Production Completeness `M1`–`M4` (`9fac370d`) | `W-005` | `INTEGRATED` | Reworked by `W-007`; merged `main@2614a4c6` | 8 |
| `W-007` | CODE WRITER | `feat/pre-production-completeness` | `9fac370d4f35cb863a62c1ff70e488d42846b0c4` | `RISK-4` parity/privilege/RBAC hardening (`80049998`) + live UAT progressive onboarding, PDF download, password-confirmed PII & sequence sync (`f8de8b60`) | `W-006` | `INTEGRATED` | Accepted (`PASS` x2 + 49/49 PG16 + 5-Role Business Day Simulation); merged `main@2614a4c6` | 9 |

Allowed statuses: `PLANNED`, `ACTIVE`, `BLOCKED`, `CANDIDATE_READY`, `ACCEPTED`, `REJECTED`, `QUARANTINED`, `INTEGRATED`.
