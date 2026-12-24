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
  termMonths: number;
  remainingPrincipal: number;
  status: string;
}

export function LendingPage() {
  const qc = useQueryClient();
  const [memberId, setMemberId] = useState('');
  const [productCode, setProductCode] = useState('REGULAR_LOAN');
  const [principal, setPrincipal] = useState('10000');
  const [purpose, setPurpose] = useState('Copra harvest working capital');
  const [cashBankId, setCashBankId] = useState('');
  const [paymentAmount, setPaymentAmount] = useState('1866.66');
  const [message, setMessage] = useState<string | null>(null);

  const membersQuery = useQuery({
    queryKey: ['members-lending'],
    queryFn: () => apiRequest<MemberSummary[]>('/api/v1/members?limit=200'),
  });

  const treasuryQuery = useQuery({
    queryKey: ['treasury-lending'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const loansQuery = useQuery({
    queryKey: ['loans'],
    queryFn: () => apiRequest<LoanDto[]>('/api/v1/loans'),
  });

  const applyMutation = useMutation({
    mutationFn: () =>
      apiRequest<LoanDto>('/api/v1/loans', {
        method: 'POST',
        idempotencyKey: createIdempotencyKey(),
        body: JSON.stringify({
          memberId,
          productCode,
          principalAmount: Number(principal),
          purpose,
        }),
      }),
    onSuccess: (l) => {
      qc.invalidateQueries({ queryKey: ['loans'] });
      setMessage(`Applied ${l.loanNo}: Net proceeds ${formatPhp(l.netProceedsAmount)} after deductions.`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const approveMutation = useMutation({
    mutationFn: (id: string) => apiRequest<LoanDto>(`/api/v1/loans/${id}/approve`, { method: 'POST' }),
    onSuccess: (l) => {
      qc.invalidateQueries({ queryKey: ['loans'] });
      setMessage(`Approved loan ${l.loanNo}.`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const releaseMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest<LoanDto>(`/api/v1/loans/${id}/release`, {
        method: 'POST',
        idempotencyKey: createIdempotencyKey(),
        body: JSON.stringify({ cashBankAccountId: cashBankId }),
      }),
    onSuccess: (l) => {
      qc.invalidateQueries({ queryKey: ['loans'] });
      setMessage(`Released loan ${l.loanNo}: Cash out ${formatPhp(l.netProceedsAmount)}, savings credited ${formatPhp(l.savingsRetentionAmount)}.`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const payMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest(`/api/v1/loans/${id}/payments`, {
        method: 'POST',
        idempotencyKey: createIdempotencyKey(),
        body: JSON.stringify({ cashBankAccountId: cashBankId, amount: Number(paymentAmount) }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['loans'] });
      setMessage(`Posted payment of ${formatPhp(Number(paymentAmount))}.`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  return (
    <div className="space-y-4">
      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <h2 className="text-base font-bold text-[#24364B]">Cooperative Lending Operations</h2>
        <p className="mt-1 text-xs text-[#596375]">
          Policy snapshots freeze at application/release. Net cash proceeds strictly deduct service charge and mandatory Savings/CBU retentions without adding future interest.
        </p>

        {message ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{message}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-6">
          <select aria-label="Borrower" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs sm:col-span-2" value={memberId} onChange={(e) => setMemberId(e.target.value)}>
            <option value="">Select borrower...</option>
            {(membersQuery.data ?? []).map((m) => (
              <option key={m.id} value={m.id}>{m.memberCode} — {m.fullName}</option>
            ))}
          </select>
          <select aria-label="Loan product" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={productCode} onChange={(e) => setProductCode(e.target.value)}>
            <option value="REGULAR_LOAN">Regular Loan (Flat Add-On)</option>
            <option value="DIMINISHING_LOAN">Diminishing Balance Loan</option>
          </select>
          <input aria-label="Principal amount" type="number" step="0.01" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={principal} onChange={(e) => setPrincipal(e.target.value)} />
          <input aria-label="Purpose" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={purpose} onChange={(e) => setPurpose(e.target.value)} />
          <button type="button" className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white" onClick={() => applyMutation.mutate()}>
            Apply Loan
          </button>
        </div>

        <div className="mt-3 flex flex-wrap items-center gap-3">
          <select aria-label="Release or collection account" className="rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={cashBankId} onChange={(e) => setCashBankId(e.target.value)}>
            <option value="">Select Treasury Cash/Bank for Release &amp; Payments...</option>
            {(treasuryQuery.data ?? []).map((a) => (
              <option key={a.id} value={a.id}>{a.accountName}</option>
            ))}
          </select>
          <input aria-label="Payment amount" type="number" step="0.01" className="w-36 rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={paymentAmount} onChange={(e) => setPaymentAmount(e.target.value)} />
        </div>

        <div className="mt-4 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-3 py-2">Loan No.</th>
                <th className="px-3 py-2">Product / Method</th>
                <th className="px-3 py-2 text-right">Principal</th>
                <th className="px-3 py-2 text-right">Net Proceeds</th>
                <th className="px-3 py-2 text-right">Remaining Prin.</th>
                <th className="px-3 py-2">Status</th>
                <th className="px-3 py-2">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9]">
              {(loansQuery.data ?? []).map((l) => (
                <tr key={l.id}>
                  <td className="px-3 py-2 font-mono font-semibold text-[#24364B]">{l.loanNo}</td>
                  <td className="px-3 py-2">{l.productCode} ({l.interestMethod})</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(l.principalAmount)}</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(l.netProceedsAmount)}</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(l.remainingPrincipal)}</td>
                  <td className="px-3 py-2">{l.status}</td>
                  <td className="px-3 py-2 space-x-1">
                    {l.status === 'APPLIED' ? (
                      <button type="button" className="rounded bg-[#24364B] px-2 py-0.5 text-[11px] font-semibold text-white" onClick={() => approveMutation.mutate(l.id)}>
                        Approve
                      </button>
                    ) : null}
                    {l.status === 'APPROVED' ? (
                      <button type="button" className="rounded bg-[#315E91] px-2 py-0.5 text-[11px] font-semibold text-white" onClick={() => releaseMutation.mutate(l.id)}>
                        Release
                      </button>
                    ) : null}
                    {l.status === 'ACTIVE' || l.status === 'PAST_DUE' || l.status === 'RESTRUCTURED' ? (
                      <button type="button" className="rounded border border-[#24364B] px-2 py-0.5 text-[11px] font-semibold text-[#24364B]" onClick={() => payMutation.mutate(l.id)}>
                        Post Payment
                      </button>
                    ) : null}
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
