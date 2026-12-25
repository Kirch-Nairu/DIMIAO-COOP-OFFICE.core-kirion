import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownCircle, ArrowUpCircle, CheckCircle2, Wallet } from 'lucide-react';
import { apiRequest, createIdempotencyKey, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, MemberAutocomplete, NoticeBanner, StatusBadge } from '../../shared/components';
import { formatStatusLabel } from '../../shared/coopLabels';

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
  reason: string;
  status: string;
}

export function CapitalDepositsPage() {
  const qc = useQueryClient();
  const [memberId, setMemberId] = useState('');
  const [selectedMemberLabel, setSelectedMemberLabel] = useState('');
  const [activeTab, setActiveTab] = useState<'deposit' | 'withdrawal'>('deposit');

  // Shared transaction inputs
  const [accountType, setAccountType] = useState<'CBU' | 'SAVINGS'>('CBU');
  const [cashBankAccountId, setCashBankAccountId] = useState('');
  const [amount, setAmount] = useState('');
  const [orCvRef, setOrCvRef] = useState('');
  const [remarks, setRemarks] = useState('');
  const [businessDate, setBusinessDate] = useState(getManilaBusinessDate());
  const [depositIdemKey, setDepositIdemKey] = useState(() => createIdempotencyKey());
  const [withdrawIdemKey, setWithdrawIdemKey] = useState(() => createIdempotencyKey());
  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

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
      qc.invalidateQueries({ queryKey: ['dash-parity'] });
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
          reason: remarks.trim(),
        }),
      });
    },
    onSuccess: (req) => {
      setWithdrawIdemKey(createIdempotencyKey());
      setAmount('');
      setOrCvRef('');
      setRemarks('');
      qc.invalidateQueries({ queryKey: ['capital-withdrawals'] });
      qc.invalidateQueries({ queryKey: ['capital-member-accounts', memberId] });
      qc.invalidateQueries({ queryKey: ['capital-member-ledger', memberId] });
      qc.invalidateQueries({ queryKey: ['dash-withdrawals'] });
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
      qc.invalidateQueries({ queryKey: ['dash-withdrawals'] });
      setNotice({ tone: 'success', text: 'Withdrawal approved, disbursed, and posted atomically to GL & Treasury.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-lg font-bold text-[#1E3A5F]">Share Capital (CBU) &amp; Member Savings</h2>
        <p className="text-xs text-[#596375]">
          Select a member to inspect live CBU and Savings balances, post deposits, request withdrawals, and approve dual-control disbursements.
        </p>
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
                          <button
                            type="button"
                            disabled={approveWithdrawalMutation.isPending}
                            onClick={() => approveWithdrawalMutation.mutate(w.id)}
                            className="rounded bg-emerald-700 px-3 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                          >
                            Approve &amp; Disburse
                          </button>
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
        )}
      </section>
    </div>
  );
}
