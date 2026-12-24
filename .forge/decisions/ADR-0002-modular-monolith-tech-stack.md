# ADR-0002: Modular Monolith Tech Stack & Printable Document Strategy

- **STATUS:** `ACCEPTED`
- **DATE:** 2026-12-24
- **OWNER:** Engineer Kirch Ivan Balite (Technical Authority)
- **SUPERSEDES:** None
- **SUPERSEDED_BY:** None

## Context

A cooperative management system installed standalone per office building must be easy to deploy on Windows office servers, mathematically exact for financial ledgers, cleanly modularized across 10 functional areas without microservice operational sprawl, and capable of producing deterministic printable receipts, vouchers, loan disclosures, amortization schedules, and statements of account alongside BIR pre-numbered physical Official Receipts (ORs) and Cash Vouchers (CVs).

## Decision

1. **Backend & Runtime (D3):** **ASP.NET Core (.NET C#)** compiled as a single deployable Modular Monolith host (`DiCoPro.Host`) capable of running natively as a Windows Service (or Linux systemd/Docker container). Native 128-bit `decimal` arithmetic is mandatory for all monetary and interest calculations.
2. **Database (D3):** **PostgreSQL** single ACID instance partitioned into per-module logical schemas (`platform`, `policy`, `membership`, `capital`, `lending`, `commercial`, `treasury`, `accounting`, `audit`, `documents`), using `NUMERIC(14,2)` for currency and distinct `DateOnly` (`Asia/Manila`) vs. UTC `DateTimeOffset` columns.
3. **Frontend (D3):** **React + TypeScript SPA** (`web/`) bundled and served statically by `DiCoPro.Host` on the same LAN origin (zero separate Node runtime required on cooperative office PCs).
4. **Module Isolation:** 10 bounded C# module assemblies communicating only via explicit `*.Contracts` interfaces and in-process transactional domain events executed within the same PostgreSQL ACID transaction. Automated architecture tests enforce module boundaries in CI/local validation.
5. **Printable Documents & Physical OR/CV Controls (D10):** Deterministic server-side **A4 / Half-Letter PDF** generation (no headless browser runtime dependency on office servers) for Payment Receipt/Slips, Cash Vouchers, Loan Release Disclosures & Amortization Schedules, Member Statements of Account, and Trial Balances. The `Documents` module generates unique sequential internal transaction references and optionally records/deduplicates physical BIR pre-numbered OR, CV, and Promissory Note serial numbers.

## Consequences

- **Positive:** Single-service Windows deployment; compile-time financial precision and module boundary enforcement; zero browser-print layout drift; full auditability of physical OR/CV serials.
- **Tradeoffs:** Two languages across backend (C#) and frontend (TypeScript); ESC/POS 58mm/80mm thermal slip drivers are explicitly deferred to Phase 2.

## Alternatives considered

- **Laravel (PHP) + Inertia:** Viable web velocity, rejected in favor of single self-contained native Windows Service deployment and native 128-bit `decimal` math.
- **Node/TypeScript Full-Stack:** Rejected due to IEEE-754 number footguns and heavier local runtime dependency on Windows office PCs.
- **Browser-only print / headless Chrome PDF:** Rejected because browser print varies across office workstations and headless Chrome bloats offline installers.

## Evidence / references

- [.forge/ARCHITECTURE.md](../ARCHITECTURE.md)
- Grill Decisions D3, D10 locked with Engineer Kirch Ivan Balite (2026-12-24)
