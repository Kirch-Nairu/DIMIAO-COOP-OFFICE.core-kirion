# DiCoPro MPC — Engineering Plan, Implementation Verticals, Software Architecture & Systems Design

- **Project:** DiCoPro MPC — Digital Cooperative Management System
- **Authoritative Baseline:** `dicopro-mpc` @ `main` (`78b534b372b40b7f932637b6e68a4490d338376d`, `NEST-2 — Governed`)
- **Technical Authority:** Engineer Kirch Ivan Balite
- **Prepared By:** OperationForge Maintainer (`GLOBAL_SUPERVISED` / `L1_SUPERVISED`)
- **Locked Decision Basis:** [ADR-0001](decisions/ADR-0001-standalone-lan-deployment-and-packaging.md) through [ADR-0004](decisions/ADR-0004-accounting-lending-and-commercial-invariants.md) (D1–D12)

This master plan governs how DiCoPro MPC is engineered, verified, and built across 10 ordered vertical slices (`V1` through `V10`) without premature microservice complexity, floating-point drift, or operational-to-GL desynchronization.

---

## 1. Systems Design (Runtime, LAN Topology, Concurrency & Resilience)

### 1.1 Standalone Per-Building LAN Topology
Every cooperative office or branch building installs one self-contained local server on an office Windows PC/mini-PC (or Linux mini-server). Zero cloud dependencies exist on the operational critical path.

```mermaid
flowchart TD
    subgraph LAN["Cooperative Office LAN (No Internet Required)"]
        W1["Cashier Workstation\n(Browser)"]
        W2["Loan Officer Workstation\n(Browser)"]
        W3["Bookkeeper Workstation\n(Browser)"]
        W4["Branch Head / Audit\n(Browser)"]
    end

    subgraph HOST["Dedicated Office Server (Windows Service / Linux systemd)"]
        APP["DiCoPro.Host (ASP.NET Core Kestrel)\n- Static React/TS SPA Bundle\n- REST API (/api/v1/*)\n- 10 Modular Monolith Assemblies\n- Deterministic PDF Engine (QuestPDF)\n- Backup & Health Scheduler"]
        PG[("PostgreSQL 16\n127.0.0.1:5432 Only\n10 Logical Schemas\nWAL synchronous_commit=on")]
        DPAPI["Local Key Store\n(Windows DPAPI / External Keyfile)\nBackup AES-256-GCM Key"]
    end

    subgraph BACKUP["3-Tier Encrypted Backup Targets"]
        B1["Tier 1: Local Backup Folder\n(Rolling 30-day encrypted dumps)"]
        B2["Tier 2: Removable USB Drive\n(Daily office custodian swap)"]
        B3["Tier 3: Optional Offsite Cloud Sync\n(Async upload when ISP is up)"]
    end

    W1 -->|"LAN HTTP/HTTPS"| APP
    W2 -->|"LAN HTTP/HTTPS"| APP
    W3 -->|"LAN HTTP/HTTPS"| APP
    W4 -->|"LAN HTTP/HTTPS"| APP

    APP -->|"Loopback ACID Pool"| PG
    APP -.->|"Read Key Only"| DPAPI
    APP -->|"Scheduled Encrypted pg_dump"| B1
    APP -->|"USB Copy + SHA-256 Verify"| B2
    APP -.->|"Optional Best-Effort Sync"| B3
```

**Network & Host Hardening Invariants:**
- **PostgreSQL never listens on LAN (`listen_addresses = 'localhost'`):** Only `DiCoPro.Host` talks to Postgres via least-privilege app role (`dicopro_app`), while schema migrations run under a distinct migration role during startup/upgrade.
- **Append-Only DB Enforcement:** The `dicopro_app` database role is granted `INSERT, SELECT` only (explicit `REVOKE UPDATE, DELETE`) on `audit.audit_events`, `audit.pii_access_logs`, `accounting.journal_lines`, and posted subledger tables.
- **Brownout & Crash Durability (Rural Bohol Reality):** PostgreSQL runs with `fsync = on`, `full_page_writes = on`, and `synchronous_commit = on`. Every multi-module financial action commits inside a single ACID transaction so sudden power loss leaves either the complete operational + GL state or clean rollback — never half-posted cash or phantom loan disbursements.

