import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest, createIdempotencyKey, formatPhp } from '../../shared/apiClient';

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

interface WithdrawalRequest {
  id: string;
  memberId: string;
  accountType: string;
  amount: number;
  businessDate: string;
  reason: string;
  status: string;
}

export function CapitalDepositsPage() {
  const qc = useQueryClient();
  const [memberId, setMemberId] = useState('');
  const [accountType, setAccountType] = useState<'CBU' | 'SAVINGS'>('CBU');
  const [cashBankId, setCashBankId] = useState('');
  const [amount, setAmount] = useState('500');
  const [orRef, setOrRef] = useState('');
  const [depositIdemKey, setDepositIdemKey] = useState(() => createIdempotencyKey());
  const [message, setMessage] = useState<string | null>(null);

  const membersQuery = useQuery({
    queryKey: ['members-compact'],
    queryFn: () => apiRequest<MemberSummary[]>('/api/v1/members?limit=200'),
  });

  const treasuryQuery = useQuery({
    queryKey: ['treasury-accounts'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const withdrawalsQuery = useQuery({
    queryKey: ['capital-withdrawals'],
    queryFn: () => apiRequest<WithdrawalRequest[]>('/api/v1/capital/withdrawals'),
  });

  const depositMutation = useMutation({
    mutationFn: () => {
      if (!memberId || !cashBankId) {
        return Promise.reject(new Error('Select both a member and a Treasury Cash/Bank account first.'));
      }
      return apiRequest('/api/v1/capital/deposits', {
        method: 'POST',
        idempotencyKey: depositIdemKey,
        body: JSON.stringify({
          memberId,
          accountType,
          cashBankAccountId: cashBankId,
          amount: Number(amount),
          orRef: orRef || null,
          remarks: 'Counter deposit',
        }),
      });
    },
    onSuccess: () => {
      setDepositIdemKey(createIdempotencyKey());
      setOrRef('');
      qc.invalidateQueries({ queryKey: ['treasury-accounts'] });
      setMessage(`Recorded ${accountType} deposit of ${formatPhp(Number(amount))}.`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const approveWithdrawal = useMutation({
    mutationFn: ({ id, idemKey }: { id: string; idemKey: string }) =>
      apiRequest(`/api/v1/capital/withdrawals/${id}/approve`, {
        method: 'POST',
        idempotencyKey: idemKey,
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['capital-withdrawals'] });
      qc.invalidateQueries({ queryKey: ['treasury-accounts'] });
      setMessage('Withdrawal approved and posted to Treasury + GL.');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  return (
    <div className="space-y-4">
      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <h2 className="text-base font-bold text-[#24364B]">Share Capital (CBU) &amp; Member Savings Deposits</h2>
        <p className="mt-1 text-xs text-[#596375]">
          Deposits atomically credit the member subledger, Treasury Cash/Bank, and General Ledger. Withdrawals enforce overdraft locks and maker-checker approval.
        </p>

        {message ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{message}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-6">
          <select
            aria-label="Member"
            className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs sm:col-span-2"
            value={memberId}
            onChange={(e) => setMemberId(e.target.value)}
          >
            <option value="">Select member...</option>
            {(membersQuery.data ?? []).map((m) => (
              <option key={m.id} value={m.id}>{m.memberCode} — {m.fullName}</option>
            ))}
          </select>
          <select
            aria-label="Account type"
            className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs"
            value={accountType}
            onChange={(e) => setAccountType(e.target.value as 'CBU' | 'SAVINGS')}
          >
            <option value="CBU">CBU (Share Capital)</option>
            <option value="SAVINGS">Member Savings</option>
          </select>
          <select
            aria-label="Cash or bank account"
            className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs"
            value={cashBankId}
            onChange={(e) => setCashBankId(e.target.value)}
          >
            <option value="">Cash/Bank...</option>
            {(treasuryQuery.data ?? []).map((a) => (
              <option key={a.id} value={a.id}>{a.accountName}</option>
            ))}
          </select>
          <input
            aria-label="Deposit amount"
            type="number"
            step="0.01"
            className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs"
            value={amount}
            onChange={(e) => setAmount(e.target.value)}
          />
          <button
            type="button"
            disabled={depositMutation.isPending || !memberId || !cashBankId}
            className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50"
            onClick={() => depositMutation.mutate()}
          >
            {depositMutation.isPending ? 'Posting...' : 'Post Deposit'}
          </button>
        </div>

        <div className="mt-3">
          <input
            aria-label="Physical OR reference"
            placeholder="Physical BIR OR Reference (optional)"
            className="w-full max-w-xs rounded border border-[#C9CFD7] px-2 py-1 text-xs"
            value={orRef}
            onChange={(e) => setOrRef(e.target.value)}
          />
        </div>
      </div>

      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <h3 className="text-sm font-bold text-[#24364B]">Withdrawal Approval Queue</h3>
        <div className="mt-3 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-3 py-2">Date</th>
                <th className="px-3 py-2">Account</th>
                <th className="px-3 py-2 text-right">Amount</th>
                <th className="px-3 py-2">Reason</th>
                <th className="px-3 py-2">Status</th>
                <th className="px-3 py-2">Action</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9]">
              {(withdrawalsQuery.data ?? []).map((w) => (
                <tr key={w.id}>
                  <td className="px-3 py-2 font-mono">{w.businessDate}</td>
                  <td className="px-3 py-2 font-semibold">{w.accountType}</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(w.amount)}</td>
                  <td className="px-3 py-2">{w.reason}</td>
                  <td className="px-3 py-2">{w.status}</td>
                  <td className="px-3 py-2">
                    {w.status === 'PENDING_APPROVAL' ? (
                      <button
                        type="button"
                        disabled={approveWithdrawal.isPending}
                        className="rounded bg-[#24364B] px-2 py-1 text-[11px] font-semibold text-white disabled:opacity-50"
                        onClick={() => approveWithdrawal.mutate({ id: w.id, idemKey: `wd-approve-${w.id}` })}
                      >
                        Approve
                      </button>
                    ) : '—'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
