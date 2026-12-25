export const ROLES = {
  Cashier: 'Cashier',
  SalesClerk: 'SalesClerk',
  LoanOfficer: 'LoanOfficer',
  Bookkeeper: 'Bookkeeper',
  BranchHead: 'BranchHead',
  AuditOversight: 'AuditOversight',
  SystemAdmin: 'SystemAdmin',
} as const;

export const ALL_ROLES: string[] = Object.values(ROLES);

export function hasRole(userRole: string | undefined, allowed: string[]): boolean {
  if (!userRole) return false;
  return allowed.some((r) => r.toLowerCase() === userRole.toLowerCase());
}

export function formatRoleLabel(role: string): string {
  const map: Record<string, string> = {
    BranchHead: 'Branch Head',
    SystemAdmin: 'System Admin',
    Bookkeeper: 'Bookkeeper',
    LoanOfficer: 'Loan Officer',
    Cashier: 'Cashier',
    SalesClerk: 'Sales Clerk',
    AuditOversight: 'Audit Committee',
  };
  return map[role] ?? role;
}

export function formatOnboardingLabel(state: string | undefined): string {
  const map: Record<string, string> = {
    STEP1_OFFICE_PROFILE: 'Setup · Step 1: Office Profile',
    STEP2_MODULES: 'Setup · Step 2: Modules',
    STEP3_POLICY_SEED: 'Setup · Step 3: Policy Baseline',
    STEP4_COA_POSTING: 'Setup · Step 4: COA & Bank',
    STEP5_STAFF_ROLES: 'Setup · Step 5: Staff & Roles',
    STEP6A_PILOT_IMPORT: 'Setup · Step 6A: Pilot Import',
    STEP6B_CUTOFF_IMPORT: 'Setup · Step 6B: Cut-Off Import',
    STEP6C_PARITY_LOCK: 'Setup · Step 6C: Parity Lock',
    LIVE_OPERATIONS: 'Live Operations',
  };
  return state ? (map[state] ?? state) : 'Initializing...';
}

export function formatInterestMethod(method: string): string {
  if (method === 'FLAT_ADD_ON') return 'Flat Add-On';
  if (method === 'DIMINISHING_BALANCE') return 'Diminishing Balance';
  return method;
}

export function formatLoanProduct(code: string): string {
  if (code === 'REGULAR_LOAN') return 'Regular Loan';
  if (code === 'DIMINISHING_LOAN') return 'Diminishing Loan';
  return code.replace(/_/g, ' ');
}

export function formatStatusLabel(status: string): string {
  const map: Record<string, string> = {
    ACTIVE: 'Active',
    INACTIVE: 'Inactive',
    SUSPENDED: 'Suspended',
    WITHDRAWN: 'Withdrawn',
    DECEASED: 'Deceased',
    REGULAR: 'Regular',
    ASSOCIATE: 'Associate',
    APPLIED: 'Applied',
    APPROVED: 'Approved',
    PAST_DUE: 'Past Due',
    RESTRUCTURED: 'Restructured',
    UNDER_COLLECTION: 'Under Collection',
    WRITTEN_OFF: 'Written Off',
    PAID_OFF: 'Paid Off',
    REJECTED: 'Rejected',
    PENDING_APPROVAL: 'Pending Approval',
    SUPERSEDED: 'Superseded',
    SUGGESTED: 'Needs Review',
    WAIVED: 'Waived',
    CANCELLED: 'Cancelled',
    UNPAID: 'Unpaid',
    PARTIALLY_PAID: 'Partially Paid',
    PAID: 'Paid',
    VOIDED: 'Voided',
    DRAFT: 'Draft',
    POSTED: 'Posted',
    REVERSED: 'Reversed',
    RECEIPT: 'Cash Receipt',
    DISBURSEMENT: 'Disbursement',
    TRANSFER_IN: 'Transfer In',
    TRANSFER_OUT: 'Transfer Out',
    OPENING: 'Opening Balance',
    CBU: 'Share Capital (CBU)',
    SAVINGS: 'Savings Deposit',
    TIER_1_OPERATIONAL: 'Tier 1 · Operational',
    TIER_2_FINANCIAL: 'Tier 2 · Board Policy',
    VERIFIED: 'Verified',
    SUBMITTED: 'Submitted',
    OPEN: 'Open',
    PENDING_CLOSE: 'Pending Close',
    CLOSED: 'Closed (Locked)',
    COMPLETED: 'Completed',
    FAILED: 'Failed',
  };
  return map[status] ?? status.replace(/_/g, ' ');
}

export function formatPercent(decimalRate: number): string {
  return `${(decimalRate * 100).toFixed(2)}%`;
}

export function formatSystemRoleLabel(role: string): string {
  const map: Record<string, string> = {
    OTHER_OPERATING_INCOME: 'Other Operating Income',
    MEMBERSHIP_FEES_INCOME: 'Membership & Application Fees',
    LOAN_SERVICE_FEE_INCOME: 'Loan Service Fee Income',
    INTEREST_INCOME_LOANS: 'Interest Income on Loans',
    PENALTY_INCOME: 'Penalty & Surcharge Income',
    RESERVES_SURPLUS: 'Reserves / Undivided Surplus',
    OFFICE_ADMIN_EXPENSE: 'Office & Administrative Expense',
    UTILITIES_EXPENSE: 'Utilities & Communications Expense',
    SALARIES_HONORARIA_EXPENSE: 'Salaries & Honoraria Expense',
    COST_OF_GOODS_SOLD: 'Cost of Goods Sold',
    ACCOUNTS_PAYABLE: 'Accounts Payable',
    CASH_ON_HAND: 'Cash on Hand',
    PETTY_CASH: 'Petty Cash Fund',
    BANK_GENERAL: 'Bank - General',
    BANK_SAVINGS: 'Bank - Savings',
    LOANS_RECEIVABLE: 'Loans Receivable',
    MEMBERS_SHARE_CAPITAL: "Members' Share Capital (CBU)",
    MEMBERS_SAVINGS: "Members' Savings Deposits",
    TRADE_AR: 'Trade Accounts Receivable',
    PRODUCT_SALES: 'Commercial Product Sales',
    SERVICE_INCOME: 'Service & Hauling Revenue',
    OPENING_BALANCE_EQUITY: 'Opening Balance Equity',
    COMMERCIAL_SALES_INCOME: 'Commercial Sales Revenue',
    TRUCKING_SERVICE_INCOME: 'Trucking & Hauling Revenue',
  };
  return map[role] ?? role.replace(/_/g, ' ');
}

export const RECEIPT_CREDIT_ROLE_OPTIONS = [
  { value: 'OTHER_OPERATING_INCOME', label: 'Other Operating Income' },
  { value: 'RESERVES_SURPLUS', label: 'Reserves / Undivided Surplus' },
  { value: 'SERVICE_INCOME', label: 'Miscellaneous Service Income' },
  { value: 'ACCOUNTS_PAYABLE', label: 'Payables / Advances Received' },
];

export const DISBURSEMENT_DEBIT_ROLE_OPTIONS = [
  { value: 'OFFICE_ADMIN_EXPENSE', label: 'Office & Administrative Expense' },
  { value: 'ACCOUNTS_PAYABLE', label: 'Settlement of Accounts Payable' },
  { value: 'RESERVES_SURPLUS', label: 'Authorized Reserve Disbursement' },
];