### 1.2 Concurrency, Idempotency & Deadlock Prevention
Office Wi-Fi drops and double-clicks during Cashier collections or Loan Releases are guaranteed in real cooperative offices. We eliminate duplicate postings structurally:

1. **Mandatory Mutation Idempotency (`Idempotency-Key`):**
   - Every state-changing `POST` financial endpoint requires a client-generated UUID `Idempotency-Key` header.
   - Inside the **same ACID transaction**, `platform.idempotency_keys` inserts `(key, actor_user_id, endpoint, request_hash, response_status, response_body_jsonb)`.
   - Replaying the same key + hash returns the stored response cleanly without re-executing; reusing a key with a different payload hash returns `409 Conflict`.
2. **Canonical Row-Locking Order (`SELECT ... FOR UPDATE`):**
   - Concurrent mutations acquire row locks in strict deterministic order:
     1. `capital.capital_accounts` (ordered by `id`)
     2. `lending.loans` (ordered by `id`)
     3. `commercial.patronage_invoices` (ordered by `id`)
     4. `treasury.cash_bank_accounts` (ordered by `id`)
     5. `documents.serial_books` (ordered by `id`)
   - Enforcing one global lock order across all handlers prevents deadlocks mathematically under concurrent cashier + loan officer traffic.
3. **Strict Temporal Separation (`Asia/Manila` vs. UTC):**
   - Accounting/due dates (`business_date`, `due_date`, `effective_date`, `cut_off_date`) use `DateOnly` (`DATE` in PostgreSQL) evaluated in `Asia/Manila` (`UTC+8`).
   - Operational audit/confirmation timestamps (`recorded_at`, `approved_at`, `posted_at`, `reversed_at`) use `DateTimeOffset` (`TIMESTAMPTZ` in PostgreSQL, UTC).
   - `IBusinessClock` is injected everywhere — never `DateTime.Now` or `DateTime.Today` in domain code — making past-due aging and cut-off date tests 100% deterministic.

### 1.3 Security, Local Auth & RA 10173 Data Privacy Architecture
- **Local Identity:** Username + Argon2id password hashing (or PBKDF2 with per-user salt), progressive brute-force lockout, mandatory password change on first login, HTTP-only + `SameSite=Strict` cookie sessions stored server-side in `platform.sessions` with configurable idle timeout (default 15 min) and instant server-side revocation.
- **Role-Based & Dual-Control Enforcement:**
  - Roles: `Cashier`, `SalesClerk`, `LoanOfficer`, `Bookkeeper`, `BranchHead`, `AuditOversight`, `SystemAdmin`.
  - Maker-checker (`prepared_by_user_id != approved_by_user_id`) is enforced **both** in application command handlers **and** via PostgreSQL `CHECK` constraints (except when the explicit onboarding-locked `small_branch_override_enabled = true` flag applies to Tier 2 policies, which writes a mandatory `override_used = true` flag into `audit.audit_events`).
- **RA 10173 PII Protection:**
  - Member directory list views return masked contact/NCFRS fields (`09**-***-0001`) by default; viewing unmasked Member 360° PII or exporting member lists requires explicit `membership.pii.read` / `membership.export` permission and writes a row to `audit.pii_access_logs` (`actor_id`, `member_id` or `filter_scope`, `reason`, `timestamp`).
  - Exported PDFs/CSVs include footer watermarks (`Generated by <User> on <Timestamp> | CONFIDENTIAL — RA 10173`).

### 1.4 Encrypted Backup & Restore Pipeline
- Built-in `BackgroundService` scheduler inside `DiCoPro.Host` (configurable daily time, e.g., 17:30 PHT + manual "Backup Now" trigger for Branch Head/SystemAdmin).
- Pipeline: `pg_dump --format=custom --compress=6` -> compute SHA-256 -> encrypt stream with **AES-256-GCM** (random 96-bit nonce + auth tag) -> write `.dcbackup` + `.sha256` manifest atomically (`.tmp` rename) to Tier 1 Local Disk -> mirror to Tier 2 USB if mounted -> optional Tier 3 offsite upload if configured and online -> persist outcome in `audit.backup_runs`.
- **Restore Drill CLI/Tool (`DiCoPro.Host --verify-backup <file>`):** Decrypts, verifies SHA-256, restores into a temporary disposable database, runs `Trial Balance == 0` + schema health check, drops the temp DB, and logs a verified restore drill.

