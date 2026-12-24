import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest, createIdempotencyKey, formatPhp } from '../../shared/apiClient';

interface CashAccount {
  id: string;
  accountCode: string;
  accountName: string;
  accountKind: string;
  currentBalance: number;
}

interface TrialBalance {
  asOfBusinessDate: string;
  totalDebits: number;
  totalCredits: number;
  trialBalanceDifference: number;
  isBalanced: boolean;
  draftJournalCount: number;
  rows: Array<{
    accountId: string;
    accountCode: string;
    legacyAccountCode: string | null;
    accountTitle: string;
    accountType: string;
    totalDebits: number;
    totalCredits: number;
    netDebitLessCredit: number;
  }>;
}

interface ParityReport {
  trialBalanceBalanced: boolean;
  trialBalanceDifference: number;
  allSubledgersReconciled: boolean;
  checks: Array<{
    checkName: string;
    subledgerBalance: number;
    glBalance: number;
    variance: number;
    isReconciled: boolean;
  }>;
}

export function AccountingTreasuryPage() {
  const qc = useQueryClient();
  const [message, setMessage] = useState<string | null>(null);
  const [transferAmount, setTransferAmount] = useState('1000');
  const [slipRef, setSlipRef] = useState(() => `DEP-${Date.now().toString().slice(-6)}`);
  const [transferIdemKey, setTransferIdemKey] = useState(() => createIdempotencyKey());

  const accountsQuery = useQuery({
    queryKey: ['treasury-accounts'],
    queryFn: () => apiRequest<CashAccount[]>('/api/v1/treasury/accounts'),
  });

  const tbQuery = useQuery({
    queryKey: ['trial-balance'],
    queryFn: () => apiRequest<TrialBalance>('/api/v1/accounting/trial-balance'),
  });

  const parityQuery = useQuery({
    queryKey: ['gl-parity'],
    queryFn: () => apiRequest<ParityReport>('/api/v1/accounting/parity'),
  });

  const loadPreset = useMutation({
    mutationFn: async (presetName: string) => {
      await apiRequest('/api/v1/accounting/coa/load-preset', {
        method: 'POST',
        body: JSON.stringify({ presetName }),
      });
      await apiRequest('/api/v1/treasury/accounts/seed-defaults', { method: 'POST' });
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['treasury-accounts'] });
      qc.invalidateQueries({ queryKey: ['trial-balance'] });
      qc.invalidateQueries({ queryKey: ['gl-parity'] });
      setMessage('Loaded Chart of Accounts preset and bound 1:1 Treasury Cash/Bank accounts.');
    },
    onError: (e: Error) => setMessage(e.message),
  });

  const transferMutation = useMutation({
    mutationFn: async () => {
      const cash = accountsQuery.data?.find((a) => a.accountCode === 'CASH_ON_HAND');
      const bank = accountsQuery.data?.find((a) => a.accountCode === 'BANK_GENERAL');
      if (!cash || !bank) throw new Error('Seed Cash & Bank accounts first.');
      const numericAmount = Number(transferAmount);
      if (!Number.isFinite(numericAmount) || numericAmount <= 0) throw new Error('Enter a valid positive transfer amount.');
      return apiRequest('/api/v1/treasury/transfers', {
        method: 'POST',
        idempotencyKey: transferIdemKey,
        body: JSON.stringify({
          fromAccountId: cash.id,
          toAccountId: bank.id,
          amount: numericAmount,
          slipRef,
          remarks: 'Counter cash deposit to Bank - General',
        }),
      });
    },
    onSuccess: () => {
      setTransferIdemKey(createIdempotencyKey());
      setSlipRef(`DEP-${Date.now().toString().slice(-6)}`);
      qc.invalidateQueries({ queryKey: ['treasury-accounts'] });
      qc.invalidateQueries({ queryKey: ['trial-balance'] });
      qc.invalidateQueries({ queryKey: ['gl-parity'] });
      setMessage('Inter-account bank deposit recorded and posted atomically to General Ledger.');
    },
    onError: (e: Error) => setMessage(e.message),
  });

  return (
    <div className="space-y-4">
      <section className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="text-base font-bold text-[#24364B]">Accounting GL, Subledger Parity &amp; Treasury</h2>
            <p className="text-xs text-[#596375]">
              CDA MC 2022-24 (5-digit) default COA with Legacy 4-digit bridge and atomic 1:1 Cash/Bank ledger sync.
            </p>
          </div>
          <div className="flex flex-wrap gap-2">
            <button type="button" className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white" onClick={() => loadPreset.mutate('CDA_MC_2022_24')}>
              Load CDA MC 2022-24 COA
            </button>
            <button type="button" className="rounded border border-[#24364B] px-3 py-1.5 text-xs font-semibold text-[#24364B]" onClick={() => loadPreset.mutate('LEGACY_4_DIGIT_EXTENDED')}>
              Load Legacy 4-Digit COA
            </button>
          </div>
        </div>

        {message ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{message}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-4">
          {(accountsQuery.data ?? []).map((acc) => (
            <div key={acc.id} className="rounded border border-[#E2E5E9] bg-[#F7F7F5] p-3">
              <div className="text-xs font-semibold text-[#596375]">{acc.accountName}</div>
              <div className="mt-1 text-lg font-bold tabular-nums text-[#24364B]">{formatPhp(acc.currentBalance)}</div>
              <div className="font-mono text-[11px] text-[#596375]">{acc.accountCode} · {acc.accountKind}</div>
            </div>
          ))}
        </div>

        <div className="mt-4 flex flex-wrap items-end gap-2">
          <div>
            <label htmlFor="xfer-amt" className="block text-xs font-semibold">Deposit Cash on Hand → Bank General (PHP)</label>
            <input
              id="xfer-amt"
              className="mt-1 rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm tabular-nums"
              value={transferAmount}
              onChange={(e) => {
                setTransferAmount(e.target.value);
                setTransferIdemKey(createIdempotencyKey());
              }}
            />
          </div>
          <button
            type="button"
            disabled={transferMutation.isPending}
            className="rounded bg-[#315E91] px-3 py-2 text-xs font-semibold text-white disabled:opacity-50"
            onClick={() => transferMutation.mutate()}
          >
            {transferMutation.isPending ? 'Posting...' : 'Record Inter-Account Transfer'}
          </button>
        </div>
      </section>

      <section className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-sm font-bold text-[#24364B]">Live Subledger-to-GL Parity &amp; Trial Balance</h3>
          <span className="rounded border border-[#C0D4EA] bg-[#EEF4FA] px-2.5 py-1 text-xs font-semibold text-[#244A75]">
            TB Diff: {formatPhp(tbQuery.data?.trialBalanceDifference ?? 0)} · Parity:{' '}
            {parityQuery.data?.allSubledgersReconciled ? 'RECONCILED' : 'CHECK REQUIRED'}
          </span>
        </div>

        <div className="mt-3 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-3 py-2">Code (Legacy)</th>
                <th className="px-3 py-2">Account Title</th>
                <th className="px-3 py-2">Type</th>
                <th className="px-3 py-2 text-right">Debits</th>
                <th className="px-3 py-2 text-right">Credits</th>
                <th className="px-3 py-2 text-right">Net Dr - Cr</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9] tabular-nums">
              {(tbQuery.data?.rows ?? []).map((r) => (
                <tr key={r.accountId}>
                  <td className="px-3 py-2 font-mono">{r.accountCode}{r.legacyAccountCode ? ` (${r.legacyAccountCode})` : ''}</td>
                  <td className="px-3 py-2 font-medium">{r.accountTitle}</td>
                  <td className="px-3 py-2">{r.accountType}</td>
                  <td className="px-3 py-2 text-right">{formatPhp(r.totalDebits)}</td>
                  <td className="px-3 py-2 text-right">{formatPhp(r.totalCredits)}</td>
                  <td className="px-3 py-2 text-right font-semibold">{formatPhp(r.netDebitLessCredit)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
