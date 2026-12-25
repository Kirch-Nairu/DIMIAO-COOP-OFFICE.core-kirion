import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownCircle, ArrowUpCircle, CheckCircle2, RotateCcw, Users, Wallet, XCircle } from 'lucide-react';
import { apiRequest, createIdempotencyKey, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, MemberAutocomplete, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';
import { formatStatusLabel, hasRole, ROLES } from '../../shared/coopLabels';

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

interface CapitalAccount {
  id: string;
  memberId: string;
  accountType: string;
  currentBalance: number;
}

interface CapitalLedgerEntry {
  id: string;
  referenceNo: string;
  accountType: string;
  businessDate: string;
  entryType: string;
  amount: number;
  runningBalance: number;
  orCvRef: string | null;
  sourceModule: string;
}

interface WithdrawalRequest {
  id: string;
  memberId: string;
  accountType: string;
  cashBankAccountId: string;
  amount: number;
  businessDate: string;
  cvRef: string | null;
  boardResolutionRef: string | null;
  reason: string;
  status: string;
}

interface MemberCapitalBalanceRow {
  memberId: string;
  memberCode: string;
  fullName: string;
  membershipStatus: string;
  cbuBalance: number;
  savingsBalance: number;
  totalBalance: number;
}

interface CapitalReversalRequest {
  id: string;
  entryId: string;
  memberId: string;
  accountType: string;
  businessDate: string;
  reason: string;
  status: string;
}

export function CapitalDepositsPage({ userRole }: { userRole?: string }) {
  const qc = useQueryClient();
  const canApproveCapital = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.SystemAdmin]);
  const canExportCapital = hasRole(userRole, [ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const [memberId, setMemberId] = useState('');
  const [selectedMemberLabel, setSelectedMemberLabel] = useState('');
  const [activeTab, setActiveTab] = useState<'deposit' | 'withdrawal'>('deposit');

  // Shared transaction inputs
  const [accountType, setAccountType] = useState<'CBU' | 'SAVINGS'>('CBU');
  const [cashBankAccountId, setCashBankAccountId] = useState('');
  const [amount, setAmount] = useState('');
  const [orCvRef, setOrCvRef] = useState('');
  const [boardResolutionRef, setBoardResolutionRef] = useState('');
  const [remarks, setRemarks] = useState('');
  const [businessDate, setBusinessDate] = useState(getManilaBusinessDate());
  const [depositIdemKey, setDepositIdemKey] = useState(() => createIdempotencyKey());
  const [withdrawIdemKey, setWithdrawIdemKey] = useState(() => createIdempotencyKey());
  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  // Reject withdrawal modal
  const [rejectTarget, setRejectTarget] = useState<WithdrawalRequest | null>(null);
  const [rejectReason, setRejectReason] = useState('');

  // Reverse deposit modal
  const [reverseTarget, setReverseTarget] = useState<CapitalLedgerEntry | null>(null);
  const [reverseReason, setReverseReason] = useState('');
  const [reverseDate, setReverseDate] = useState(getManilaBusinessDate());
  const [reverseIdemKey, setReverseIdemKey] = useState(() => createIdempotencyKey());

  // All-members balances toggle & search
  const [showAllBalances, setShowAllBalances] = useState(false);
  const [balancesSearch, setBalancesSearch] = useState('');

  const membersQuery = useQuery({
    queryKey: ['capital-members'],
    queryFn: () => apiRequest<MemberSummary[]>('/api/v1/members?limit=500'),
  });

  const treasuryQuery = useQuery({
    queryKey: ['capital-treasury'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const memberAccountsQuery = useQuery({
    queryKey: ['capital-member-accounts', memberId],
    queryFn: () => apiRequest<CapitalAccount[]>(`/api/v1/capital/members/${memberId}/accounts`),
    enabled: Boolean(memberId),
  });

  const memberLedgerQuery = useQuery({
    queryKey: ['capital-member-ledger', memberId],
    queryFn: () => apiRequest<CapitalLedgerEntry[]>(`/api/v1/capital/members/${memberId}/ledger?limit=50`),
    enabled: Boolean(memberId),
  });

  const withdrawalsQuery = useQuery({
    queryKey: ['capital-withdrawals'],
    queryFn: () => apiRequest<WithdrawalRequest[]>('/api/v1/capital/withdrawals'),
  });

  const reversalsQuery = useQuery({
    queryKey: ['capital-reversals'],
    queryFn: () => apiRequest<CapitalReversalRequest[]>('/api/v1/capital/reversals'),
  });

  const allBalancesQuery = useQuery({
    queryKey: ['capital-all-balances'],
    queryFn: () => apiRequest<MemberCapitalBalanceRow[]>('/api/v1/capital/balances'),
    enabled: showAllBalances,
  });

  const filteredBalances = useMemo(() => {
    const q = balancesSearch.trim().toLowerCase();
    const rows = allBalancesQuery.data ?? [];
    if (!q) return rows;
    return rows.filter(
      (r) =>
        r.memberCode.toLowerCase().includes(q) ||
        r.fullName.toLowerCase().includes(q) ||
        r.membershipStatus.toLowerCase().includes(q),
    );
  }, [allBalancesQuery.data, balancesSearch]);

  const memberById = useMemo(() => {
    const map = new Map<string, MemberSummary>();
    for (const m of membersQuery.data ?? []) map.set(m.id, m);
    return map;
  }, [membersQuery.data]);

  const effectiveCashId = cashBankAccountId || (treasuryQuery.data?.[0]?.id ?? '');
  const cbuBalance = (memberAccountsQuery.data ?? []).find((a) => a.accountType === 'CBU')?.currentBalance ?? 0;
  const savingsBalance = (memberAccountsQuery.data ?? []).find((a) => a.accountType === 'SAVINGS')?.currentBalance ?? 0;

  const depositMutation = useMutation({
    mutationFn: () => {
      if (!memberId) return Promise.reject(new Error('Select a cooperative member first.'));
      if (!effectiveCashId) return Promise.reject(new Error('Select a Cash/Bank receiving account.'));
      const numericAmt = Number(amount);
      if (!numericAmt || numericAmt <= 0) return Promise.reject(new Error('Enter a positive deposit amount.'));
      return apiRequest('/api/v1/capital/deposits', {
        method: 'POST',
        idempotencyKey: depositIdemKey,
        body: JSON.stringify({
          memberId,
          accountType,
          cashBankAccountId: effectiveCashId,
          businessDate,
          amount: numericAmt,
          orRef: orCvRef.trim() || null,
          remarks: remarks.trim() || null,
        }),
      });
    },
    onSuccess: () => {
      setDepositIdemKey(createIdempotencyKey());
      setAmount('');
      setOrCvRef('');
      setRemarks('');
      qc.invalidateQueries({ queryKey: ['capital-member-accounts', memberId] });
      qc.invalidateQueries({ queryKey: ['capital-member-ledger', memberId] });
      qc.invalidateQueries({ queryKey: ['capital-treasury'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: `Recorded ${formatStatusLabel(accountType)} deposit and posted balanced GL entry.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const requestWithdrawalMutation = useMutation({
    mutationFn: () => {
      if (!memberId) return Promise.reject(new Error('Select a cooperative member first.'));
      if (!effectiveCashId) return Promise.reject(new Error('Select a disbursing Cash/Bank account.'));
      const numericAmt = Number(amount);
      if (!numericAmt || numericAmt <= 0) return Promise.reject(new Error('Enter a positive withdrawal amount.'));
      if (!remarks.trim()) return Promise.reject(new Error('Enter a documented reason for the withdrawal request.'));
      return apiRequest<WithdrawalRequest>('/api/v1/capital/withdrawals', {
        method: 'POST',
        idempotencyKey: withdrawIdemKey,
        body: JSON.stringify({
          memberId,
          accountType,
          cashBankAccountId: effectiveCashId,
          businessDate,
          amount: numericAmt,
          cvRef: orCvRef.trim() || null,
          boardResolutionRef: boardResolutionRef.trim() || null,
          reason: remarks.trim(),
        }),
      });
    },
    onSuccess: (req) => {
      setWithdrawIdemKey(createIdempotencyKey());
      setAmount('');
      setOrCvRef('');
      setBoardResolutionRef('');
      setRemarks('');
      qc.invalidateQueries({ queryKey: ['capital-withdrawals'] });
      qc.invalidateQueries({ queryKey: ['capital-member-accounts', memberId] });
      qc.invalidateQueries({ queryKey: ['capital-member-ledger', memberId] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({
        tone: 'success',
        text:
          req.status === 'PENDING_APPROVAL'
            ? 'Withdrawal request submitted for dual-control Branch Head approval.'
            : 'Withdrawal posted and disbursed.',
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveWithdrawalMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest(`/api/v1/capital/withdrawals/${id}/approve`, {
        method: 'POST',
        idempotencyKey: `approve-withdrawal-${id}`,
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['capital-withdrawals'] });
      qc.invalidateQueries({ queryKey: ['capital-member-accounts'] });
      qc.invalidateQueries({ queryKey: ['capital-member-ledger'] });
      qc.invalidateQueries({ queryKey: ['capital-treasury'] });
      qc.invalidateQueries({ queryKey: ['capital-all-balances'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Withdrawal approved, disbursed, and posted atomically to GL & Treasury.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const rejectWithdrawalMutation = useMutation({
    mutationFn: () => {
      if (!rejectTarget) return Promise.reject(new Error('No withdrawal selected.'));
      if (!rejectReason.trim()) return Promise.reject(new Error('Enter a documented rejection reason.'));
      return apiRequest(`/api/v1/capital/withdrawals/${rejectTarget.id}/reject`, {
        method: 'POST',
        body: JSON.stringify({ reason: rejectReason.trim() }),
      });
    },
    onSuccess: () => {
      setRejectTarget(null);
      setRejectReason('');
      qc.invalidateQueries({ queryKey: ['capital-withdrawals'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Withdrawal request rejected.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const requestReversalMutation = useMutation({
    mutationFn: () => {
      if (!reverseTarget) return Promise.reject(new Error('No deposit entry selected.'));
      if (!reverseReason.trim()) return Promise.reject(new Error('Enter a documented reversal reason.'));
      return apiRequest(`/api/v1/capital/entries/${reverseTarget.id}/reverse-request`, {
        method: 'POST',
        idempotencyKey: reverseIdemKey,
        body: JSON.stringify({ businessDate: reverseDate, reason: reverseReason.trim() }),
      });
    },
    onSuccess: () => {
      setReverseTarget(null);
      setReverseReason('');
      setReverseIdemKey(createIdempotencyKey());
      qc.invalidateQueries({ queryKey: ['capital-reversals'] });
      setNotice({ tone: 'success', text: 'Deposit reversal request submitted for dual-control approval.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveReversalMutation = useMutation({
    mutationFn: (entryId: string) =>
      apiRequest(`/api/v1/capital/entries/${entryId}/approve`, {
        method: 'POST',
        idempotencyKey: `approve-cap-rev-${entryId}`,
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['capital-reversals'] });
      qc.invalidateQueries({ queryKey: ['capital-member-accounts'] });
      qc.invalidateQueries({ queryKey: ['capital-member-ledger'] });
      qc.invalidateQueries({ queryKey: ['capital-treasury'] });
      qc.invalidateQueries({ queryKey: ['capital-all-balances'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Deposit reversal approved: subledger, treasury, GL, and BIR OR serial updated atomically.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Share Capital (CBU) &amp; Member Savings</h2>
          <p className="text-xs text-[#596375]">
            Select a member to inspect live CBU and Savings balances, post deposits, request withdrawals, and approve dual-control disbursements.
          </p>
        </div>
        {canExportCapital ? (
          <a
            href="/api/v1/exports/capital-balances.csv"
            download
            className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
          >
            Export CBU &amp; Savings CSV
          </a>
        ) : null}
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Member Selector & Live Balances */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="grid grid-cols-1 gap-4 lg:grid-cols-3">
          <div>
            <label htmlFor="cap-member" className="block text-xs font-semibold text-[#20252B]">
              Select Cooperative Member
            </label>
            <MemberAutocomplete
              id="cap-member"
              value={memberId}
              selectedLabel={selectedMemberLabel}
              placeholder="Search member code or name..."
              onSelect={(m) => {
                setMemberId(m?.id ?? '');
                setSelectedMemberLabel(m ? `${m.memberCode} — ${m.fullName}` : '');
                setDepositIdemKey(createIdempotencyKey());
                setWithdrawIdemKey(createIdempotencyKey());
              }}
            />
          </div>

          <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] px-4 py-3">
            <p className="text-[11px] font-semibold text-[#596375]">Share Capital (CBU) Balance</p>
            <p className="mt-1 font-mono text-lg font-bold text-[#1E3A5F] tabular-nums">
              {memberId ? formatPhp(cbuBalance) : '—'}
            </p>
          </div>

          <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] px-4 py-3">
            <p className="text-[11px] font-semibold text-[#596375]">Savings Deposit Balance</p>
            <p className="mt-1 font-mono text-lg font-bold text-[#1E3A5F] tabular-nums">
              {memberId ? formatPhp(savingsBalance) : '—'}
            </p>
          </div>
        </div>

        {/* Tabbed Deposit / Withdrawal Form */}
        <div className="mt-5 border-t border-[#E2E5E9] pt-4">
          <div className="flex gap-2">
            <button
              type="button"
              onClick={() => setActiveTab('deposit')}
              className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
                activeTab === 'deposit' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
              }`}
            >
              <ArrowDownCircle className="h-3.5 w-3.5" />
              Record Deposit
            </button>
            <button
              type="button"
              onClick={() => setActiveTab('withdrawal')}
              className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
                activeTab === 'withdrawal' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
              }`}
            >
              <ArrowUpCircle className="h-3.5 w-3.5" />
              Request Withdrawal
            </button>
          </div>

          <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
            <div>
              <label htmlFor="cap-acct-type" className="block text-xs font-semibold">Account Type</label>
              <select
                id="cap-acct-type"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={accountType}
                onChange={(e) => {
                  setAccountType(e.target.value as 'CBU' | 'SAVINGS');
                  setDepositIdemKey(createIdempotencyKey());
                  setWithdrawIdemKey(createIdempotencyKey());
                }}
              >
                <option value="CBU">Share Capital (CBU)</option>
                <option value="SAVINGS">Member Savings Deposit</option>
              </select>
            </div>

            <div>
              <label htmlFor="cap-cash-acct" className="block text-xs font-semibold">
                {activeTab === 'deposit' ? 'Receiving Cash / Bank Account' : 'Disbursing Cash / Bank Account'}
              </label>
              <select
                id="cap-cash-acct"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={effectiveCashId}
                onChange={(e) => setCashBankAccountId(e.target.value)}
              >
                {(treasuryQuery.data ?? []).map((a) => (
                  <option key={a.id} value={a.id}>
                    {a.accountName} ({formatPhp(a.currentBalance)})
                  </option>
                ))}
              </select>
            </div>

            <div>
              <label htmlFor="cap-amount" className="block text-xs font-semibold">Amount (PHP)</label>
              <input
                id="cap-amount"
                type="number"
                step="0.01"
                min="0.01"
                placeholder="0.00"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm tabular-nums"
                value={amount}
                onChange={(e) => {
                  setAmount(e.target.value);
                  setDepositIdemKey(createIdempotencyKey());
                  setWithdrawIdemKey(createIdempotencyKey());
                }}
              />
            </div>

            <div>
              <label htmlFor="cap-date" className="block text-xs font-semibold">Business Date</label>
              <input
                id="cap-date"
                type="date"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={businessDate}
                onChange={(e) => setBusinessDate(e.target.value)}
              />
            </div>

            <div>
              <label htmlFor="cap-ref" className="block text-xs font-semibold">
                {activeTab === 'deposit' ? 'Physical BIR OR No. (optional)' : 'Cash Voucher No. (optional)'}
              </label>
              <input
                id="cap-ref"
                placeholder={activeTab === 'deposit' ? 'e.g. OR-2026-0012' : 'e.g. CV-2026-0045'}
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={orCvRef}
                onChange={(e) => setOrCvRef(e.target.value)}
              />
            </div>

            <div>
              <label htmlFor="cap-remarks" className="block text-xs font-semibold">
                {activeTab === 'deposit' ? 'Remarks (optional)' : 'Withdrawal Reason *'}
              </label>
              <input
                id="cap-remarks"
                placeholder={activeTab === 'deposit' ? 'Monthly CBU build-up' : 'Member emergency medical need'}
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={remarks}
                onChange={(e) => setRemarks(e.target.value)}
              />
            </div>

            {activeTab === 'withdrawal' && accountType === 'CBU' ? (
              <div>
                <label htmlFor="cap-br-ref" className="block text-xs font-semibold">
                  Board Resolution Ref (required for active CBU excess)
                </label>
                <input
                  id="cap-br-ref"
                  placeholder="e.g. BR-2026-014"
                  className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                  value={boardResolutionRef}
                  onChange={(e) => setBoardResolutionRef(e.target.value)}
                />
              </div>
            ) : null}
          </div>

          <div className="mt-4">
            {activeTab === 'deposit' ? (
              <button
                type="button"
                disabled={depositMutation.isPending || !memberId || !amount}
                onClick={() => depositMutation.mutate()}
                className="rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
              >
                {depositMutation.isPending ? 'Posting Deposit...' : 'Post Deposit & Auto-Journal'}
              </button>
            ) : (
              <button
                type="button"
                disabled={requestWithdrawalMutation.isPending || !memberId || !amount || !remarks.trim()}
                onClick={() => requestWithdrawalMutation.mutate()}
                className="rounded bg-amber-700 px-5 py-2 text-xs font-semibold text-white hover:bg-amber-800 disabled:opacity-50"
              >
                {requestWithdrawalMutation.isPending ? 'Submitting...' : 'Submit Withdrawal Request'}
              </button>
            )}
          </div>
        </div>
      </section>

      {/* Member Capital Ledger */}
      {memberId ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex items-center gap-2">
            <Wallet className="h-4 w-4 text-[#1E3A5F]" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">
              Member Capital &amp; Savings Ledger — {selectedMemberLabel || (memberById.get(memberId) ? `${memberById.get(memberId)!.memberCode} (${memberById.get(memberId)!.fullName})` : memberId.slice(0, 8))}
            </h3>
          </div>
          {(memberLedgerQuery.data ?? []).length === 0 ? (
            <div className="mt-3">
              <EmptyState title="No capital ledger entries yet" description="Deposits, loan retention credits, and withdrawals for this member will appear here." />
            </div>
          ) : (
            <div className="mt-3 overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2">Date</th>
                    <th className="px-3 py-2">Ref No.</th>
                    <th className="px-3 py-2">Account</th>
                    <th className="px-3 py-2">Entry</th>
                    <th className="px-3 py-2">OR / CV</th>
                    <th className="px-3 py-2 text-right">Amount</th>
                    <th className="px-3 py-2 text-right">Running Balance</th>
                    <th className="px-3 py-2 text-right">Action</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9] tabular-nums">
                  {(memberLedgerQuery.data ?? []).map((e) => (
                    <tr key={e.id}>
                      <td className="px-3 py-2 font-mono whitespace-nowrap">{e.businessDate}</td>
                      <td className="px-3 py-2 font-mono">{e.referenceNo}</td>
                      <td className="px-3 py-2"><StatusBadge status={e.accountType} /></td>
                      <td className="px-3 py-2">{formatStatusLabel(e.entryType)}</td>
                      <td className="px-3 py-2 font-mono text-[#596375]">{e.orCvRef ?? '—'}</td>
                      <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(e.amount)}</td>
                      <td className="px-3 py-2 text-right font-mono">{formatPhp(e.runningBalance)}</td>
                      <td className="px-3 py-2 text-right">
                        {e.entryType === 'DEPOSIT' && e.sourceModule === 'CapitalDeposits' ? (
                          <button
                            type="button"
                            onClick={() => {
                              setReverseTarget(e);
                              setReverseReason('');
                              setReverseDate(getManilaBusinessDate());
                              setReverseIdemKey(createIdempotencyKey());
                            }}
                            className="inline-flex items-center gap-1 rounded border border-rose-300 px-2 py-0.5 text-[11px] font-semibold text-rose-700 hover:bg-rose-50"
                          >
                            <RotateCcw className="h-3 w-3" />
                            Reverse
                          </button>
                        ) : (
                          <span className="text-[#596375]">—</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      ) : null}

      {/* Withdrawal Approval Queue */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex items-center gap-2">
          <CheckCircle2 className="h-4 w-4 text-[#1E3A5F]" />
          <h3 className="text-sm font-bold text-[#1E3A5F]">Withdrawal Requests &amp; Dual-Control Approval Queue</h3>
        </div>
        {(withdrawalsQuery.data ?? []).length === 0 ? (
          <div className="mt-3">
            <EmptyState
              title="No withdrawal requests in queue"
              description="Pending and historical member CBU/Savings withdrawal requests will appear here for maker-checker sign-off."
            />
          </div>
        ) : (
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Date</th>
                  <th className="px-3 py-2">Member</th>
                  <th className="px-3 py-2">Account</th>
                  <th className="px-3 py-2 text-right">Amount</th>
                  <th className="px-3 py-2">Reason</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(withdrawalsQuery.data ?? []).map((w) => {
                  const m = memberById.get(w.memberId);
                  return (
                    <tr key={w.id}>
                      <td className="px-3 py-2 font-mono whitespace-nowrap">{w.businessDate}</td>
                      <td className="px-3 py-2 font-semibold">
                        {m ? `${m.memberCode} — ${m.fullName}` : w.memberId.slice(0, 8)}
                      </td>
                      <td className="px-3 py-2"><StatusBadge status={w.accountType} /></td>
                      <td className="px-3 py-2 text-right font-mono font-semibold tabular-nums">{formatPhp(w.amount)}</td>
                      <td className="px-3 py-2 text-[#596375]">{w.reason}</td>
                      <td className="px-3 py-2"><StatusBadge status={w.status} /></td>
                      <td className="px-3 py-2 text-right">
                        {w.status === 'PENDING_APPROVAL' ? (
                          canApproveCapital ? (
                            <div className="inline-flex items-center gap-1.5">
                              <button
                                type="button"
                                disabled={approveWithdrawalMutation.isPending}
                                onClick={() => approveWithdrawalMutation.mutate(w.id)}
                                className="rounded bg-emerald-700 px-3 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                              >
                                Approve &amp; Disburse
                              </button>
                              <button
                                type="button"
                                onClick={() => {
                                  setRejectTarget(w);
                                  setRejectReason('');
                                }}
                                className="inline-flex items-center gap-1 rounded border border-rose-300 px-2.5 py-1 text-[11px] font-semibold text-rose-700 hover:bg-rose-50"
                              >
                                <XCircle className="h-3 w-3" />
                                Reject
                              </button>
                            </div>
                          ) : (
                            <span className="text-[#596375]">Awaiting Officer Approval</span>
                          )
                        ) : (
                          <span className="text-[#596375]">{w.status === 'REJECTED' ? 'Rejected' : 'Completed'}</span>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {/* Pending Deposit Reversals Queue */}
      {(reversalsQuery.data ?? []).length > 0 ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex items-center gap-2">
            <RotateCcw className="h-4 w-4 text-rose-700" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">Dual-Control Deposit Reversal Queue</h3>
          </div>
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Date</th>
                  <th className="px-3 py-2">Member</th>
                  <th className="px-3 py-2">Account</th>
                  <th className="px-3 py-2">Reason</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(reversalsQuery.data ?? []).map((r) => {
                  const m = memberById.get(r.memberId);
                  return (
                    <tr key={r.id}>
                      <td className="px-3 py-2 font-mono whitespace-nowrap">{r.businessDate}</td>
                      <td className="px-3 py-2 font-semibold">
                        {m ? `${m.memberCode} — ${m.fullName}` : r.memberId.slice(0, 8)}
                      </td>
                      <td className="px-3 py-2"><StatusBadge status={r.accountType} /></td>
                      <td className="px-3 py-2 text-[#596375]">{r.reason}</td>
                      <td className="px-3 py-2"><StatusBadge status={r.status} /></td>
                      <td className="px-3 py-2 text-right">
                        {r.status === 'PENDING_APPROVAL' ? (
                          canApproveCapital ? (
                            <button
                              type="button"
                              disabled={approveReversalMutation.isPending}
                              onClick={() => approveReversalMutation.mutate(r.entryId)}
                              className="rounded bg-rose-700 px-3 py-1 text-[11px] font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
                            >
                              Approve Reversal
                            </button>
                          ) : (
                            <span className="text-[#596375]">Awaiting 2nd Officer</span>
                          )
                        ) : (
                          <span className="text-[#596375]">Completed</span>
                        )}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </section>
      ) : null}

      {/* All-Members CBU & Savings Schedule */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <Users className="h-4 w-4 text-[#1E3A5F]" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">All-Members CBU &amp; Savings Schedule</h3>
          </div>
          <button
            type="button"
            onClick={() => setShowAllBalances((prev) => !prev)}
            className="rounded border border-[#C9CFD7] px-3 py-1 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
          >
            {showAllBalances ? 'Hide Schedule' : 'Load All-Members Schedule'}
          </button>
        </div>
        {showAllBalances ? (
          <div className="mt-3 space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <input
                type="search"
                placeholder="Filter by member code, name, or status..."
                className="w-full max-w-xs rounded border border-[#C9CFD7] px-3 py-1.5 text-xs"
                value={balancesSearch}
                onChange={(e) => setBalancesSearch(e.target.value)}
              />
              <div className="flex gap-4 font-mono text-xs tabular-nums">
                <span>
                  CBU Total:{' '}
                  <strong>{formatPhp(filteredBalances.reduce((s, r) => s + r.cbuBalance, 0))}</strong>
                </span>
                <span>
                  Savings Total:{' '}
                  <strong>{formatPhp(filteredBalances.reduce((s, r) => s + r.savingsBalance, 0))}</strong>
                </span>
              </div>
            </div>
            <div className="max-h-96 overflow-auto">
              <table className="w-full text-left text-xs">
                <thead className="sticky top-0 border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2">Member Code</th>
                    <th className="px-3 py-2">Full Name</th>
                    <th className="px-3 py-2">Status</th>
                    <th className="px-3 py-2 text-right">CBU Balance</th>
                    <th className="px-3 py-2 text-right">Savings Balance</th>
                    <th className="px-3 py-2 text-right">Combined</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9] tabular-nums">
                  {filteredBalances.map((r) => (
                    <tr key={r.memberId}>
                      <td className="px-3 py-2 font-mono">{r.memberCode}</td>
                      <td className="px-3 py-2 font-semibold">{r.fullName}</td>
                      <td className="px-3 py-2"><StatusBadge status={r.membershipStatus} /></td>
                      <td className="px-3 py-2 text-right font-mono">{formatPhp(r.cbuBalance)}</td>
                      <td className="px-3 py-2 text-right font-mono">{formatPhp(r.savingsBalance)}</td>
                      <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(r.totalBalance)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        ) : null}
      </section>

      {/* Reject Withdrawal Modal */}
      {rejectTarget ? (
        <ModalDialog
          open
          title="Reject Withdrawal Request"
          subtitle={`Reject ${formatStatusLabel(rejectTarget.accountType)} withdrawal of ${formatPhp(rejectTarget.amount)}.`}
          onClose={() => setRejectTarget(null)}
        >
          <div className="space-y-3">
            <div>
              <label htmlFor="cap-reject-reason" className="block text-xs font-semibold">Rejection Reason *</label>
              <textarea
                id="cap-reject-reason"
                rows={3}
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
                placeholder="State documented reason for rejecting this withdrawal request..."
                value={rejectReason}
                onChange={(e) => setRejectReason(e.target.value)}
              />
            </div>
            <div className="flex justify-end gap-2">
              <button
                type="button"
                onClick={() => setRejectTarget(null)}
                className="rounded border border-[#C9CFD7] px-4 py-1.5 text-xs font-semibold text-[#596375]"
              >
                Cancel
              </button>
              <button
                type="button"
                disabled={rejectWithdrawalMutation.isPending || !rejectReason.trim()}
                onClick={() => rejectWithdrawalMutation.mutate()}
                className="rounded bg-rose-700 px-4 py-1.5 text-xs font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
              >
                {rejectWithdrawalMutation.isPending ? 'Rejecting...' : 'Confirm Rejection'}
              </button>
            </div>
          </div>
        </ModalDialog>
      ) : null}

      {/* Reverse Deposit Modal */}
      {reverseTarget ? (
        <ModalDialog
          open
          title="Request Deposit Reversal"
          subtitle={`Submit a dual-control reversal request for ${reverseTarget.referenceNo} (${formatPhp(reverseTarget.amount)}). Once approved by a second officer, any linked BIR OR serial will be permanently VOIDED.`}
          onClose={() => setReverseTarget(null)}
        >
          <div className="space-y-3">
            <div>
              <label htmlFor="cap-rev-date" className="block text-xs font-semibold">Reversal Business Date</label>
              <input
                id="cap-rev-date"
                type="date"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={reverseDate}
                onChange={(e) => setReverseDate(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="cap-rev-reason" className="block text-xs font-semibold">Reversal Reason *</label>
              <textarea
                id="cap-rev-reason"
                rows={3}
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
                placeholder="e.g. Posted under wrong member account or wrong amount"
                value={reverseReason}
                onChange={(e) => setReverseReason(e.target.value)}
              />
            </div>
            <div className="flex justify-end gap-2">
              <button
                type="button"
                onClick={() => setReverseTarget(null)}
                className="rounded border border-[#C9CFD7] px-4 py-1.5 text-xs font-semibold text-[#596375]"
              >
                Cancel
              </button>
              <button
                type="button"
                disabled={requestReversalMutation.isPending || !reverseReason.trim()}
                onClick={() => requestReversalMutation.mutate()}
                className="rounded bg-rose-700 px-4 py-1.5 text-xs font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
              >
                {requestReversalMutation.isPending ? 'Submitting...' : 'Submit Reversal Request'}
              </button>
            </div>
          </div>
        </ModalDialog>
      ) : null}
    </div>
  );
}
