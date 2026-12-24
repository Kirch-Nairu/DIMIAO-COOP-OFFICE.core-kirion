# DiCoPro MPC — Frontend Design Architecture, Design System & User Flows

- **STATUS:** `ACCEPTED` (Implemented, independently reviewed `PASS`, live-browser verified across `BranchHead`, `Bookkeeper`, and `SalesClerk`, and promoted to `main@774c3caf3218fff18d0b536607862bdadcb9a6f7`)
- **Frontend Stack (`web/package.json`):** React `19.1.1`, TypeScript (strict), Vite `7.3.8`, Tailwind CSS `4.1.13`, TanStack Query `5.89.0`, React Router `7.9.1`, `lucide-react` `0.544.0`, `qrcode` (100% offline browser QR DataURL generation).
- **Runtime Delivery:** Static SPA compiled into `src/DiCoPro.Host/wwwroot` and served on the same office LAN origin (`http://<office-pc>:5080`) by ASP.NET Core — zero external CDN, zero external fonts, zero internet dependency.

---

## 1. Frontend Software Architecture (`web/src/**`)

```text
web/src/
├── main.tsx                                   # React 19 root mount
├── index.css                                  # Tailwind v4 + CSS tokens + tabular-nums + reduced-motion
├── app/
│   └── App.tsx                                # QueryClientProvider, BrowserRouter, AuthGate, Role-Aware Sidebar Shell, Route Guards
├── shared/
│   ├── apiClient.ts                           # Credentialed fetch wrapper, ApiClientError, PHP currency formatter,
│   │                                          # LAN-safe UUID v4 Idempotency-Key, Asia/Manila clock, POST PDF Blob opener
│   ├── coopLabels.ts                          # Role constants/RBAC helpers, plain-English cooperative status/domain formatters
│   └── components.tsx                         # StatusBadge, NoticeBanner, EmptyState, SlideOverDrawer, ModalDialog
└── features/
    ├── dashboard/DashboardPage.tsx            # '/' — Cooperative Office Dashboard (KPIs, Pending Queues, Quick Actions, Activity)
    ├── membership/MembershipPage.tsx          # '/members' — Member Directory, Registration, Member 360° Drawer + PII Reveal + MIGS
    ├── capital/CapitalDepositsPage.tsx        # '/capital' — Member CBU/Savings Balances, Deposit, Withdrawal Request & Approval Queue
    ├── lending/LendingPage.tsx                # '/lending' — Loan Register, Loan Detail/Schedule/Restructure Drawer, Past-Due, Penalties
    ├── commercial/CommercialDocumentsPage.tsx # '/commercial' — Trading Catalog, Member/Walk-In Billing, Partial-AR Settlement
    ├── treasury/TreasuryPage.tsx              # '/treasury' — Cash/Bank Cards, Receipts, Disbursements, Transfers, Slip/Voucher PDFs
    ├── accounting/AccountingPage.tsx          # '/accounting' — 5-Way Subledger Parity, Trial Balance + PDF, Manual/Draft/Reversal JVs
    ├── policy/PolicyDashboardPage.tsx         # '/policies' — Tier 1/2 Policy Versioning, % Forms, ₱10,000 Dry-Run Simulator, Rollback
    ├── staff/StaffRolesPage.tsx               # '/staff' — Staff Roster (MFA/Lockout status) & Create Staff Account
    ├── audit/AuditTrailPage.tsx               # '/audit' — Tabbed Operational Audit Events + RA 10173 PII Access Log
    ├── admin/SystemAdminPage.tsx              # '/admin/system' — AES-256-GCM Backups/Drills + 6-Step Guided Onboarding & Cut-Off Wizard
    └── security/SecurityMfaPage.tsx           # '/security' — Password Rotation + Offline Google Authenticator QR Code + Recovery Codes
```

### State Ownership & Security Invariants
- **Server State (TanStack Query):** Single source of truth for balances, ledgers, loans, parity, policies, and audit trails (`retry: 0`, `refetchOnWindowFocus: false`). Zero optimistic mutations on money actions — UI updates strictly after HTTP `200`/`201` + targeted query invalidation.
- **Auth & Session Transition (`App.tsx`):** On Sign-In and Sign-Out (`onSettled`, handling already-expired `401` sessions cleanly), selectively purge all non-auth queries (`qc.removeQueries({ predicate: q => q.queryKey[0] !== 'auth-me' })`), update `qc.setQueryData(['auth-me'], user | null)`, and `navigate('/', { replace: true })`. Never call `qc.clear()` before `setQueryData` (detaches mounted `useQuery` observers in TanStack Query v5).
- **Idempotency Intent:** One stable RFC 4122 v4 UUID (`createIdempotencyKey()`, HTTP-LAN-safe `crypto.getRandomValues` fallback) stored in React state per form intent, rotated only after confirmed `2xx` success or form edit; every financial submit button disables while `mutation.isPending`.
- **Zero Client Storage / Zero XSS:** Zero `localStorage`, zero `sessionStorage`, zero `dangerouslySetInnerHTML`, zero `innerHTML`. Auth lives strictly in HTTP-only `SameSite=Strict` cookies.
- **PDF & Offline QR Pipelines:** GET PDFs (`Trial Balance`, `Member SOA`, `Loan Disclosure`) open in a new tab (`target="_blank" rel="noopener noreferrer"`); POST PDFs (`Payment Slip`, `Cash Voucher`) use credentialed `openPostPdfBlob`. Google Authenticator QR codes render strictly offline via `QRCode.toDataURL(otpAuthUri)` inside `<img src={qrDataUrl} />`.

