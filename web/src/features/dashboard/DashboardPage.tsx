import type { ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from 'react-router-dom';
import {
  AlertTriangle,
  ArrowRight,
  Banknote,
  BookCheck,
  Briefcase,
  CheckCircle2,
  ClipboardCheck,
  Landmark,
  PiggyBank,
  ShoppingBag,
  Users,
} from 'lucide-react';
import { apiRequest, formatPhp } from '../../shared/apiClient';
import { EmptyState, StatusBadge } from '../../shared/components';
import { formatRoleLabel, hasRole, ROLES } from '../../shared/coopLabels';

interface OfficeProfile {
  cooperativeName: string;
  branchName: string;
  memberCapacity: number;
  onboardingState: string;
}

interface MemberSummary {
  id: string;
  membershipType: string;
  membershipStatus: string;
  ncfrsRegistered: boolean;
  isCoconutFarmer: boolean;
  isRiceFarmer: boolean;
}

interface CashBankAccount {
  id: string;
  accountCode: string;
  accountName: string;
  accountKind: string;
  currentBalance: number;
}

interface LoanSummary {
  id: string;
  status: string;
  remainingPrincipal: number;
}

interface PastDueItem {
  loanId: string;
  totalOverdueAmount: number;
}

interface PenaltyReviewItem {
  id: string;
  status: string;
}

interface WithdrawalRequest {
  id: string;
  status: string;
}

interface PolicyVersion {
  id: string;
  status: string;
}

interface InvoiceSummary {
  id: string;
  paymentStatus: string;
  balanceDue: number;
}

interface ParityCheck {
  checkName: string;
  systemAccountRole: string;
  subledgerBalance: number;
  glBalance: number;
  variance: number;
  isReconciled: boolean;
}

interface FullParityReport {
  trialBalanceBalanced: boolean;
  trialBalanceDifference: number;
  allSubledgersReconciled: boolean;
  checks: ParityCheck[];
}

interface AuditEvent {
  id: string;
  businessDate: string;
  moduleName: string;
  actionName: string;
  actorUsername: string;
  actorRole: string;
  summary: string;
}

function KpiCardContainer({
  to,
  className,
  children,
}: {
  to?: string;
  className: string;
  children: ReactNode;
}) {
  if (to) {
    return (
      <Link to={to} className={`group block ${className}`}>
        {children}
      </Link>
    );
  }
  return <div className={className}>{children}</div>;
}

export function DashboardPage({ userRole, office }: { userRole: string; office?: OfficeProfile }) {
  const canViewFinance = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewLending = hasRole(userRole, [ROLES.LoanOfficer, ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewCapital = hasRole(userRole, [ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewTreasury = hasRole(userRole, [ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewCommercial = hasRole(userRole, [ROLES.SalesClerk, ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewPolicies = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewAudit = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin]);

  const membersQuery = useQuery({
    queryKey: ['dash-members'],
    queryFn: () => apiRequest<MemberSummary[]>('/api/v1/members?limit=1500'),
  });

  const accountsQuery = useQuery({
    queryKey: ['dash-treasury-accounts'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
    enabled: canViewTreasury,
  });

  const parityQuery = useQuery({
    queryKey: ['dash-parity'],
    queryFn: () => apiRequest<FullParityReport>('/api/v1/accounting/parity'),
    enabled: canViewFinance,
  });

  const loansQuery = useQuery({
    queryKey: ['dash-loans'],
    queryFn: () => apiRequest<LoanSummary[]>('/api/v1/loans'),
    enabled: canViewLending,
  });

  const pastDueQuery = useQuery({
    queryKey: ['dash-past-due'],
    queryFn: () => apiRequest<PastDueItem[]>('/api/v1/loans/servicing/past-due'),
    enabled: canViewLending,
  });

  const penaltiesQuery = useQuery({
    queryKey: ['dash-penalties'],
    queryFn: () => apiRequest<PenaltyReviewItem[]>('/api/v1/loans/servicing/penalties?status=SUGGESTED'),
    enabled: canViewLending,
  });

  const withdrawalsQuery = useQuery({
    queryKey: ['dash-withdrawals'],
    queryFn: () => apiRequest<WithdrawalRequest[]>('/api/v1/capital/withdrawals?status=PENDING_APPROVAL'),
    enabled: canViewCapital,
  });

  const policiesQuery = useQuery({
    queryKey: ['dash-policies'],
    queryFn: () => apiRequest<PolicyVersion[]>('/api/v1/policies'),
    enabled: canViewPolicies,
  });

  const invoicesQuery = useQuery({
    queryKey: ['dash-invoices'],
    queryFn: () => apiRequest<InvoiceSummary[]>('/api/v1/commercial/invoices'),
    enabled: canViewCommercial,
  });

  const auditQuery = useQuery({
    queryKey: ['dash-audit'],
    queryFn: () => apiRequest<AuditEvent[]>('/api/v1/audit/events?limit=8'),
    enabled: canViewAudit,
  });

  const members = membersQuery.data ?? [];
  const regularCount = members.filter((m) => m.membershipType === 'REGULAR').length;
  const associateCount = members.filter((m) => m.membershipType === 'ASSOCIATE').length;
  const ncfrsCount = members.filter((m) => m.ncfrsRegistered).length;
  const coconutCount = members.filter((m) => m.isCoconutFarmer).length;
  const riceCount = members.filter((m) => m.isRiceFarmer).length;

  const accounts = accountsQuery.data ?? [];
  const cashTotal = accounts.filter((a) => a.accountKind === 'CASH').reduce((s, a) => s + a.currentBalance, 0);
  const bankTotal = accounts.filter((a) => a.accountKind === 'BANK').reduce((s, a) => s + a.currentBalance, 0);
  const treasuryTotal = cashTotal + bankTotal;

  const checks = parityQuery.data?.checks ?? [];
  const cbuBalance = checks.find((c) => c.systemAccountRole === 'MEMBERS_SHARE_CAPITAL')?.subledgerBalance ?? 0;
  const savingsBalance = checks.find((c) => c.systemAccountRole === 'MEMBERS_SAVINGS')?.subledgerBalance ?? 0;
  const capitalTotal = cbuBalance + savingsBalance;
  const reconciledCount = checks.filter((c) => c.isReconciled).length;

  const loans = loansQuery.data ?? [];
  const activeLoans = loans.filter((l) => l.status === 'ACTIVE' || l.status === 'PAST_DUE' || l.status === 'RESTRUCTURED');
  const activeLoanPrincipal = activeLoans.reduce((s, l) => s + l.remainingPrincipal, 0);
  const appliedLoansCount = loans.filter((l) => l.status === 'APPLIED').length;
  const approvedLoansCount = loans.filter((l) => l.status === 'APPROVED').length;

  const pastDueRows = pastDueQuery.data ?? [];
  const pastDueTotal = pastDueRows.reduce((s, p) => s + p.totalOverdueAmount, 0);
  const pendingPenalties = (penaltiesQuery.data ?? []).filter((p) => p.status === 'SUGGESTED').length;
  const pendingWithdrawals = (withdrawalsQuery.data ?? []).length;
  const pendingPolicies = (policiesQuery.data ?? []).filter((p) => p.status === 'PENDING_APPROVAL').length;
  const openArInvoices = (invoicesQuery.data ?? []).filter(
    (inv) => inv.paymentStatus === 'UNPAID' || inv.paymentStatus === 'PARTIALLY_PAID',
  );
  const openArTotal = openArInvoices.reduce((s, i) => s + i.balanceDue, 0);

  const isLive = office?.onboardingState === 'LIVE_OPERATIONS';

  const attentionItems = [
    canViewLending
      ? {
          label: 'Loans Awaiting Approval',
          count: appliedLoansCount,
          hint: 'Review applications & grant Branch Head approval',
          to: '/lending',
        }
      : null,
    canViewLending
      ? {
          label: 'Approved Loans Ready for Release',
          count: approvedLoansCount,
          hint: 'Disburse net proceeds & generate schedule',
          to: '/lending',
        }
      : null,
    canViewCapital
      ? {
          label: 'Pending Member Withdrawals',
          count: pendingWithdrawals,
          hint: 'Dual-control sign-off on CBU/Savings withdrawals',
          to: '/capital',
        }
      : null,
    canViewPolicies
      ? {
          label: 'Policy Versions Awaiting 2nd Sign-Off',
          count: pendingPolicies,
          hint: 'Tier 2 financial rules awaiting checker approval',
          to: '/policies',
        }
      : null,
    canViewLending
      ? {
          label: 'Manual Penalty Reviews',
          count: pendingPenalties,
          hint: 'Zero auto-posting: approve or waive overdue penalties',
          to: '/lending',
        }
      : null,
    canViewCommercial
      ? {
          label: 'Unpaid / Partial Trade AR Invoices',
          count: openArInvoices.length,
          hint: openArInvoices.length > 0 ? `${formatPhp(openArTotal)} collectible balance` : 'All trading invoices settled',
          to: '/commercial',
        }
      : null,
  ].filter((x): x is NonNullable<typeof x> => x !== null);

  return (
    <div className="space-y-5">
      {office && !isLive ? (
        <div className="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-amber-200 bg-amber-50 p-4">
          <div>
            <p className="text-sm font-bold text-amber-900">Guided Office Setup In Progress</p>
            <p className="mt-0.5 text-xs text-amber-800">
              Complete onboarding and lock opening balances before recording daily live transactions.
            </p>
          </div>
          <Link
            to="/admin/system"
            className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
          >
            Continue Setup Wizard
            <ArrowRight className="h-3.5 w-3.5" />
          </Link>
        </div>
      ) : null}

      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Cooperative Office Dashboard</h2>
          <p className="text-xs text-[#596375]">
            Live operational snapshot for {office?.cooperativeName ?? 'DiCoPro MPC'} — {office?.branchName ?? 'Main Office'}
          </p>
        </div>
      </div>

      {/* 6 Management KPI Cards */}
      <section className="grid grid-cols-1 gap-3.5 sm:grid-cols-2 xl:grid-cols-3">
        <KpiCardContainer
          to="/members"
          className="rounded-lg border border-[#E2E5E9] bg-white p-4 transition hover:border-[#1E3A5F]"
        >
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold text-[#596375]">Cooperative Members</span>
            <Users className="h-4 w-4 text-[#1E3A5F]" />
          </div>
          <p className="mt-2 text-xl font-bold text-[#1E3A5F] tabular-nums">
            {members.length.toLocaleString()}{' '}
            <span className="text-xs font-normal text-[#596375]">/ {(office?.memberCapacity ?? 1200).toLocaleString()}</span>
          </p>
          <p className="mt-1 text-[11px] text-[#596375]">
            {regularCount} Regular · {associateCount} Associate · {ncfrsCount} NCFRS · {coconutCount} Coco · {riceCount} Rice
          </p>
        </KpiCardContainer>

        <KpiCardContainer
          to={canViewTreasury ? '/treasury' : undefined}
          className={`rounded-lg border border-[#E2E5E9] bg-white p-4 ${canViewTreasury ? 'transition hover:border-[#1E3A5F]' : ''}`}
        >
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold text-[#596375]">Cash &amp; Bank Position</span>
            <Landmark className="h-4 w-4 text-[#1E3A5F]" />
          </div>
          <p className={`mt-2 text-xl font-bold tabular-nums ${canViewTreasury ? 'text-[#1E3A5F]' : 'text-[#596375]'}`}>
            {canViewTreasury ? formatPhp(treasuryTotal) : 'Restricted'}
          </p>
          <p className="mt-1 text-[11px] text-[#596375] tabular-nums">
            {canViewTreasury
              ? `Cash ${formatPhp(cashTotal)} · Bank ${formatPhp(bankTotal)}`
              : 'Requires Cashier, Bookkeeper, or Branch Head role'}
          </p>
        </KpiCardContainer>

        <KpiCardContainer
          to={canViewCapital ? '/capital' : undefined}
          className={`rounded-lg border border-[#E2E5E9] bg-white p-4 ${canViewCapital ? 'transition hover:border-[#1E3A5F]' : ''}`}
        >
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold text-[#596375]">Member Share Capital &amp; Savings</span>
            <PiggyBank className="h-4 w-4 text-[#1E3A5F]" />
          </div>
          <p className={`mt-2 text-xl font-bold tabular-nums ${canViewCapital ? 'text-[#1E3A5F]' : 'text-[#596375]'}`}>
            {canViewFinance
              ? (parityQuery.isPending ? 'Loading...' : formatPhp(capitalTotal))
              : canViewCapital
                ? 'Counter View'
                : 'Restricted'}
          </p>
          <p className="mt-1 text-[11px] text-[#596375] tabular-nums">
            {canViewFinance
              ? `CBU ${formatPhp(cbuBalance)} · Savings ${formatPhp(savingsBalance)}`
              : canViewCapital
                ? 'Open CBU & Savings to check individual member ledgers'
                : 'Requires Capital & Deposits role'}
          </p>
        </KpiCardContainer>

        <KpiCardContainer
          to={canViewLending ? '/lending' : undefined}
          className={`rounded-lg border border-[#E2E5E9] bg-white p-4 ${canViewLending ? 'transition hover:border-[#1E3A5F]' : ''}`}
        >
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold text-[#596375]">Active Loan Portfolio</span>
            <Briefcase className="h-4 w-4 text-[#1E3A5F]" />
          </div>
          <p className={`mt-2 text-xl font-bold tabular-nums ${canViewLending ? 'text-[#1E3A5F]' : 'text-[#596375]'}`}>
            {canViewLending ? formatPhp(activeLoanPrincipal) : 'Restricted'}
          </p>
          <p className="mt-1 text-[11px] text-[#596375]">
            {canViewLending ? `${activeLoans.length} active loans · ${appliedLoansCount + approvedLoansCount} in pipeline` : 'Loan portfolio requires Lending role'}
          </p>
        </KpiCardContainer>

        <KpiCardContainer
          to={canViewLending ? '/lending' : undefined}
          className={`rounded-lg border bg-white p-4 ${
            canViewLending
              ? pastDueRows.length > 0
                ? 'border-rose-300 bg-rose-50/30 transition hover:border-rose-500'
                : 'border-[#E2E5E9] transition hover:border-[#1E3A5F]'
              : 'border-[#E2E5E9]'
          }`}
        >
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold text-[#596375]">Past-Due Arrears Monitor</span>
            <AlertTriangle className={`h-4 w-4 ${canViewLending ? (pastDueRows.length > 0 ? 'text-rose-600' : 'text-emerald-600') : 'text-[#596375]'}`} />
          </div>
          <p className={`mt-2 text-xl font-bold tabular-nums ${canViewLending ? (pastDueRows.length > 0 ? 'text-rose-700' : 'text-emerald-700') : 'text-[#596375]'}`}>
            {canViewLending ? `${pastDueRows.length} overdue` : 'Restricted'}
          </p>
          <p className="mt-1 text-[11px] text-[#596375] tabular-nums">
            {canViewLending
              ? pastDueRows.length > 0
                ? `${formatPhp(pastDueTotal)} total arrears · Click to review`
                : 'Zero overdue installments as of today'
              : 'Requires Lending role'}
          </p>
        </KpiCardContainer>

        <KpiCardContainer
          to={canViewFinance ? '/accounting' : undefined}
          className={`rounded-lg border border-[#E2E5E9] bg-white p-4 ${canViewFinance ? 'transition hover:border-[#1E3A5F]' : ''}`}
        >
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold text-[#596375]">Books &amp; Subledger Parity</span>
            <BookCheck className="h-4 w-4 text-[#1E3A5F]" />
          </div>
          {!canViewFinance ? (
            <>
              <p className="mt-2 text-base font-bold text-[#596375]">Accounting Role Required</p>
              <p className="mt-1 text-[11px] text-[#596375]">Managed by Bookkeeper &amp; Branch Head</p>
            </>
          ) : parityQuery.isPending ? (
            <>
              <p className="mt-2 text-base font-bold text-[#596375]">Checking parity...</p>
              <p className="mt-1 text-[11px] text-[#596375]">Verifying General Ledger &amp; subledgers</p>
            </>
          ) : parityQuery.data ? (
            <>
              <div className="mt-2 flex items-center gap-2">
                <span className="text-xl font-bold text-[#1E3A5F] tabular-nums">
                  {formatPhp(parityQuery.data.trialBalanceDifference)}
                </span>
                <StatusBadge
                  status={parityQuery.data.trialBalanceBalanced && parityQuery.data.allSubledgersReconciled ? 'RECONCILED' : 'VARIANCE'}
                  label={parityQuery.data.trialBalanceBalanced && parityQuery.data.allSubledgersReconciled ? 'Balanced' : 'Check Variance'}
                />
              </div>
              <p className="mt-1 text-[11px] text-[#596375]">
                {reconciledCount}/{checks.length} subledgers reconciled to GL
              </p>
            </>
          ) : (
            <p className="mt-2 text-xs text-rose-700">Unable to load parity report.</p>
          )}
        </KpiCardContainer>
      </section>

      {/* Actionable Attention Queues + Quick Counter Actions */}
      <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5 lg:col-span-2">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <ClipboardCheck className="h-4 w-4 text-[#1E3A5F]" />
              <h3 className="text-sm font-bold text-[#1E3A5F]">Needs Your Attention</h3>
            </div>
            <span className="text-[11px] text-[#596375]">Live pending queues</span>
          </div>

          <div className="mt-3 grid grid-cols-1 gap-2.5 sm:grid-cols-2">
            {attentionItems.map((item) => (
              <Link
                key={item.label}
                to={item.to}
                className="flex items-center justify-between rounded-md border border-[#E2E5E9] bg-[#FAFBF9] px-3.5 py-3 transition hover:border-[#1E3A5F] hover:bg-white"
              >
                <div className="min-w-0 pr-3">
                  <p className="text-xs font-semibold leading-snug text-[#20252B]">{item.label}</p>
                  <p className="mt-0.5 text-[11px] leading-snug text-[#596375]">{item.hint}</p>
                </div>
                <span
                  className={`flex h-7 min-w-7 shrink-0 items-center justify-center rounded-full px-2 font-mono text-xs font-bold ${
                    item.count > 0 ? 'bg-amber-100 text-amber-900' : 'bg-emerald-50 text-emerald-700'
                  }`}
                >
                  {item.count}
                </span>
              </Link>
            ))}
          </div>
        </section>

        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <h3 className="text-sm font-bold text-[#1E3A5F]">Quick Counter Actions</h3>
          <p className="mt-0.5 text-xs text-[#596375]">Tailored for {formatRoleLabel(userRole)}</p>
          <div className="mt-3 flex flex-col gap-2">
            <Link to="/members" className="flex items-center justify-between rounded border border-[#E2E5E9] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
              <span className="flex items-center gap-2"><Users className="h-3.5 w-3.5" /> Register / Search Member</span>
              <ArrowRight className="h-3.5 w-3.5" />
            </Link>
            {canViewCapital ? (
              <Link to="/capital" className="flex items-center justify-between rounded border border-[#E2E5E9] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                <span className="flex items-center gap-2"><PiggyBank className="h-3.5 w-3.5" /> Post CBU / Savings Deposit</span>
                <ArrowRight className="h-3.5 w-3.5" />
              </Link>
            ) : null}
            {canViewLending ? (
              <Link to="/lending" className="flex items-center justify-between rounded border border-[#E2E5E9] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                <span className="flex items-center gap-2"><Banknote className="h-3.5 w-3.5" /> Loans &amp; Repayment Collection</span>
                <ArrowRight className="h-3.5 w-3.5" />
              </Link>
            ) : null}
            {canViewCommercial ? (
              <Link to="/commercial" className="flex items-center justify-between rounded border border-[#E2E5E9] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                <span className="flex items-center gap-2"><ShoppingBag className="h-3.5 w-3.5" /> Record Trading Sale / AR</span>
                <ArrowRight className="h-3.5 w-3.5" />
              </Link>
            ) : null}
            {canViewFinance ? (
              <Link to="/accounting" className="flex items-center justify-between rounded border border-[#E2E5E9] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                <span className="flex items-center gap-2"><CheckCircle2 className="h-3.5 w-3.5" /> Trial Balance &amp; GL Parity</span>
                <ArrowRight className="h-3.5 w-3.5" />
              </Link>
            ) : null}
          </div>
        </section>
      </div>

      {/* Latest Office Activity (Audit Roles) */}
      {canViewAudit ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex items-center justify-between">
            <h3 className="text-sm font-bold text-[#1E3A5F]">Latest Office Activity</h3>
            <Link to="/audit" className="text-xs font-semibold text-[#1E3A5F] hover:underline">
              View Full Audit Trail
            </Link>
          </div>
          {(auditQuery.data ?? []).length === 0 ? (
            <div className="mt-3">
              <EmptyState title="No recent audit events" description="Operational actions posted across the cooperative will appear here in real time." />
            </div>
          ) : (
            <div className="mt-3 overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2 whitespace-nowrap">Business Date</th>
                    <th className="px-3 py-2">Module</th>
                    <th className="px-3 py-2">Actor</th>
                    <th className="px-3 py-2">Summary</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(auditQuery.data ?? []).map((ev) => (
                    <tr key={ev.id}>
                      <td className="px-3 py-2 font-mono whitespace-nowrap">{ev.businessDate}</td>
                      <td className="px-3 py-2 font-semibold whitespace-nowrap">{ev.moduleName}</td>
                      <td className="px-3 py-2 whitespace-nowrap">
                        {ev.actorUsername}{' '}
                        <span className="text-[#596375]">({formatRoleLabel(ev.actorRole)})</span>
                      </td>
                      <td className="px-3 py-2 text-[#20252B]">{ev.summary}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      ) : null}
    </div>
  );
}