---

## 2. Software Architecture (Modular Monolith Internals)

### 2.1 Solution & Assembly Dependency Graph
Strict compile-time boundaries keep 10 cohesive domain modules clean without distributed-systems latency:

```mermaid
flowchart LR
    HOST["DiCoPro.Host\n(Composition Root + Minimal APIs + SPA + Worker)"]
    BB["DiCoPro.BuildingBlocks\n(Money, IBusinessClock, IUnitOfWork,\nIDomainEvent, IModuleInstaller)"]

    subgraph MODULES["Bounded Modules (src/Modules/<Name>/)"]
        M_C["DiCoPro.Modules.<Name>.Contracts\n(Commands, Queries, DTOs, Events)"]
        M_I["DiCoPro.Modules.<Name>\n(Domain, Application, EF Core Infra, Endpoints)"]
    end

    HOST --> M_I
    HOST --> M_C
    HOST --> BB
    M_I --> M_C
    M_I --> BB
    M_I -.->|"Cross-Module Calls ONLY via Contracts"| M_C
```

**Compile-Time & Automated Architecture Rules (`tests/DiCoPro.ArchitectureTests`):**
1. `DiCoPro.Modules.<A>` **MUST NEVER** reference `DiCoPro.Modules.<B>` (only `DiCoPro.Modules.<B>.Contracts` and `DiCoPro.BuildingBlocks`).
2. `*.Domain` namespaces have **zero** dependencies on ASP.NET Core, EF Core, Npgsql, or QuestPDF.
3. No `float` or `double` fields/properties permitted on any monetary, rate, quantity, or balance type across `Domain` and `Contracts` (enforced via automated reflection/architecture tests).
4. Every module owns a dedicated PostgreSQL schema and its own EF Core `DbContext` (`__ef_migrations_history` scoped per schema), sharing a single ambient `NpgsqlConnection` + `NpgsqlTransaction` orchestrated by `IUnitOfWork`.

### 2.2 Same-Transaction Atomic Operational-to-GL Pattern
For `LOAN-EX-001` (`₱10,000` principal, `3%` service charge = `₱300`, `0.5%` savings retention = `₱50`, Flat `2%/mo` × `6` mos) — the exact scenario that broke across 3 sheets in the V2 workbook:

```mermaid
sequenceDiagram
    actor BH as Branch Head / Cashier
    participant API as Lending Endpoint
    participant UOW as IUnitOfWork (PG ACID Tx)
    participant POL as PolicyRules.Contracts
    participant LEND as Lending.Domain
    participant CAP as CapitalDeposits.Contracts
    participant TR as Treasury.Contracts
    participant DOC as Documents.Contracts
    participant GL as AccountingGl.Contracts
    participant AUD as AuditPrivacy.Contracts

    BH->>API: POST /api/v1/loans/{id}/release (Idempotency-Key)
    API->>UOW: Begin Transaction + Check Idempotency
    API->>POL: GetActiveLoanPolicy(productId, businessDate)
    POL-->>API: PolicyVersion vN (Frozen Snapshot)
    API->>LEND: ReleaseLoan (NetProceeds = 10000 - 300 - 50 = 9650)\nGenerate 6-mo Exact Schedule (Final Residual)
    API->>CAP: CreditLoanRetention(memberId, +50.00, sourceLoanId)
    API->>TR: RecordLoanDisbursement(bankAccountId, -9650.00, cvRef)
    API->>DOC: ReserveAndBindSerials(PN, CV)
    API->>GL: PostAccountingEvent("LoanReleased", lines:\nDr 1100 LoansRec 10000 |\nCr 1030 Bank 9650, Cr FeeInc 300, Cr 2020 Savings 50)
    API->>AUD: AppendAuditEvent(actor, policyVersionId, before/after)
    API->>UOW: Commit Transaction (All-or-Nothing)
    UOW-->>BH: 200 OK (Loan + Schedule + JV Ref + Printable PDF URL)
```

