# ADR-0001: Standalone Per-Building LAN Deployment, Packaging & Backup

- **STATUS:** `ACCEPTED`
- **DATE:** 2026-12-24
- **OWNER:** Engineer Kirch Ivan Balite (Technical Authority)
- **SUPERSEDES:** None
- **SUPERSEDED_BY:** None

## Context

DiCoPro MPC operates in Dimiao, Bohol, Philippines (~773 members, 1,200 capacity) with intermittent rural internet connectivity and multiple concurrent office staff (Cashier, Loan Officer, Bookkeeper, Sales Clerk, Branch Head). The V2 Excel workbook explicitly struggled with "ONE MASTER COPY" fragility, unsafe shared network folders, and manual daily backups. Moreover, the product model is a **standalone installable cooperative system** deployed per cooperative office or branch building — not a multi-tenant cloud SaaS.

## Decision

1. **Standalone Per-Building Deployment (D1):** Each cooperative office or branch building runs its own isolated standalone installation configured through the Guided Cooperative Onboarding Wizard. No multi-tenant SaaS provisioning or billing layer will be built in v1.
2. **Local Office Server on LAN (D2):** One office PC or mini-server hosts the web application and PostgreSQL database on the office LAN. Staff connect concurrently via standard web browsers on office machines with **zero internet dependency** during daily operations.
3. **Windows-First Native Service Packaging & Local Auth (D12):** Package as a Windows-first native service installer + local PostgreSQL service (with Docker Compose provided for developer environments and Linux mini-PCs). Authentication is 100% local (Argon2id/PBKDF2, RBAC, idle session timeout, zero cloud identity dependency) with RA 10173 PII masking and access/export audit trails.
4. **Automated Encrypted Backups (D2, D12):** Build a scheduled backup worker inside the host service executing compressed `pg_dump` encrypted with AES-256-GCM to local disk, optional removable USB drive, and optional encrypted offsite cloud sync when connectivity is available, with checksum verification and audit logging.

## Consequences

- **Positive:** Immunity to rural ISP outages; true ACID concurrent multi-user office operations; simple per-branch installation and data sovereignty; strong RA 10173 privacy isolation per office.
- **Tradeoffs:** Multi-branch HQ consolidation is out of scope for real-time sync in v1 (handled via structured exports if added later); office hardware needs reliable UPS power + verified USB/offsite backup discipline.

## Alternatives considered

- **Multi-tenant cloud SaaS:** Rejected for v1 because rural Bohol internet outages would halt cashier/lending operations and the product is sold/installed per building.
- **Single-machine desktop app / SQLite:** Rejected because Cashiers, Loan Officers, Bookkeepers, and Branch Heads must work concurrently with strict row-level financial locking.
- **Docker-only production packaging:** Rejected as primary target because non-technical cooperative office Windows PCs run native Windows Services more reliably than Docker Desktop.

## Evidence / references

- [docs/discovery/WORKBOOK_DIGEST.md](../../docs/discovery/WORKBOOK_DIGEST.md) ("ONE MASTER COPY", "MULTI-USER EDITING", "PRIVACY")
- Grill Decisions D1, D2, D12 locked with Engineer Kirch Ivan Balite (2026-12-24)
