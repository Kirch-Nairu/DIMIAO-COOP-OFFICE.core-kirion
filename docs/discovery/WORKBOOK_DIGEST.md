# DiCoPro MPC V2 Workbook — Domain & Control Digest

**Source Artifact:** [dicopro-mpc-v2-workbook-export.csv](../source/dicopro-mpc-v2-workbook-export.csv)  
**Status:** `OBSERVED` from pasted workbook export (fictional sample rows inside workbook; operational structure reflects DiCoPro MPC requirements).

## 1. Cooperative Profile & Scale (Observed)

- **Organization:** DiCoPro MPC (Dimiao, Bohol, Philippines) — Multi-Purpose Cooperative (Credit + Agri-Trading + Hauling/Trucking + Member Education/Governance).
- **Scale:** ~773 existing members; workbook engineered for 1,200 member capacity with permanent IDs (e.g., `DCP-0001`).
- **Operational Pain Points Documented Directly in the Workbook:**
  - Single master workbook fragility ("ONE MASTER COPY", unsafe shared network folders, manual daily backups).
  - Double-encoding between operational registers (CBU/Savings, Loan Releases, Loan Payments, Patronage, Cash Receipts/Disbursements) and the General Journal.
  - Manual penalty review & Board policy verification on every loan because Excel cannot enforce versioned policy governance or maker-checker workflows.
  - Opening balance cut-off and 10–20 member pilot reconciliation required before full migration.

## 2. Workbook Sheets / Functional Surfaces (17 Distinct Areas)

1. **Governance / Operating Rules** — Master DB, One Master Copy, Multi-User Editing, Immutable Record Keeping (reversals only), Loan Control, Accounting Control, Opening Balances, Data Privacy Act + CDA compliance, Pilot First.
2. **Management Dashboard** — Member counts (Regular/Associate/Active), agri checks (NCFRS registered, Coconut farmers, Rice farmers, missing contact numbers, past-due rows), Loan Releases/Payments, Patronage, Cash Receipts/Disbursements, Trial Balance Difference.
3. **Controlled Lists** — 13 dropdown taxonomies (`Membership Type`, `Membership Status`, `Sex`, `Transaction Type`, `Loan Status`, `Product / Service`, `Training Category`, `Payment Method`, `Cash / Bank Account`, `Receipt / Disbursement Type`, `Account Type`, `Journal Status`).
4. **Member 360° Profile** — Consolidated lookup per Member ID combining demographics, agri profile, CBU net balance, Savings net balance, Loan counts/releases/payments, Restructures, Seminars attended, Patronage count/total, and Past-Due installments.
5. **Policy & Controls** — Reference defaults:
   - Standard monthly interest rate: `2.0%` (`0.02`)
   - Standard loan term: `6 months`
   - Service charge rate: `3.0%` (`0.03`)
   - Savings deduction rate: `0.5%` (`0.005`)
   - Monthly installment penalty rate: `1.0%` (`0.01`, manual review — never auto-assess without approval)
   - Restructure monthly interest: `2.0%`, term `3 months`, max restructures `2`
   - Promissory Note maturity/default penalty: `3.0%` (`0.03`, trigger/base/period requires confirmation)