- **Guaranteed Centavo Parity:** If any step fails (duplicate physical CV serial, inactive GL account, insufficient cash drawer balance if overdraft forbidden, maker == checker violation), PostgreSQL rolls back the entire transaction cleanly.
- **Branch Policy Posting Toggle:** By default `AccountingGl` marks operational journals `POSTED` immediately (keeping subledgers & Trial Balance 100% synchronized in real time). If a cooperative enables the Branch Policy toggle `stage_operational_journals_as_draft = true`, `AccountingGl` writes them as `DRAFT` into the Bookkeeper's End-of-Day Posting Queue while keeping operational-vs-draft-GL visibility explicit on the Dashboard.

### 2.3 Core Relational Data Model (PostgreSQL Schemas)

```mermaid
erDiagram
    PLATFORM_USERS ||--o{ POLICY_VERSIONS : "prepares / approves"
    POLICY_VERSIONS ||--o{ LOANS : "frozen snapshot at origination"
    MEMBERS ||--o{ CAPITAL_ACCOUNTS : "owns CBU & Savings"
    CAPITAL_ACCOUNTS ||--o{ CAPITAL_LEDGER_ENTRIES : "append-only"
    MEMBERS ||--o{ LOANS : "borrows"
    LOANS ||--o{ LOAN_SCHEDULE_VERSIONS : "original & restructured"
    LOAN_SCHEDULE_VERSIONS ||--o{ LOAN_INSTALLMENTS : "exact centavo rows"
    LOANS ||--o{ LOAN_PAYMENTS : "collects"
    LOAN_PAYMENTS ||--o{ LOAN_PAYMENT_ALLOCATIONS : "waterfall split"
    LOAN_INSTALLMENTS ||--o{ LOAN_PENALTY_REVIEWS : "manual review queue"
    LOANS ||--o{ LOAN_RESTRUCTURES : "Board Res + history"
    MEMBERS ||--o{ PATRONAGE_INVOICES : "purchases / trucking"
    PATRONAGE_INVOICES ||--o{ PATRONAGE_AR_SETTLEMENTS : "partial payments"
    CHART_OF_ACCOUNTS ||--|| CASH_BANK_ACCOUNTS : "1:1 GL binding"
    CHART_OF_ACCOUNTS ||--o{ JOURNAL_LINES : "double-entry"
    JOURNAL_ENTRIES ||--o{ JOURNAL_LINES : "Sum(Dr)=Sum(Cr)"
```

**Critical Schema Design Details (Closing All 8 Workbook Defects):**
- **`policy.policy_versions`:** `id`, `policy_domain` (`LOAN_PRODUCT`, `POSTING_RULE`, `APPROVAL_MATRIX`, `MIGS_RULE`, `CONTROLLED_LIST`, `CATALOG_PRICING`), `tier` (`TIER_1_OPERATIONAL` | `TIER_2_FINANCIAL`), `version_no`, `effective_from` (`DATE`), `status` (`DRAFT` | `PENDING_APPROVAL` | `ACTIVE` | `SUPERSEDED`), `board_resolution_ref`, `prepared_by`, `approved_by`, `small_branch_override_used`, `dry_run_passed_at`, `payload_jsonb`.
- **`lending.loans`:** Stores `policy_version_id` AND immutable `contract_policy_snapshot_jsonb` (exact rate, interest method `FLAT_ADD_ON` | `DIMINISHING_BALANCE`, service charge %, retention %, penalty clause, max restructures) + `principal_amount`, `total_scheduled_interest`, `service_charge_amount`, `retention_amount`, `net_proceeds_amount` (`CHECK (net_proceeds_amount = principal_amount - service_charge_amount - retention_amount)`).
- **`lending.loan_installments`:** `schedule_version_id`, `installment_no`, `due_date`, `principal_due`, `interest_due`, `principal_paid`, `interest_paid`, `penalty_assessed`, `penalty_paid`, `is_superseded`. Delinquency (`unpaid_due`, `days_past_due`) is strictly computed from `(principal_due - principal_paid) + (interest_due - interest_paid) + (penalty_assessed - penalty_paid) > 0 AND due_date < business_date AND NOT is_superseded` — immune to column shifts or manual text corruption.
- **`commercial.patronage_invoices`:** `invoice_no`, `member_id`, `business_date`, `total_amount`, `amount_paid`, `balance_due` (`CHECK (balance_due = total_amount - amount_paid AND balance_due >= 0)`), `payment_status` (`UNPAID` | `PARTIALLY_PAID` | `PAID` | `VOIDED`), `counts_for_patronage`.
- **`accounting.journal_entries` & `journal_lines`:** `status` (`DRAFT` | `POSTED` | `REVERSED`), `reverses_journal_entry_id`, `source_module`, `source_event_type`, `source_event_id` (unique per event + non-reversed), `debit NUMERIC(14,2)`, `credit NUMERIC(14,2)`. DB check/trigger + posting service guarantee every `POSTED` journal entry has `SUM(debit) = SUM(credit) > 0`.
- **`treasury.cash_bank_accounts`:** Concrete entity (`account_name`, `account_kind`, `bank_name`, `masked_account_number`, `gl_account_id` unique FK to `accounting.chart_of_accounts`). Inter-account transfers (`treasury.inter_account_transfers`) debit destination `gl_account_id` and credit source `gl_account_id` cleanly — never booked as income or expense, and automatically updating both drawer/bank balances.

