# DiCoPro MPC — Digital Cooperative Management System (v1)

A standalone, offline-first **Local Office LAN Modular Monolith** built for Philippine agricultural multi-purpose cooperatives (starting with **DiCoPro MPC — Dimiao, Bohol**).

- **Stack:** ASP.NET Core (`.NET 10`, C# 128-bit `decimal`) + **PostgreSQL 16** (`NUMERIC(14,2)`, 10 logical schemas) + **React 19 / TypeScript / Tailwind CSS** SPA served on the same LAN origin.
- **Core Capabilities (v1):**
  - **Cooperative Office Dashboard** — Live KPIs (Members / NCFRS / Coconut & Rice, Cash & Bank, CBU & Savings, Active Loans, Past-Due Arrears, Trial Balance `₱0.00` & 5-Way Subledger Parity) and actionable pending approval queues.
  - **Guided Onboarding & Hybrid Cut-Off Migration Wizard** — 6-step office setup, downloadable RFC-4180 `.csv` templates, dry-run validation, mandatory **10–20 Member Pilot Sign-Off**, full ~773-member cut-off import, and dual-controlled **Opening Balance Lock** (`TB == 0` + 5-way subledger parity gate).
  - **Tiered Branch-Head Policy Engine** — Versioned, effective-dated rules with live `₱10,000` Dry-Run Simulator, `Board Resolution Ref`, dual sign-off on Tier 2 financial rules, immutable rollback, and frozen loan contract snapshots (active Promissory Notes are never altered retroactively).
  - **Membership & Member 360°** — Permanent Member IDs (`DCP-0001`), NCFRS/Agri profiling, Seminars & Governance Activities, server-computed MIGS advisory, and **RA 10173 Data Privacy Act** default PII masking + audited reveal log.
  - **Capital & Deposits (CBU & Savings)** — Append-only ledgers, overdraft locking (`SELECT ... FOR UPDATE`), maker-checker withdrawal approvals, and atomic GL + Treasury posting.
  - **Credit & Lending** — Flat Add-On & Diminishing Balance schedules (final-installment centavo residual), atomic Net Proceeds (`Principal − Service Charge − Savings/CBU Retention`) with automatic Savings/CBU subledger credit, chronological payment waterfall, derived Past-Due Monitor, **Manual Penalty Review Queue** (zero silent auto-penalties), and immutable Restructures.
  - **Commercial Trading & Trade AR** — Catalog (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, custom items), member patronage linking, cash/credit/partial-payment invoicing, and Trade AR settlements.
  - **Cash, Treasury & Double-Entry Accounting** — Concrete `cash_bank_accounts` bound 1:1 to **CDA MC 2022-24 (5-digit)** (with Legacy 4-digit bridge), Cash Receipts/Disbursements, Inter-Account Bank Transfers, Manual Draft JVs, Reversals, and continuous 5-way Subledger-to-GL Parity.
  - **Official Server-Rendered PDFs & BIR Serial Registry** — Deterministic A4/Half-Letter PDFs (Payment Slip, Cash Voucher, Loan Disclosure & Amortization Schedule, Member Statement of Account, Trial Balance) with RA 10173 attribution watermarks and physical BIR OR/SI/CV/PN serial deduplication.
  - **Local Security, Offline TOTP MFA & Encrypted Backups** — PBKDF2-SHA512 (`210,000` iterations), 5-attempt 15-minute lockout, forced initial password rotation, **100% offline Google Authenticator RFC 6238 TOTP MFA** (scannable offline QR code + 8 single-use recovery codes), append-only PostgreSQL audit logs (`REVOKE UPDATE, DELETE`), and scheduled **AES-256-GCM encrypted `pg_dump`** backups + restore drills.

---

## 1. Quick Local Development Run

### Prerequisites
- `.NET 10 SDK` (`dotnet --info`)
- `Node.js 20+` & `npm`
- **PostgreSQL 16** (local service, isolated `pg_ctl`/`postgres.exe` cluster, or `docker compose up -d postgres`)

### Configure Environment
Copy `.env.example` to `.env` (never commit `.env` to Git) and configure your local PostgreSQL 16 connection strings and a 32-byte Base64 backup key:

```powershell
# Generate a cryptographically secure 32-byte Base64 AES-256-GCM backup key in PowerShell:
[Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
```

### Seed a Live Cooperative Dev Database (`Development` Only)
`ops/dev-cli.ps1` is strictly gated to `ASPNETCORE_ENVIRONMENT=Development` and refuses mutating commands on non-loopback hosts or Staging/Production environments:

```powershell
# Build frontend into src/DiCoPro.Host/wwwroot and build .NET solution
npm --prefix web install
npm --prefix web run build
dotnet build DiCoPro.sln

# Seed 25 members, 6 loans, CDA MC 2022-24 COA, Cash/Bank accounts, and lock LIVE_OPERATIONS
.\ops\dev-cli.ps1 seed-live -Members 25

# Check live database & 5-way subledger parity status
.\ops\dev-cli.ps1 status

# Start the local web server on http://127.0.0.1:5080
dotnet run --project src/DiCoPro.Host --no-build --no-launch-profile
```

**Dev Seed Accounts (Password: `DevPassword123!`):**
- `branchhead` (`BranchHead`)
- `bookkeeper` (`Bookkeeper`)
- `loanofficer` (`LoanOfficer`)
- `cashier` (`Cashier`)
- `salesclerk` (`SalesClerk`)

---

## 2. Production Office Server Installation (Windows Service on LAN)

Each cooperative office or branch runs one standalone installation on a dedicated office Windows PC/mini-PC connected to the office LAN (zero internet required):

1. **Install PostgreSQL 16** on the office PC bound strictly to loopback (`listen_addresses = 'localhost'`). Create the `dicopro_mpc` database (`OWNER postgres`) and least-privilege `dicopro_app` login role (`GRANT CONNECT ON DATABASE dicopro_mpc TO dicopro_app;`).
2. **Build & Publish Self-Contained Package:**
   ```powershell
   npm --prefix web ci
   npm --prefix web run build
   dotnet publish src/DiCoPro.Host/DiCoPro.Host.csproj -c Release -r win-x64 --self-contained true -o C:\DiCoProMPC
   ```
3. **Create `C:\DiCoProMPC\.env`** (based on `.env.example`) with:
   - `ASPNETCORE_ENVIRONMENT=Production`
   - `ASPNETCORE_URLS=http://0.0.0.0:5080`
   - `DICOPRO_DB_MIGRATION_CONNECTION` (owner/migration credentials)
   - `DICOPRO_DB_APP_CONNECTION` (least-privilege `dicopro_app` credentials)
   - `DICOPRO_BACKUP_LOCAL_DIR` (e.g., `C:\DiCoProMPC\Backups`) + optional `DICOPRO_BACKUP_USB_DIR`
   - `DICOPRO_BACKUP_KEY_BASE64` (fresh random 32-byte Base64 key — **store a printed/offline copy securely in the cooperative vault!**)
4. **Install & Start the Windows Service (Elevated PowerShell):**
   ```powershell
   .\ops\windows-service\install-service.ps1 -InstallDir C:\DiCoProMPC -Port 5080
   ```
5. **First-Time Cooperative Setup:**
   - Open `http://<office-server-ip>:5080` from any office browser.
   - Create the initial **Branch Head** administrator account and enable **Offline Google Authenticator (TOTP MFA)** under **Security & MFA**.
   - Follow the **6-Step Guided Setup & Cut-Off Migration Wizard**: Office Profile → Modules → Policy Baseline → CDA MC 2022-24 COA & Cash/Bank → Staff Accounts → **10–20 Member Pilot & Sign-Off** → Full Cut-Off Import → **Opening Balance Lock** (`TB == 0.00` + 5/5 Subledger Parity).

---

## 3. Encrypted Backup & Restore Verification Drill

Daily automated AES-256-GCM encrypted `pg_dump` backups run inside `DiCoPro.Host` and can also be triggered or verified from **Backups & Setup** (`/admin/system`) or the command line:

```powershell
# Verify an encrypted .dcbackup archive by decrypting & restoring into a disposable PostgreSQL 16 DB
.\ops\windows-service\backup-restore-drill.ps1 -InstallDir C:\DiCoProMPC -BackupFileName dicopro-20261225-173000-xxxx.dcbackup
```

---

## 4. Verification & Test Suite

```powershell
# Frontend quality & production bundle
npm --prefix web run lint
npm --prefix web run typecheck
npm --prefix web run build

# Backend build & full 36-test suite (6 Architecture + 9 Unit + 21 native PostgreSQL 16 Integration)
dotnet build DiCoPro.sln --no-incremental -v minimal
dotnet test DiCoPro.sln --no-build --verbosity normal
```

---

## 5. Project Documentation & Governance

- [AGENTS.md](AGENTS.md) — Repository invariants, boundaries, and security rules
- [.forge/ARCHITECTURE.md](.forge/ARCHITECTURE.md) — 10-module Modular Monolith backend architecture
- [.forge/FRONTEND_ARCHITECTURE.md](.forge/FRONTEND_ARCHITECTURE.md) — Frontend architecture, design system, role matrix, and user flows
- [.forge/ENGINEERING_PLAN.md](.forge/ENGINEERING_PLAN.md) — Systems design, schema blueprint, and verification strategy
- [.forge/decisions/](.forge/decisions/) — Accepted Architecture Decision Records (`ADR-0001`–`ADR-0004`)
- [.forge/evidence/acceptance/](.forge/evidence/acceptance/) — Formal Acceptance Reports (`v1 Core` & `v1 UX Overhaul`)