6. **Member Master Directory** — 32 columns including permanent ID, Regular/Associate, NCFRS Registered & NCFRS No., Coconut/Rice Farmer flags, Farm Area (ha), Farm Location, Emergency Contact, Spouse/Next of Kin, audit stamps (`Last Updated`, `Updated By`).
7. **CBU & Savings Ledger** — Unified ledger rows (`CBU` vs `Savings`; `Deposit`, `Withdrawal`, `Adjustment`) with OR/Ref, Cash/Bank Account, `Processed By`, `Approved By`.
8. **Loan Release Register** — Principal, Term, Monthly Rate, Total Interest, Gross Payable, Service Charge, Savings Deduction, Net Proceeds, Monthly Amortization, First Due, Maturity, Status, Purpose, Approved By, PN/Contract Ref.
9. **Loan Payment Register** — Principal Paid, Interest Paid, Penalty Paid, Other Charges, Total Received, OR No., Payment Method, `Received By`, `Posted By`.
10. **Loan Restructure Register** — Immutable history per restructure (`Restructure No.`, Balance Before/New, New Term, New Rate, New Monthly Amortization, New First Due, `Board Resolution Ref`, `Approved By`).
11. **Installment Schedule & Past-Due Monitor** — Per-installment schedule, allocated payment, unpaid due, Days Past Due, manual Penalty Assessed, Collection Status, Last Follow-up, Follow-up Notes.
12. **Products, Services & Member Patronage** — Multi-purpose commercial trading (`Bukid Rice`, `Coco Peat`, `Coco Coir`, `Trucking Services`, `Lending Services`) with Quantity, Unit, Unit Price, Total, Payment Status (`Paid` / `Partially Paid`), Invoice/OR No., `Recorded By`.
13. **Seminars & Trainings** — Attendance tracking by category (`Cooperative Governance`, `Financial Literacy`, `Agriculture`, `Coconut Processing`, `Entrepreneurship`), Hours/Days, Certificate Issued & Ref.
14. **Member Activities & Participation** — General Assemblies, Consultations, Committees, Volunteer work, Hours/Qty, Evidence Ref.
15. **Chart of Accounts** — Starter 4-digit COA (`1010`–`6090`) marked "accountant/bookkeeper must approve" (must reconcile with CDA MC 2022-24 during onboarding!).
16. **Cash & Bank Registers** — Cash Receipts Register, Cash Disbursements Register, Bank Deposits & Transfers, Cash & Bank Position.
17. **General Journal, Trial Balance & Financial Summary** — `Draft / Posted / Reversed` journal lines feeding Trial Balance & Financial Summary.

## 3. Concrete Spreadsheet Anomalies & Domain Risks Found (Brainstorming Gold!)

1. **Net Proceeds Formula Defect in `LOAN-EX-001`:**
   - Principal = `₱10,000`, Total Interest (`6 × 2%` flat) = `₱1,200`, Gross Payable = `₱11,200`, Service Charge (`3%`) = `₱300`, Savings Deduction (`0.5%`) = `₱50`.
   - Workbook lists `Net Proceeds = 10,850` (`11,200 - 350`), which erroneously adds uncollected future interest into cash released! Meanwhile `CD-EX-002` disburses `₱9,700` (`10,000 - 300`, ignoring the `₱50` savings deduction), and `JV-EX-002` credits Bank `₱10,000` (ignoring both deductions!).
   - **Product Implication:** Loan origination must enforce one single atomic accounting posting template configured by the Branch Head/Accountant so Disbursement, Savings Deduction credit, Service Charge income, and Cash/Bank outflow ALWAYS match to the centavo.
2. **Amortization Schedule Rounding / Split Drift:**
   - `LOAN-EX-001` calculates Monthly Amortization = `11,200 / 6 = 1,866.67`, while `SCH-EX-001..003` encode `1,800` (`1,600 principal + 200 interest` — which over 6 months only repays `9,600` of the `10,000` principal!).
   - **Product Implication:** System must auto-generate exact centavo schedules (putting rounding remainder cleanly in the final installment) and support configurable interest methods (Flat Add-on vs. Diminishing Balance).
3. **Manual Column Shift Error (`SCH-EX-006`):**
   - In `SCH-EX-006`, `2026-11-03` landed in `Collection Status` and `Follow up sample account` landed in `Last Follow-up` — classic spreadsheet human-entry corruption.
4. **Operational Registers vs. General Journal Desynchronization:**
   - Cash Position reports Cash on Hand = `₱6,180` and Bank = `-₱9,700`, whereas Trial Balance reports Cash on Hand = `₱2,880` and Bank = `-₱10,000`, because operational sheets and General Journal are manually double-encoded.
   - **Product Implication:** Every approved operational event (CBU deposit, Loan Release, Loan Payment, Patronage Sale, Cash Expense, Bank Transfer) automatically emits balanced Draft/Posted Journal Entries via configurable Posting Rules!
5. **Dual-Control & Non-Retroactive Policy Versioning:**
   - Notice the workbook repeatedly stresses: *Board Resolution Ref*, *Loan Officer manual penalty review*, *Approved By*, and *do not retroactively alter signed Promissory Note terms*.
   - **Product Implication:** Branch Head business-logic edits MUST be versioned with `effective_from` timestamps + Board Resolution reference, freezing existing loan contracts on their origination policy snapshot unless explicitly restructured!