### 2.4 Guided Onboarding & Opening Balance Lock State Machine

```mermaid
stateDiagram-v2
    [*] --> STEP1_OFFICE_PROFILE
    STEP1_OFFICE_PROFILE --> STEP2_MODULES: Save Coop/Branch & ID Pattern
    STEP2_MODULES --> STEP3_POLICY_SEED: Activate Lines of Business
    STEP3_POLICY_SEED --> STEP4_COA_POSTING: Seed DiCoPro Baseline or Custom (Dry-Run OK)
    STEP4_COA_POSTING --> STEP5_STAFF_ROLES: Load CDA MC 2022-24 / Legacy 4-Digit + Verify Posting Rules
    STEP5_STAFF_ROLES --> STEP6A_PILOT_IMPORT: Create Staff + Maker-Checker Limits
    STEP6A_PILOT_IMPORT --> STEP6B_CUTOFF_IMPORT: Import 10-20 Pilot Members + Paper Ledger Sign-Off
    STEP6B_CUTOFF_IMPORT --> STEP6C_PARITY_LOCK: Import Full Roster + Opening CBU/Sav/Loans/Cash/Bank
    STEP6C_PARITY_LOCK --> LIVE_OPERATIONS: HARD GATE (TB=0 AND All Subledger=GL Parity PASS + Dual Sign-Off)
```

Daily operational posting endpoints (`ReleaseLoan`, `RecordLoanPayment`, `RecordSale`, `RecordCbuTransaction`) are middleware-gated by `platform.onboarding_state == LIVE_OPERATIONS` (except explicitly sandboxed Pilot rehearsal rows inside `STEP6A_PILOT_IMPORT`, which are cleanly reset or promoted before `STEP6B`).

### 2.5 Frontend SPA Architecture (`web/`)
- **Stack:** React + TypeScript (strict) + Vite + Tailwind CSS + TanStack Query + React Hook Form + Zod + React Router.
- **Structure:** Feature-sliced (`web/src/app/`, `web/src/shared/`, `web/src/features/{onboarding,policy,membership,capital,lending,commercial,treasury,accounting,documents,audit}/`).
- **Financial UX Rules:**
  - **No optimistic UI updates on money mutations:** Generate one UUID `Idempotency-Key` per user submit intent, lock submit button while in flight, and render persisted server receipt/JV numbers only after HTTP `200/201`.
  - **Keyboard-first Cashier & Loan Officer UX:** Fast Member ID (`DCP-0001`) / name lookup, clear centavo previews (`Principal`, `Service Charge`, `Savings Retention`, `Net Cash Released`) before clicking Confirm, and inline Dry-Run Dr/Cr preview inside the Branch-Head Policy Dashboard.
  - **LAN Connectivity Banner:** Polls `/api/v1/health` lightly; displays an immediate banner if the office LAN server becomes unreachable.

