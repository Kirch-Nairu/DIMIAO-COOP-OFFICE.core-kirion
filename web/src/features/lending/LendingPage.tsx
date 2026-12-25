import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, ChevronLeft, ChevronRight, FileText, PlusCircle, RefreshCw, Search } from 'lucide-react';
import { apiRequest, apiRequestPaged, createIdempotencyKey, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, MemberAutocomplete, NoticeBanner, SlideOverDrawer, StatusBadge } from '../../shared/components';
import { formatInterestMethod, formatLoanProduct, formatPercent, hasRole, ROLES } from '../../shared/coopLabels';

interface MemberSummary {
  id: string;
  memberCode: string;
  fullName: string;
}

interface CashBankAccount {
  id: string;
  accountCode: string;
  accountName: string;
  currentBalance: number;
}

interface LoanDto {
  id: string;
  loanNo: string;
  memberId: string;
  productCode: string;
  purpose: string;
  principalAmount: number;
  serviceChargeAmount: number;
  savingsRetentionAmount: number;
  cbuRetentionAmount: number;
  netProceedsAmount: number;
  interestMethod: string;
  monthlyInterestRate: number;
  termMonths: number;
  remainingPrincipal: number;
  restructureCount: number;
  status: string;
  applicationDate: string;
  releaseDate: string | null;
  maturityDate: string | null;
}

interface LoanInstallment {
  id: string;
  installmentNo: number;
  dueDate: string;
  principalDue: number;
  interestDue: number;
  principalPaid: number;
  interestPaid: number;
  penaltyAssessed: number;
  penaltyPaid: number;
  isSuperseded: boolean;
}

interface LoanPayment {
  id: string;
  referenceNo: string;
  businessDate: string;
  amountReceived: number;
  penaltyAllocated: number;
  interestAllocated: number;
  principalAllocated: number;
  orRef: string | null;
}

interface LoanRestructure {
  id: string;
  restructureNo: number;
  restructureDate: string;
  balanceBefore: number;
  newPrincipalBalance: number;
  newTermMonths: number;
  newMonthlyInterestRate: number;
  interestMethod: string;
  boardResolutionRef: string;
  reason: string;
}

interface PastDueRow {
  loanId: string;
  loanNo: string;
  memberId: string;
  installmentNo: number;
  dueDate: string;
  daysPastDue: number;
  agingBucket: string;
  totalOverdueAmount: number;
}

interface PenaltyReview {
  id: string;
  loanId: string;
  daysPastDue: number;
  suggestedAmount: number;
  approvedAmount: number | null;
  status: string;
  reason: string | null;
}