---

## 2. Design System & Visual Standards

- **Palette:** Deep cooperative navy sidebar (`#1E3A5F`, `w-60 lg:sticky lg:top-0 lg:h-screen`, pinned `Security & MFA` footer), warm slate workspace (`#F7F7F5`), crisp white cards (`#FFFFFF` + `1px solid #E2E5E9`), WCAG 2.2 AA contrast (`#20252B` / `#596375`).
- **Status Pills (`StatusBadge`):** `emerald` (Live, Active, Reconciled, Posted, Paid, Verified), `amber` (Pending Approval, Draft, Applied, Needs Review, Partially Paid), `rose` (Past Due, Unpaid, Variance, Locked, Failed, Disbursement), `navy` (CBU, Savings, Regular, Restructured), `slate` (Inactive, Superseded).
- **Accounting Ergonomics:** `.tabular-nums` + `text-right` + `formatPhp()` on every PHP figure; human percentages (`2.0%`, `0.5%`) in Policy Rules; `Asia/Manila` dates via `getManilaBusinessDate()`; explicit `NoticeBanner tone="error"` on API errors (never masked as `EmptyState`); `SlideOverDrawer` and `ModalDialog` close on `Escape` and respect `prefers-reduced-motion`.

---

## 3. Role-to-Route & API Capability Matrix

| Route / Surface | `BranchHead` / `SystemAdmin` | `Bookkeeper` | `LoanOfficer` | `Cashier` | `SalesClerk` | `AuditOversight` |
|---|---|---|---|---|---|---|
| `/` **Dashboard** | Full KPIs + All Queues | Full KPIs + Accounting/Policy Queues | Members, Loans, Past-Due, Penalties | Cash, CBU/Sav, Loans, Trading | Members, Trading AR (restricted KPIs non-clickable) | Read-Only Full KPIs + Parity |
| `/members` **Members & 360°** | Full + PII Reveal + SOA PDF | Full + PII Reveal + SOA PDF | Full + PII Reveal + SOA PDF | Register + Masked View (no SOA PDF) | Masked Directory (`Restricted` financial tiles, no SOA PDF) | Read + PII Reveal + SOA PDF |
| `/capital` **CBU & Savings** | Deposit + Request + Approve | Deposit + Request + Approve | Hidden | Deposit + Request Withdrawal | Hidden | Read-Only Ledger/Queue |
| `/lending` **Loans & Collections** | Full + Disclosure PDF | Read + Disclosure PDF | Apply + Pay + Servicing + Disclosure PDF | Release + Pay (no Disclosure PDF) | Hidden | Read-Only + Disclosure PDF |
| `/commercial` **Trading & Billing** | Full + Add Catalog + Settle AR | Read + Settle AR | Hidden | Sale + Settle AR | Sale + Settle AR | Read-Only |
| `/treasury` **Cash & Treasury** | Receipts + Disbursements + Transfers + PDFs | Receipts + Disbursements + Transfers + PDFs | Hidden | Receipts + Disbursements + Transfers + PDFs | Hidden | Read-Only Register |
| `/accounting` **GL & Reports** | Parity + TB + TB PDF + Manual/Post/Reverse JV | Parity + TB + TB PDF + Manual/Post/Reverse JV | Hidden | Hidden | Hidden | Read-Only Parity + TB + TB PDF + JVs |
| `/policies` **Policy Rules** | Draft + Dry-Run + Approve + Rollback | Draft + Dry-Run + 2nd Sign-Off + Rollback | Hidden | Hidden | Hidden | Read-Only Policy History |
| `/staff` **Staff & Roles** | Roster + Create Staff | Hidden | Hidden | Hidden | Hidden | Read-Only Roster |
| `/audit` **Audit Trail** | Audit Events + RA 10173 PII Tab | Audit Events **ONLY** | Hidden | Hidden | Hidden | Audit Events + RA 10173 PII Tab |
| `/admin/system` **Backups & Setup** | Backups + Verify + Full 6-Step Wizard + Lock | Cut-Off Import Wizard **ONLY** | Hidden | Hidden | Hidden | Backups List + **Verify Restore ONLY** |
| `/security` **Security & MFA** | Own Password + Offline QR TOTP MFA | Own Password + Offline QR TOTP MFA | Own Password + Offline QR TOTP MFA | Own Password + Offline QR TOTP MFA | Own Password + Offline QR TOTP MFA | Own Password + Offline QR TOTP MFA |