---

## 3. Implementation Verticals & Ordered Delivery Sequence (`V1`–`V10`)

Every vertical is built in strict dependency order, with **one clean, build-and-test-verified commit per vertical** before advancing to the next:

| Vertical | Risk Class | Modules & Owned Surface | Dependencies | Deliverable & Observable Proof |
|---|---|---|---|---|
| **V1** | `RISK-1` | Solution scaffold, `BuildingBlocks` (`Money`, `IBusinessClock`, `IUnitOfWork`, `IDomainEvent`, `IModuleInstaller`), 10 module skeletons, `Host` (`/api/v1/health`), `web/` shell, Docker Postgres, `ArchitectureTests` | Baseline `main` | `dotnet build`, `dotnet test` (boundary & no-float tests pass), `web` lint/typecheck/build pass. |
| **V2** | `RISK-3` | `PlatformTenancy` (Office profile, Local Auth/Argon2id-or-PBKDF2, RBAC, Sessions, Idempotency middleware, Onboarding Steps 1–2) + `AuditPrivacy` (append-only audit + PII log core) | V1 | Login/logout/idle-timeout/lockout tests, denied-role negative tests, idempotency replay proof, append-only DB role/guard verification on audit tables. |
| **V3** | `RISK-3` | `PolicyRules` (Tier 1 unilateral vs. Tier 2 dual-controlled effective-dated versioning, Board Res Ref, Small-Branch Override flag, Controlled Lists, Approval Thresholds, Dry-Run Simulator UI) + Onboarding Step 3 | V2 | Positive/negative maker==checker tests, dry-run rejection of invalid/unbalanced rules, immutable version N->N+1->N+2 rollback proof. |
| **V4** | `RISK-4` | `AccountingGl` (CDA MC 2022-24 5-digit & Extended Legacy 4-digit presets, Posting Rule Engine, Atomic Auto-Post + Draft/Post/Reversal queue, Trial Balance, Subledger Parity Framework) + `Treasury` (`cash_bank_accounts` 1:1 COA binding, Cash Receipts/Disbursements, Inter-Account Transfers) + Onboarding Step 4 | V3 | Disposable PG tests: `BANK-EX-001/002` ₱4,500 transfer updates both Cash & Bank accurately, unbalanced JV rejected by DB/domain, reversal-only immutability, Trial Balance == 0. |
| **V5** | `RISK-3` | `Membership` (Member Directory `DCP-0001`, NCFRS/Coconut/Rice/Farm profiling, Seminars & Trainings, Activities/GA, RA 10173 PII masking + access log, Member 360° & MIGS advisory dashboard) | V2, V3 | Duplicate Member ID rejected, masked vs. unmasked PII RBAC tests + `pii_access_logs` row verification, MIGS rule evaluation tests. |
| **V6** | `RISK-4` | `CapitalDeposits` (CBU Share Capital & Savings Accounts, Deposits/Withdrawals/Adjustments, Atomic GL + Treasury posting, Subledger-to-GL parity assertion) | V4 | Overdraft withdrawal blocked, maker-checker approval respected, `GL CBU == Sum(CBU Subledger)` & `GL Savings == Sum(Savings Subledger)` verified to the centavo under concurrent deposits. |
| **V7** | `RISK-4` | `Lending` Core (Applications, Credit Approvals, Atomic Release with frozen `contract_policy_snapshot`, Net Proceeds = `P - SC - Sav`, Auto-Credit Savings Retention, Flat Add-On & Diminishing Balance Schedule Engine w/ final-installment residual, Payment Collection + Configurable Waterfall) | V4, V5, V6 | Golden workbook regression tests (`LOAN-EX-001`: Net ₱9,650 + Savings +₱50 + SC ₱300 + exact 6-month principal sum ₱10,000.00), non-retroactive policy edit proof, concurrent double-payment lock test. |
| **V8** | `RISK-4` | `Lending` Servicing (Derived Delinquency & Past-Due Monitor, Loan Officer Manual Penalty Review Queue + Dual-Approved Waivers, Immutable Loan Restructures w/ `Board Resolution Ref` & Superseded Schedules) | V7 | `SCH-EX-006` regression (delinquency derived purely from unpaid due + date, never text), zero auto-penalty without Loan Officer approval, restructure interest base verified on full remaining balance + original schedule preserved as superseded. |
| **V9** | `RISK-4` | `CommercialPatronage` (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, Custom Catalog, Cash + Partial-Payment AR & Settlement Ledger, Patronage Accrual + loan-interest patronage toggle) + `Documents` (QuestPDF A4/Half-Letter Payment Slip, Cash Voucher, Loan Disclosure & Schedule, Member SOA, Trial Balance + Physical BIR OR/CV/PN Serial Registry & Deduplication) | V4, V5, V7 | `PAT-EX-005` partial payment AR tracking + settlement parity (`GL Trade AR == Open AR`), duplicate physical OR/CV blocked, **real rendered PDF byte verification** (`PdfPig` parsed totals & labels match persisted DB rows to the centavo). |
| **V10** | `RISK-4` | Hybrid Cut-Off Migration Wizard (Downloadable Excel/CSV Templates + Strict Validator catching column shifts/duplicate IDs/ORs + 10–20 Member Pilot Sign-Off Gate + Full ~773 Cut-Off Import + Opening Balance Lock `TB == 0` & Full Parity Gate) + Windows Native Service Installer scripts + Scheduled AES-256-GCM Encrypted `pg_dump` Backup & Restore-Drill Verification | V6, V8, V9 | Shifted-column CSV rejected with row/column diagnostic, live operations blocked prior to Opening Balance Lock, full 773-member synthetic cut-off passes `TB == 0` + 5-way subledger parity, real encrypted backup + restore drill verified end-to-end. |