export function LendingPage({ userRole }: { userRole: string }) {
  const qc = useQueryClient();
  const canDownloadDisclosure = hasRole(userRole, [ROLES.LoanOfficer, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const [showApply, setShowApply] = useState(false);

  // New Loan Application form
  const [memberId, setMemberId] = useState('');
  const [selectedBorrowerLabel, setSelectedBorrowerLabel] = useState('');
  const [productCode, setProductCode] = useState('REGULAR_LOAN');
  const [principalAmount, setPrincipalAmount] = useState('');
  const [purpose, setPurpose] = useState('');
  const [applicationDate, setApplicationDate] = useState(getManilaBusinessDate());
  const [applyIdemKey, setApplyIdemKey] = useState(() => createIdempotencyKey());
  const [loanSearch, setLoanSearch] = useState('');
  const [loanPage, setLoanPage] = useState(1);
  const loanPageSize = 25;

  // Loan Detail Drawer state
  const [selectedLoanId, setSelectedLoanId] = useState<string | null>(null);
  const [drawerTab, setDrawerTab] = useState<'schedule' | 'payment' | 'restructure'>('schedule');
  const [cashBankAccountId, setCashBankAccountId] = useState('');
  const [paymentAmount, setPaymentAmount] = useState('');
  const [paymentOrRef, setPaymentOrRef] = useState('');
  const [paymentDate, setPaymentDate] = useState(getManilaBusinessDate());
  const [payIdemKey, setPayIdemKey] = useState(() => createIdempotencyKey());

  // Release modal/inline ref
  const [releaseCvRef, setReleaseCvRef] = useState('');

  // Restructure inputs
  const [restTerm, setRestTerm] = useState('3');
  const [restRatePct, setRestRatePct] = useState('2.0');
  const [restMethod, setRestMethod] = useState('FLAT_ADD_ON');
  const [restBoardRes, setRestBoardRes] = useState('');
  const [restReason, setRestReason] = useState('');
  const [restIdemKey, setRestIdemKey] = useState(() => createIdempotencyKey());

  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const membersQuery = useQuery({
    queryKey: ['lending-members'],
    queryFn: () => apiRequest<MemberSummary[]>('/api/v1/members?limit=500'),
  });

  const treasuryQuery = useQuery({
    queryKey: ['lending-treasury'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const loansQuery = useQuery({
    queryKey: ['loans-list', loanSearch, loanPage],
    queryFn: () => {
      const qs = new URLSearchParams({ page: String(loanPage), pageSize: String(loanPageSize) });
      if (loanSearch.trim()) qs.set('search', loanSearch.trim());
      return apiRequestPaged<LoanDto>(`/api/v1/loans?${qs.toString()}`);
    },
  });

  const pastDueQuery = useQuery({
    queryKey: ['loans-past-due'],
    queryFn: () => apiRequest<PastDueRow[]>('/api/v1/loans/servicing/past-due'),
  });

  const penaltiesQuery = useQuery({
    queryKey: ['loans-penalties'],
    queryFn: () => apiRequest<PenaltyReview[]>('/api/v1/loans/servicing/penalties'),
  });

  const scheduleQuery = useQuery({
    queryKey: ['loan-schedule', selectedLoanId],
    queryFn: () => apiRequest<LoanInstallment[]>(`/api/v1/loans/${selectedLoanId}/schedule?includeSuperseded=true`),
    enabled: Boolean(selectedLoanId),
  });

  const paymentsQuery = useQuery({
    queryKey: ['loan-payments', selectedLoanId],
    queryFn: () => apiRequest<LoanPayment[]>(`/api/v1/loans/${selectedLoanId}/payments`),
    enabled: Boolean(selectedLoanId),
  });

  const restructuresQuery = useQuery({
    queryKey: ['loan-restructures', selectedLoanId],
    queryFn: () => apiRequest<LoanRestructure[]>(`/api/v1/loans/${selectedLoanId}/restructures`),
    enabled: Boolean(selectedLoanId),
  });

  const memberMap = useMemo(() => {
    const map = new Map<string, MemberSummary>();
    for (const m of membersQuery.data ?? []) map.set(m.id, m);
    return map;
  }, [membersQuery.data]);

  const loanItems = useMemo(() => loansQuery.data?.items ?? [], [loansQuery.data]);
  const totalLoans = loansQuery.data?.totalCount ?? 0;

  const loanMap = useMemo(() => {
    const map = new Map<string, LoanDto>();
    for (const l of loanItems) map.set(l.id, l);
    return map;
  }, [loanItems]);

  const selectedLoan = selectedLoanId ? loanMap.get(selectedLoanId) ?? null : null;
  const effectiveCashId = cashBankAccountId || (treasuryQuery.data?.[0]?.id ?? '');

  const applyMutation = useMutation({
    mutationFn: () => {
      if (!memberId) return Promise.reject(new Error('Select a borrower first.'));
      const prin = Number(principalAmount);
      if (!prin || prin <= 0) return Promise.reject(new Error('Enter a valid loan principal amount.'));
      return apiRequest<LoanDto>('/api/v1/loans', {
        method: 'POST',
        idempotencyKey: applyIdemKey,
        body: JSON.stringify({
          memberId,
          productCode,
          principalAmount: prin,
          termMonths: null,
          purpose: purpose.trim() || 'Member agricultural/livelihood loan',
          applicationDate,
        }),
      });
    },
    onSuccess: (created) => {
      setApplyIdemKey(createIdempotencyKey());
      setPrincipalAmount('');
      setPurpose('');
      setShowApply(false);
      setSelectedLoanId(created.id);
      qc.invalidateQueries({ queryKey: ['loans-list'] });
      qc.invalidateQueries({ queryKey: ['dash-loans'] });
      setNotice({
        tone: 'success',
        text: `Application ${created.loanNo} created (Net Proceeds: ${formatPhp(created.netProceedsAmount)}). Ready for Branch Head approval.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest<LoanDto>(`/api/v1/loans/${id}/approve`, {
        method: 'POST',
        idempotencyKey: `approve-loan-${id}`,
      }),
    onSuccess: (l) => {
      qc.invalidateQueries({ queryKey: ['loans-list'] });
      qc.invalidateQueries({ queryKey: ['dash-loans'] });
      setNotice({ tone: 'success', text: `Approved ${l.loanNo}. Select a Treasury account to release net proceeds.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const releaseMutation = useMutation({
    mutationFn: (id: string) => {
      if (!effectiveCashId) return Promise.reject(new Error('Select a disbursing Cash/Bank account first.'));
      return apiRequest<LoanDto>(`/api/v1/loans/${id}/release`, {
        method: 'POST',
        idempotencyKey: `release-loan-${id}`,
        body: JSON.stringify({
          cashBankAccountId: effectiveCashId,
          releaseDate: getManilaBusinessDate(),
          cvRef: releaseCvRef.trim() || null,
        }),
      });
    },
    onSuccess: (l) => {
      setReleaseCvRef('');
      qc.invalidateQueries({ queryKey: ['loans-list'] });
      qc.invalidateQueries({ queryKey: ['loan-schedule', l.id] });
      qc.invalidateQueries({ queryKey: ['lending-treasury'] });
      qc.invalidateQueries({ queryKey: ['dash-loans'] });
      setNotice({
        tone: 'success',
        text: `Released ${l.loanNo}: Disbursed ${formatPhp(l.netProceedsAmount)} net proceeds, credited retentions, and generated schedule.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const collectPaymentMutation = useMutation({
    mutationFn: () => {
      if (!selectedLoanId) return Promise.reject(new Error('Select a loan first.'));
      if (!effectiveCashId) return Promise.reject(new Error('Select a receiving Cash/Bank account.'));
      const amt = Number(paymentAmount);
      if (!amt || amt <= 0) return Promise.reject(new Error('Enter a positive repayment amount.'));
      return apiRequest<LoanPayment>(`/api/v1/loans/${selectedLoanId}/payments`, {
        method: 'POST',
        idempotencyKey: payIdemKey,
        body: JSON.stringify({
          cashBankAccountId: effectiveCashId,
          businessDate: paymentDate,
          amount: amt,
          orRef: paymentOrRef.trim() || null,
        }),
      });
    },
    onSuccess: (pay) => {
      setPayIdemKey(createIdempotencyKey());
      setPaymentAmount('');
      setPaymentOrRef('');
      qc.invalidateQueries({ queryKey: ['loans-list'] });
      qc.invalidateQueries({ queryKey: ['loan-schedule', selectedLoanId] });
      qc.invalidateQueries({ queryKey: ['loan-payments', selectedLoanId] });
      qc.invalidateQueries({ queryKey: ['loans-past-due'] });
      qc.invalidateQueries({ queryKey: ['lending-treasury'] });
      setNotice({
        tone: 'success',
        text: `Payment ${pay.referenceNo} posted — Penalty ${formatPhp(pay.penaltyAllocated)}, Interest ${formatPhp(pay.interestAllocated)}, Principal ${formatPhp(pay.principalAllocated)}.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const restructureMutation = useMutation({
    mutationFn: () => {
      if (!selectedLoanId) return Promise.reject(new Error('Select a loan first.'));
      if (!restBoardRes.trim()) return Promise.reject(new Error('Board Resolution Reference is mandatory for loan restructures.'));
      return apiRequest<LoanRestructure>(`/api/v1/loans/${selectedLoanId}/restructure`, {
        method: 'POST',
        idempotencyKey: restIdemKey,
        body: JSON.stringify({
          restructureDate: getManilaBusinessDate(),
          newTermMonths: Number(restTerm) || 3,
          newMonthlyInterestRate: (Number(restRatePct) || 2) / 100,
          interestMethod: restMethod,
          boardResolutionRef: restBoardRes.trim(),
          reason: restReason.trim() || 'Board-approved member repayment restructure',
        }),
      });
    },
    onSuccess: (r) => {
      setRestIdemKey(createIdempotencyKey());
      setRestBoardRes('');
      setRestReason('');
      setDrawerTab('schedule');
      qc.invalidateQueries({ queryKey: ['loans-list'] });
      qc.invalidateQueries({ queryKey: ['loan-schedule', selectedLoanId] });
      qc.invalidateQueries({ queryKey: ['loan-restructures', selectedLoanId] });
      setNotice({
        tone: 'success',
        text: `Restructure #${r.restructureNo} recorded under ${r.boardResolutionRef}. Previous schedule preserved as superseded.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const generatePenaltiesMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/loans/servicing/penalties/generate', {
        method: 'POST',
        body: JSON.stringify({}),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['loans-penalties'] });
      qc.invalidateQueries({ queryKey: ['dash-penalties'] });
      setNotice({ tone: 'info', text: 'Generated suggested penalty review queue (zero silent auto-posting).' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const decidePenaltyMutation = useMutation({
    mutationFn: ({ id, decision }: { id: string; decision: 'APPROVED' | 'WAIVED' }) =>
      apiRequest(`/api/v1/loans/servicing/penalties/${id}/decide`, {
        method: 'POST',
        idempotencyKey: `penalty-decide-${id}-${decision}`,
        body: JSON.stringify({ decision, reason: `Officer ${decision.toLowerCase()} via Penalty Review Queue` }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['loans-penalties'] });
      qc.invalidateQueries({ queryKey: ['loans-past-due'] });
      qc.invalidateQueries({ queryKey: ['dash-penalties'] });
      setNotice({ tone: 'success', text: 'Penalty review decision recorded.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Loans &amp; Collections</h2>
          <p className="text-xs text-[#596375]">
            Originate loans under frozen policy snapshots, release net proceeds, inspect amortization schedules, collect payments, and manage arrears.
          </p>
        </div>
        <button
          type="button"
          onClick={() => setShowApply((prev) => !prev)}
          className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
        >
          <PlusCircle className="h-3.5 w-3.5" />
          {showApply ? 'Close Application Form' : 'New Loan Application'}
        </button>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* New Loan Application Form */}
      {showApply ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <h3 className="text-sm font-bold text-[#1E3A5F]">Loan Application (Freezes Active Policy Snapshot)</h3>
          <div className="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-5">
            <div>
              <label htmlFor="ln-member" className="block text-xs font-semibold">Borrower *</label>
              <MemberAutocomplete
                id="ln-member"
                value={memberId}
                selectedLabel={selectedBorrowerLabel}
                placeholder="Search member code or name..."
                onSelect={(m) => {
                  setMemberId(m?.id ?? '');
                  setSelectedBorrowerLabel(m ? `${m.memberCode} — ${m.fullName}` : '');
                  setApplyIdemKey(createIdempotencyKey());
                }}
              />
            </div>
            <div>
              <label htmlFor="ln-product" className="block text-xs font-semibold">Loan Product *</label>
              <select
                id="ln-product"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm"
                value={productCode}
                onChange={(e) => {
                  setProductCode(e.target.value);
                  setApplyIdemKey(createIdempotencyKey());
                }}
              >
                <option value="REGULAR_LOAN">Regular Loan (Flat Add-On)</option>
                <option value="DIMINISHING_LOAN">Diminishing Balance Loan</option>
              </select>
            </div>
            <div>
              <label htmlFor="ln-prin" className="block text-xs font-semibold">Principal (PHP) *</label>
              <input
                id="ln-prin"
                type="number"
                step="0.01"
                min="100"
                placeholder="e.g. 10000"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono text-sm"
                value={principalAmount}
                onChange={(e) => {
                  setPrincipalAmount(e.target.value);
                  setApplyIdemKey(createIdempotencyKey());
                }}
              />
            </div>
            <div>
              <label htmlFor="ln-date" className="block text-xs font-semibold">Application Date</label>
              <input id="ln-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={applicationDate} onChange={(e) => setApplicationDate(e.target.value)} />
            </div>
            <div>
              <label htmlFor="ln-purpose" className="block text-xs font-semibold">Loan Purpose *</label>
              <input id="ln-purpose" placeholder="e.g. Copra harvest working capital" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={purpose} onChange={(e) => setPurpose(e.target.value)} />
            </div>
          </div>
          <div className="mt-4 flex justify-end gap-2">
            <button type="button" onClick={() => setShowApply(false)} className="rounded border border-[#C9CFD7] px-3.5 py-2 text-xs font-semibold text-[#596375]">
              Cancel
            </button>
            <button
              type="button"
              disabled={applyMutation.isPending || !memberId || !principalAmount}
              onClick={() => applyMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {applyMutation.isPending ? 'Submitting...' : 'Submit Loan Application'}
            </button>
          </div>
        </section>
      ) : null}

      {/* Loans Portfolio Table */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-sm font-bold text-[#1E3A5F]">Loan Portfolio ({totalLoans.toLocaleString()})</h3>
          <div className="flex flex-wrap items-center gap-2 text-xs">
            <div className="relative min-w-[180px]">
              <Search className="pointer-events-none absolute left-2.5 top-2 h-3.5 w-3.5 text-[#596375]" />
              <input
                placeholder="Search loan no. or purpose..."
                className="w-full rounded border border-[#C9CFD7] py-1 pl-8 pr-2.5 text-xs"
                value={loanSearch}
                onChange={(e) => {
                  setLoanSearch(e.target.value);
                  setLoanPage(1);
                }}
              />
            </div>
            <span className="text-[#596375]">Disbursement Account:</span>
            <select
              aria-label="Default disbursement account"
              className="rounded border border-[#C9CFD7] px-2 py-1 text-xs"
              value={effectiveCashId}
              onChange={(e) => setCashBankAccountId(e.target.value)}
            >
              {(treasuryQuery.data ?? []).map((a) => (
                <option key={a.id} value={a.id}>{a.accountName} ({formatPhp(a.currentBalance)})</option>
              ))}
            </select>
          </div>
        </div>

        {loanItems.length === 0 ? (
          <div className="mt-4">
            <EmptyState
              title="No loans recorded yet"
              description="Click New Loan Application above to originate a member loan."
            />
          </div>
        ) : (
          <>
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Loan No.</th>
                  <th className="px-3 py-2">Borrower</th>
                  <th className="px-3 py-2">Product &amp; Method</th>
                  <th className="px-3 py-2 text-right">Principal</th>
                  <th className="px-3 py-2 text-right">Net Proceeds</th>
                  <th className="px-3 py-2 text-right">Remaining</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2 text-right">Actions</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9] tabular-nums">
                {loanItems.map((l) => {
                  const borrower = memberMap.get(l.memberId);
                  return (
                    <tr
                      key={l.id}
                      onClick={() => {
                        setSelectedLoanId(l.id);
                        setDrawerTab('schedule');
                      }}
                      className="cursor-pointer transition hover:bg-[#F4F7FB]"
                    >
                      <td className="px-3 py-2.5 font-mono font-semibold text-[#1E3A5F] whitespace-nowrap">{l.loanNo}</td>
                      <td className="px-3 py-2.5 font-semibold text-[#20252B]">
                        {borrower ? `${borrower.memberCode} — ${borrower.fullName}` : l.memberId.slice(0, 8)}
                      </td>
                      <td className="px-3 py-2.5">
                        <span className="font-medium">{formatLoanProduct(l.productCode)}</span>
                        <span className="ml-1.5 text-[11px] text-[#596375]">
                          ({formatInterestMethod(l.interestMethod)} · {formatPercent(l.monthlyInterestRate)}/mo)
                        </span>
                      </td>
                      <td className="px-3 py-2.5 text-right font-mono">{formatPhp(l.principalAmount)}</td>
                      <td className="px-3 py-2.5 text-right font-mono">{formatPhp(l.netProceedsAmount)}</td>
                      <td className="px-3 py-2.5 text-right font-mono font-semibold">{formatPhp(l.remainingPrincipal)}</td>
                      <td className="px-3 py-2.5"><StatusBadge status={l.status} /></td>
                      <td className="px-3 py-2.5 text-right whitespace-nowrap" onClick={(e) => e.stopPropagation()}>
                        <div className="inline-flex items-center gap-1.5">
                          {l.status === 'APPLIED' ? (
                            <button
                              type="button"
                              disabled={approveMutation.isPending}
                              onClick={() => approveMutation.mutate(l.id)}
                              className="rounded bg-amber-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-amber-800 disabled:opacity-50"
                            >
                              Approve
                            </button>
                          ) : null}
                          {l.status === 'APPROVED' ? (
                            <button
                              type="button"
                              disabled={releaseMutation.isPending}
                              onClick={() => releaseMutation.mutate(l.id)}
                              className="rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                            >
                              Release
                            </button>
                          ) : null}
                          <button
                            type="button"
                            onClick={() => {
                              setSelectedLoanId(l.id);
                              setDrawerTab(l.status === 'ACTIVE' || l.status === 'PAST_DUE' || l.status === 'RESTRUCTURED' ? 'payment' : 'schedule');
                            }}
                            className="rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#1E3A5F] hover:text-white"
                          >
                            Details
                          </button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          {totalLoans > loanPageSize ? (
            <div className="mt-3 flex items-center justify-between border-t border-[#E2E5E9] pt-3 text-xs text-[#596375]">
              <span className="tabular-nums">
                Page {loanPage} of {Math.max(1, Math.ceil(totalLoans / loanPageSize))}
              </span>
              <div className="flex gap-1.5">
                <button type="button" disabled={loanPage <= 1} onClick={() => setLoanPage((p) => Math.max(1, p - 1))} className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] disabled:opacity-40">
                  <ChevronLeft className="h-3.5 w-3.5" /> Prev
                </button>
                <button type="button" disabled={loanPage >= Math.ceil(totalLoans / loanPageSize)} onClick={() => setLoanPage((p) => p + 1)} className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] disabled:opacity-40">
                  Next <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          ) : null}
          </>
        )}
      </section>

      {/* Past-Due Monitor & Manual Penalty Review Queue */}
      <div className="grid grid-cols-1 gap-5 lg:grid-cols-2">
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-2">
              <AlertTriangle className="h-4 w-4 text-rose-600" />
              <h3 className="text-sm font-bold text-[#1E3A5F]">Derived Past-Due Monitor</h3>
            </div>
            <button
              type="button"
              disabled={generatePenaltiesMutation.isPending}
              onClick={() => generatePenaltiesMutation.mutate()}
              className="rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
            >
              Generate Penalty Queue
            </button>
          </div>
          {(pastDueQuery.data ?? []).length === 0 ? (
            <div className="mt-3">
              <EmptyState title="Zero past-due installments" description="All active member loan installments are current as of today's Manila business date." />
            </div>
          ) : (
            <div className="mt-3 overflow-x-auto">
              <table className="w-full text-left text-xs tabular-nums">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-2.5 py-2">Loan &amp; Borrower</th>
                    <th className="px-2.5 py-2">Inst #</th>
                    <th className="px-2.5 py-2">Due Date</th>
                    <th className="px-2.5 py-2">DPD</th>
                    <th className="px-2.5 py-2 text-right">Overdue</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(pastDueQuery.data ?? []).map((p) => {
                    const m = memberMap.get(p.memberId);
                    return (
                      <tr key={`${p.loanId}-${p.installmentNo}`}>
                        <td className="px-2.5 py-2">
                          <span className="font-mono font-semibold text-[#1E3A5F]">{p.loanNo}</span>
                          <p className="text-[11px] text-[#596375]">{m ? `${m.memberCode} — ${m.fullName}` : '—'}</p>
                        </td>
                        <td className="px-2.5 py-2">#{p.installmentNo}</td>
                        <td className="px-2.5 py-2 font-mono">{p.dueDate}</td>
                        <td className="px-2.5 py-2 font-semibold text-rose-700">{p.daysPastDue}d</td>
                        <td className="px-2.5 py-2 text-right font-mono font-semibold text-rose-700">{formatPhp(p.totalOverdueAmount)}</td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <h3 className="text-sm font-bold text-[#1E3A5F]">Manual Penalty Review Queue</h3>
          <p className="mt-0.5 text-xs text-[#596375]">Zero silent auto-posting: every late penalty requires explicit approval or Branch Head waiver.</p>
          {(penaltiesQuery.data ?? []).length === 0 ? (
            <div className="mt-3">
              <EmptyState title="No penalty reviews queued" description="Click Generate Penalty Queue when overdue installments exist to prepare review items." />
            </div>
          ) : (
            <div className="mt-3 space-y-2">
              {(penaltiesQuery.data ?? []).map((pr) => {
                const ln = loanMap.get(pr.loanId);
                const borrower = ln ? memberMap.get(ln.memberId) : undefined;
                return (
                  <div key={pr.id} className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] px-3 py-2.5 text-xs">
                    <div>
                      <p className="font-semibold text-[#1E3A5F]">
                        {ln ? ln.loanNo : pr.loanId.slice(0, 8)}{' '}
                        {borrower ? `· ${borrower.memberCode} — ${borrower.fullName}` : ''}
                      </p>
                      <p className="text-[11px] text-[#596375]">
                        {pr.daysPastDue} days overdue · Suggested <strong className="font-mono">{formatPhp(pr.suggestedAmount)}</strong>
                      </p>
                    </div>
                    <div className="flex items-center gap-1.5">
                      <StatusBadge status={pr.status} />
                      {pr.status === 'SUGGESTED' ? (
                        <>
                          <button
                            type="button"
                            disabled={decidePenaltyMutation.isPending}
                            onClick={() => decidePenaltyMutation.mutate({ id: pr.id, decision: 'APPROVED' })}
                            className="rounded bg-amber-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-amber-800 disabled:opacity-50"
                          >
                            Approve
                          </button>
                          <button
                            type="button"
                            disabled={decidePenaltyMutation.isPending}
                            onClick={() => decidePenaltyMutation.mutate({ id: pr.id, decision: 'WAIVED' })}
                            className="rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
                          >
                            Waive
                          </button>
                        </>
                      ) : null}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </section>
      </div>

      {/* Loan Detail & Amortization Schedule Slide-Over Drawer */}
      <SlideOverDrawer
        open={Boolean(selectedLoan)}
        title={selectedLoan ? `${selectedLoan.loanNo} — ${formatLoanProduct(selectedLoan.productCode)}` : 'Loan Details'}
        subtitle={
          selectedLoan
            ? `${memberMap.get(selectedLoan.memberId)?.memberCode ?? ''} ${memberMap.get(selectedLoan.memberId)?.fullName ?? ''} · ${formatInterestMethod(selectedLoan.interestMethod)} @ ${formatPercent(selectedLoan.monthlyInterestRate)}/mo for ${selectedLoan.termMonths} mos`
            : undefined
        }
        onClose={() => setSelectedLoanId(null)}
        headerActions={
          selectedLoan && selectedLoan.releaseDate && canDownloadDisclosure ? (
            <a
              href={`/api/v1/documents/loans/${selectedLoan.id}/disclosure.pdf`}
              target="_blank"
              rel="noreferrer"
              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49]"
            >
              <FileText className="h-3.5 w-3.5" />
              Disclosure PDF
            </a>
          ) : null
        }
      >
        {selectedLoan ? (
          <div className="space-y-5">
            {/* Deductions & Balance Breakdown */}
            <div className="grid grid-cols-2 gap-2.5 sm:grid-cols-3">
              <div className="rounded border border-[#E2E5E9] bg-[#FAFBF9] p-2.5 text-xs">
                <p className="text-[#596375]">Gross Principal</p>
                <p className="mt-0.5 font-mono font-bold text-[#1E3A5F] tabular-nums">{formatPhp(selectedLoan.principalAmount)}</p>
              </div>
              <div className="rounded border border-[#E2E5E9] bg-[#FAFBF9] p-2.5 text-xs">
                <p className="text-[#596375]">Service Charge</p>
                <p className="mt-0.5 font-mono font-semibold tabular-nums">{formatPhp(selectedLoan.serviceChargeAmount)}</p>
              </div>
              <div className="rounded border border-[#E2E5E9] bg-[#FAFBF9] p-2.5 text-xs">
                <p className="text-[#596375]">Savings / CBU Retention</p>
                <p className="mt-0.5 font-mono font-semibold tabular-nums">
                  {formatPhp(selectedLoan.savingsRetentionAmount)} / {formatPhp(selectedLoan.cbuRetentionAmount)}
                </p>
              </div>
              <div className="rounded border border-[#C5D4E6] bg-[#EEF4FA] p-2.5 text-xs">
                <p className="text-[#1E3A5F]">Net Cash Proceeds</p>
                <p className="mt-0.5 font-mono font-bold text-[#1E3A5F] tabular-nums">{formatPhp(selectedLoan.netProceedsAmount)}</p>
              </div>
              <div className="rounded border border-[#E2E5E9] bg-white p-2.5 text-xs">
                <p className="text-[#596375]">Remaining Principal</p>
                <p className="mt-0.5 font-mono font-bold text-[#20252B] tabular-nums">{formatPhp(selectedLoan.remainingPrincipal)}</p>
              </div>
              <div className="rounded border border-[#E2E5E9] bg-white p-2.5 text-xs">
                <p className="text-[#596375]">Status</p>
                <div className="mt-1"><StatusBadge status={selectedLoan.status} /></div>
              </div>
            </div>

            {selectedLoan.status === 'APPROVED' ? (
              <div className="rounded-md border border-emerald-200 bg-emerald-50 p-3.5 text-xs">
                <p className="font-bold text-emerald-900">Ready for Loan Release</p>
                <div className="mt-2 flex flex-wrap gap-2">
                  <input
                    placeholder="Cash Voucher No. (optional)"
                    className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs"
                    value={releaseCvRef}
                    onChange={(e) => setReleaseCvRef(e.target.value)}
                  />
                  <button
                    type="button"
                    disabled={releaseMutation.isPending}
                    onClick={() => releaseMutation.mutate(selectedLoan.id)}
                    className="rounded bg-emerald-700 px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                  >
                    {releaseMutation.isPending ? 'Releasing...' : `Release ${formatPhp(selectedLoan.netProceedsAmount)} Now`}
                  </button>
                </div>
              </div>
            ) : null}

            {/* Drawer Sub-Tabs */}
            <div className="flex gap-2 border-b border-[#E2E5E9] pb-2">
              <button
                type="button"
                onClick={() => setDrawerTab('schedule')}
                className={`rounded px-3 py-1.5 text-xs font-semibold ${drawerTab === 'schedule' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-[#F4F5F7]'}`}
              >
                Amortization Schedule ({(scheduleQuery.data ?? []).filter((s) => !s.isSuperseded).length})
              </button>
              <button
                type="button"
                onClick={() => setDrawerTab('payment')}
                className={`rounded px-3 py-1.5 text-xs font-semibold ${drawerTab === 'payment' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-[#F4F5F7]'}`}
              >
                Collect Payment &amp; History ({(paymentsQuery.data ?? []).length})
              </button>
              <button
                type="button"
                onClick={() => setDrawerTab('restructure')}
                className={`inline-flex items-center gap-1 rounded px-3 py-1.5 text-xs font-semibold ${drawerTab === 'restructure' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-[#F4F5F7]'}`}
              >
                <RefreshCw className="h-3 w-3" />
                Restructure ({selectedLoan.restructureCount})
              </button>
            </div>

            {drawerTab === 'schedule' ? (
              (scheduleQuery.data ?? []).length === 0 ? (
                <EmptyState title="No amortization schedule yet" description="The amortization schedule is generated upon loan release." />
              ) : (
                <div className="overflow-x-auto">
                  <table className="w-full text-left text-xs tabular-nums">
                    <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                      <tr>
                        <th className="px-2 py-1.5">#</th>
                        <th className="px-2 py-1.5">Due Date</th>
                        <th className="px-2 py-1.5 text-right">Principal</th>
                        <th className="px-2 py-1.5 text-right">Interest</th>
                        <th className="px-2 py-1.5 text-right">Paid</th>
                        <th className="px-2 py-1.5">State</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-[#E2E5E9]">
                      {(scheduleQuery.data ?? []).map((row) => {
                        const totalDue = row.principalDue + row.interestDue + row.penaltyAssessed;
                        const totalPaid = row.principalPaid + row.interestPaid + row.penaltyPaid;
                        const fullyPaid = totalPaid >= totalDue && totalDue > 0;
                        return (
                          <tr key={row.id} className={row.isSuperseded ? 'bg-[#F7F7F5] text-[#596375] line-through' : ''}>
                            <td className="px-2 py-1.5">{row.installmentNo}</td>
                            <td className="px-2 py-1.5 font-mono">{row.dueDate}</td>
                            <td className="px-2 py-1.5 text-right font-mono">{formatPhp(row.principalDue)}</td>
                            <td className="px-2 py-1.5 text-right font-mono">{formatPhp(row.interestDue)}</td>
                            <td className="px-2 py-1.5 text-right font-mono">{formatPhp(totalPaid)}</td>
                            <td className="px-2 py-1.5">
                              {row.isSuperseded ? (
                                <StatusBadge status="SUPERSEDED" />
                              ) : fullyPaid ? (
                                <StatusBadge status="PAID" />
                              ) : (
                                <StatusBadge status="ACTIVE" label="Open" tone="navy" />
                              )}
                            </td>
                          </tr>
                        );
                      })}
                    </tbody>
                  </table>
                </div>
              )
            ) : null}

            {drawerTab === 'payment' ? (
              <div className="space-y-4">
                {selectedLoan.status === 'ACTIVE' || selectedLoan.status === 'PAST_DUE' || selectedLoan.status === 'RESTRUCTURED' ? (
                  <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4">
                    <h4 className="text-xs font-bold text-[#1E3A5F]">Collect Loan Repayment</h4>
                    <div className="mt-2.5 grid grid-cols-1 gap-2.5 sm:grid-cols-2">
                      <div>
                        <label htmlFor="pay-acct" className="block text-[11px] font-semibold">Receiving Account</label>
                        <select id="pay-acct" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={effectiveCashId} onChange={(e) => setCashBankAccountId(e.target.value)}>
                          {(treasuryQuery.data ?? []).map((a) => (
                            <option key={a.id} value={a.id}>{a.accountName}</option>
                          ))}
                        </select>
                      </div>
                      <div>
                        <label htmlFor="pay-amt" className="block text-[11px] font-semibold">Amount Received (PHP) *</label>
                        <input
                          id="pay-amt"
                          type="number"
                          step="0.01"
                          min="0.01"
                          placeholder="0.00"
                          className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs"
                          value={paymentAmount}
                          onChange={(e) => {
                            setPaymentAmount(e.target.value);
                            setPayIdemKey(createIdempotencyKey());
                          }}
                        />
                      </div>
                      <div>
                        <label htmlFor="pay-date" className="block text-[11px] font-semibold">Business Date</label>
                        <input id="pay-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={paymentDate} onChange={(e) => setPaymentDate(e.target.value)} />
                      </div>
                      <div>
                        <label htmlFor="pay-or" className="block text-[11px] font-semibold">Physical BIR OR Ref (optional)</label>
                        <input id="pay-or" placeholder="e.g. OR-2026-0190" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={paymentOrRef} onChange={(e) => setPaymentOrRef(e.target.value)} />
                      </div>
                    </div>
                    <p className="mt-2 text-[11px] text-[#596375]">
                      Waterfall allocation follows frozen loan policy: Penalty → Interest → Principal.
                    </p>
                    <button
                      type="button"
                      disabled={collectPaymentMutation.isPending || !paymentAmount}
                      onClick={() => collectPaymentMutation.mutate()}
                      className="mt-3 rounded bg-emerald-700 px-4 py-1.5 text-xs font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                    >
                      {collectPaymentMutation.isPending ? 'Posting Payment...' : 'Post Loan Payment'}
                    </button>
                  </div>
                ) : null}

                <div>
                  <h4 className="text-xs font-bold text-[#1E3A5F]">Recorded Payments</h4>
                  {(paymentsQuery.data ?? []).length === 0 ? (
                    <div className="mt-2">
                      <EmptyState title="No payments recorded yet" description="Collected loan repayments and their exact Principal/Interest/Penalty splits appear here." />
                    </div>
                  ) : (
                    <div className="mt-2 space-y-1.5">
                      {(paymentsQuery.data ?? []).map((p) => (
                        <div key={p.id} className="flex items-center justify-between rounded border border-[#E2E5E9] px-3 py-2 text-xs tabular-nums">
                          <div>
                            <p className="font-mono font-semibold text-[#1E3A5F]">{p.referenceNo} {p.orRef ? `· ${p.orRef}` : ''}</p>
                            <p className="text-[11px] text-[#596375]">
                              {p.businessDate} · Prin {formatPhp(p.principalAllocated)} · Int {formatPhp(p.interestAllocated)} · Pen {formatPhp(p.penaltyAllocated)}
                            </p>
                          </div>
                          <span className="font-mono font-bold">{formatPhp(p.amountReceived)}</span>
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            ) : null}

            {drawerTab === 'restructure' ? (
              <div className="space-y-4">
                <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4">
                  <h4 className="text-xs font-bold text-[#1E3A5F]">Immutable Loan Restructure (Board Resolution Required)</h4>
                  <p className="mt-0.5 text-[11px] text-[#596375]">
                    Preserves the prior schedule as superseded and builds a new schedule over the remaining principal ({formatPhp(selectedLoan.remainingPrincipal)}).
                  </p>
                  <div className="mt-3 grid grid-cols-1 gap-2.5 sm:grid-cols-2">
                    <div>
                      <label htmlFor="rest-term" className="block text-[11px] font-semibold">New Term (Months)</label>
                      <input id="rest-term" type="number" min="1" max="60" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={restTerm} onChange={(e) => { setRestTerm(e.target.value); setRestIdemKey(createIdempotencyKey()); }} />
                    </div>
                    <div>
                      <label htmlFor="rest-rate" className="block text-[11px] font-semibold">Monthly Interest Rate (%)</label>
                      <input id="rest-rate" type="number" step="0.1" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={restRatePct} onChange={(e) => { setRestRatePct(e.target.value); setRestIdemKey(createIdempotencyKey()); }} />
                    </div>
                    <div>
                      <label htmlFor="rest-method" className="block text-[11px] font-semibold">Interest Method</label>
                      <select id="rest-method" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={restMethod} onChange={(e) => setRestMethod(e.target.value)}>
                        <option value="FLAT_ADD_ON">Flat Add-On</option>
                        <option value="DIMINISHING_BALANCE">Diminishing Balance</option>
                      </select>
                    </div>
                    <div>
                      <label htmlFor="rest-br" className="block text-[11px] font-semibold">Board Resolution Ref *</label>
                      <input id="rest-br" placeholder="e.g. BR-2026-REST-01" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={restBoardRes} onChange={(e) => setRestBoardRes(e.target.value)} />
                    </div>
                    <div className="sm:col-span-2">
                      <label htmlFor="rest-reason" className="block text-[11px] font-semibold">Restructure Reason *</label>
                      <input id="rest-reason" placeholder="Documented borrower hardship or harvest delay" className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={restReason} onChange={(e) => setRestReason(e.target.value)} />
                    </div>
                  </div>
                  <button
                    type="button"
                    disabled={restructureMutation.isPending || !restBoardRes.trim()}
                    onClick={() => restructureMutation.mutate()}
                    className="mt-3 rounded bg-[#1E3A5F] px-4 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                  >
                    {restructureMutation.isPending ? 'Restructuring...' : 'Approve & Execute Restructure'}
                  </button>
                </div>

                {(restructuresQuery.data ?? []).length > 0 ? (
                  <div className="space-y-1.5">
                    <h4 className="text-xs font-bold text-[#1E3A5F]">Restructure Audit History</h4>
                    {(restructuresQuery.data ?? []).map((r) => (
                      <div key={r.id} className="rounded border border-[#E2E5E9] p-2.5 text-xs">
                        <p className="font-semibold text-[#1E3A5F]">
                          Restructure #{r.restructureNo} · {r.restructureDate} · {r.boardResolutionRef}
                        </p>
                        <p className="text-[11px] text-[#596375]">
                          {formatPhp(r.newPrincipalBalance)} over {r.newTermMonths} mos @ {formatPercent(r.newMonthlyInterestRate)}/mo ({formatInterestMethod(r.interestMethod)}) — {r.reason}
                        </p>
                      </div>
                    ))}
                  </div>
                ) : null}
              </div>
            ) : null}
          </div>
        ) : null}
      </SlideOverDrawer>
    </div>
  );
}