---

## 4. Engineering Approach & Verification Discipline

### 4.1 Testing Pyramid (Honest Evidence, Zero Mocks for Financial Invariants)
1. **Architecture & Pure Domain Unit Tests (`xUnit` + `NetArchTest`):**
   - Module isolation rules, no `float`/`double` money types, Flat Add-On & Diminishing Balance schedule math (edge terms: 1, 3, 6, 12, 24, 36 months; awkward principals like `₱10,000 / 6` and `₱5,000 / 6`), payment waterfall splits, MIGS rule evaluation.
2. **Disposable PostgreSQL Integration Tests (`Testcontainers` / Local PG):**
   - Mandatory for every `RISK-3` and `RISK-4` vertical — **never** substitute SQLite for PostgreSQL transactional/locking tests.
   - Every financial workflow proves the **6-Path Matrix**:
     1. Positive happy path (operational subledger + GL lines + Trial Balance + Audit row)
     2. Unauthorized role denied (`403`, zero persisted side effects)
     3. Maker == Checker self-approval denied (`403`/DB constraint)
     4. Duplicate `Idempotency-Key` replay (exact idempotent result, zero duplicate ledger rows)
     5. Concurrent race (`Task.WhenAll` double withdrawal / double loan payment -> exact locking, zero negative balance or over-allocation)
     6. Restart / migration forward-compatibility check from clean DB
3. **Golden Workbook Defect Regression Suite:**
   - Dedicated regression test fixture encoding every anomaly audited in [dicopro-mpc-v2-workbook-export.csv](../docs/source/dicopro-mpc-v2-workbook-export.csv) (`LOAN-EX-001..005` net proceeds & 6-month principal conservation, `LOAN-EX-004`/`REST-EX-001` restructure interest base, `SCH-EX-006` derived arrears, `BANK-EX-001/002` transfer symmetry, `PAT-EX-005` partial AR balance, CBU/Savings GL sync).
4. **Real Rendered Document & Browser E2E Tests:**
   - **PDF Verification (V9):** Parse generated QuestPDF bytes (`PdfPig`) and assert exact member name, OR/CV/PN serials, principal/interest/fee/retention/net-proceeds totals, and pagination match persisted DB rows.
   - **Browser QA (Playwright):** Critical end-to-end journeys (Onboarding Pilot -> Opening Balance Lock -> Branch Head Policy Version Publish -> Loan Release -> Cashier Collection -> Loan Officer Manual Penalty Review -> Bookkeeper Trial Balance Parity).
