import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { BookOpen, CheckCircle2, FileText, Plus, RotateCcw, Scale, Trash2 } from 'lucide-react';
import { apiRequest, createIdempotencyKey, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';

interface ChartAccount {
  id: string;
  accountCode: string;
  accountTitle: string;
  accountType: string;
  systemRole: string | null;
}

interface TrialBalanceRow {
  accountId: string;
  accountCode: string;
  accountTitle: string;
  accountType: string;
  totalDebits: number;
  totalCredits: number;
  netDebitLessCredit: number;
}

interface TrialBalance {
  asOfBusinessDate: string;
  totalDebits: number;
  totalCredits: number;
  trialBalanceDifference: number;
  isBalanced: boolean;
  draftJournalCount: number;
  rows: TrialBalanceRow[];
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

interface JournalEntry {
  id: string;
  voucherNo: string;
  businessDate: string;
  description: string;
  sourceModule: string;
  sourceEventType: string;
  status: string;
  totalDebits: number;
  totalCredits: number;
}

interface DraftLine {
  accountId: string;
  debit: string;
  credit: string;
  memo: string;
}

export function AccountingPage({ onboardingState }: { onboardingState?: string }) {
  const qc = useQueryClient();
  const [tab, setTab] = useState<'parity' | 'trial-balance' | 'journals'>('parity');

  // Manual Draft JV builder
  const [jvDate, setJvDate] = useState(getManilaBusinessDate());
  const [jvDesc, setJvDesc] = useState('');
  const [jvLines, setJvLines] = useState<DraftLine[]>([
    { accountId: '', debit: '', credit: '', memo: '' },
    { accountId: '', debit: '', credit: '', memo: '' },
  ]);
  const [jvIdemKey, setJvIdemKey] = useState(() => createIdempotencyKey());

  // Reverse modal state
  const [reversingJv, setReversingJv] = useState<JournalEntry | null>(null);
  const [reverseReason, setReverseReason] = useState('');
  const [reverseIdemKey, setReverseIdemKey] = useState(() => createIdempotencyKey());

  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const isLive = onboardingState === 'LIVE_OPERATIONS';

  const coaQuery = useQuery({
    queryKey: ['accounting-coa'],
    queryFn: () => apiRequest<ChartAccount[]>('/api/v1/accounting/coa'),
  });

  const tbQuery = useQuery({
    queryKey: ['accounting-tb'],
    queryFn: () => apiRequest<TrialBalance>('/api/v1/accounting/trial-balance'),
  });

  const parityQuery = useQuery({
    queryKey: ['accounting-parity'],
    queryFn: () => apiRequest<FullParityReport>('/api/v1/accounting/parity'),
  });

  const journalsQuery = useQuery({
    queryKey: ['accounting-journals'],
    queryFn: () => apiRequest<JournalEntry[]>('/api/v1/accounting/journals?limit=100'),
  });

  const invalidateAll = () => {
    qc.invalidateQueries({ queryKey: ['accounting-tb'] });
    qc.invalidateQueries({ queryKey: ['accounting-parity'] });
    qc.invalidateQueries({ queryKey: ['accounting-journals'] });
    qc.invalidateQueries({ queryKey: ['accounting-coa'] });
    qc.invalidateQueries({ queryKey: ['dash-parity'] });
  };

  const loadPresetMutation = useMutation({
    mutationFn: (presetName: string) =>
      apiRequest('/api/v1/accounting/coa/load-preset', {
        method: 'POST',
        body: JSON.stringify({ presetName }),
      }),
    onSuccess: () => {
      invalidateAll();
      setNotice({ tone: 'success', text: 'Chart of Accounts preset loaded.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const createManualJvMutation = useMutation({
    mutationFn: () => {
      if (!jvDesc.trim()) return Promise.reject(new Error('Enter a journal entry description.'));
      const parsed = jvLines
        .filter((l) => l.accountId && (Number(l.debit) > 0 || Number(l.credit) > 0))
        .map((l) => ({
          accountId: l.accountId,
          systemRole: null,
          debit: Number(l.debit) || 0,
          credit: Number(l.credit) || 0,
          memo: l.memo.trim() || null,
        }));
      if (parsed.length < 2) return Promise.reject(new Error('Add at least two balanced debit and credit lines.'));
      return apiRequest<JournalEntry>('/api/v1/accounting/journals/manual', {
        method: 'POST',
        idempotencyKey: jvIdemKey,
        body: JSON.stringify({
          businessDate: jvDate,
          description: jvDesc.trim(),
          lines: parsed,
        }),
      });
    },
    onSuccess: (created) => {
      setJvIdemKey(createIdempotencyKey());
      setJvDesc('');
      setJvLines([
        { accountId: '', debit: '', credit: '', memo: '' },
        { accountId: '', debit: '', credit: '', memo: '' },
      ]);
      invalidateAll();
      setNotice({
        tone: 'success',
        text: `Manual Draft Journal ${created.voucherNo} created. A second authorized officer must click Post Draft to finalize.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const postDraftMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest(`/api/v1/accounting/journals/${id}/post`, {
        method: 'POST',
        idempotencyKey: `post-jv-${id}`,
      }),
    onSuccess: () => {
      invalidateAll();
      setNotice({ tone: 'success', text: 'Draft journal entry approved and posted to the General Ledger.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const reverseJvMutation = useMutation({
    mutationFn: () => {
      if (!reversingJv || !reverseReason.trim()) {
        return Promise.reject(new Error('Provide a documented reason for reversing this manual journal entry.'));
      }
      return apiRequest<JournalEntry>(`/api/v1/accounting/journals/${reversingJv.id}/reverse`, {
        method: 'POST',
        idempotencyKey: reverseIdemKey,
        body: JSON.stringify({ reason: reverseReason.trim() }),
      });
    },
    onSuccess: (revDraft) => {
      setReverseIdemKey(createIdempotencyKey());
      setReversingJv(null);
      setReverseReason('');
      invalidateAll();
      setNotice({
        tone: 'info',
        text: `Reversal draft ${revDraft.voucherNo} created. Have a second checker click Post Draft to complete reversal.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const draftDebits = jvLines.reduce((s, l) => s + (Number(l.debit) || 0), 0);
  const draftCredits = jvLines.reduce((s, l) => s + (Number(l.credit) || 0), 0);
  const draftBalanced = draftDebits > 0 && Math.abs(draftDebits - draftCredits) < 0.005;

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">General Ledger, Parity &amp; Financial Reports</h2>
          <p className="text-xs text-[#596375]">
            Verify live 5-way subledger reconciliation, inspect Trial Balance, print official Trial Balance PDF, and manage manual journal entries.
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          {!isLive ? (
            <>
              <button
                type="button"
                disabled={loadPresetMutation.isPending}
                onClick={() => loadPresetMutation.mutate('CDA_MC_2022_24')}
                className="rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
              >
                Load CDA MC 2022-24 COA
              </button>
              <button
                type="button"
                disabled={loadPresetMutation.isPending}
                onClick={() => loadPresetMutation.mutate('LEGACY_4_DIGIT_EXTENDED')}
                className="rounded border border-[#C9CFD7] px-3 py-1.5 text-xs font-semibold text-[#596375] hover:bg-[#F4F5F7] disabled:opacity-50"
              >
                Load Legacy 4-Digit COA
              </button>
            </>
          ) : null}
          <a
            href="/api/v1/documents/trial-balance.pdf"
            target="_blank"
            rel="noreferrer"
            className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
          >
            <FileText className="h-3.5 w-3.5" />
            Download Trial Balance PDF
          </a>
        </div>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Navigation Tabs */}
      <div className="flex flex-wrap gap-2 border-b border-[#E2E5E9] pb-2">
        <button
          type="button"
          onClick={() => setTab('parity')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            tab === 'parity' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <Scale className="h-3.5 w-3.5" />
          5-Way Subledger Parity
        </button>
        <button
          type="button"
          onClick={() => setTab('trial-balance')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            tab === 'trial-balance' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <CheckCircle2 className="h-3.5 w-3.5" />
          Trial Balance ({(tbQuery.data?.rows ?? []).length} accounts)
        </button>
        <button
          type="button"
          onClick={() => setTab('journals')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            tab === 'journals' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <BookOpen className="h-3.5 w-3.5" />
          General Journal ({(journalsQuery.data ?? []).length})
        </button>
      </div>

      {/* TAB 1: Itemized 5-Way Subledger-to-GL Parity */}
      {tab === 'parity' ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="text-sm font-bold text-[#1E3A5F]">Subledger-to-General Ledger Reconciliation</h3>
              <p className="text-xs text-[#596375]">
                Every operational subledger (Treasury Cash/Bank, Share Capital, Savings, Loans Receivable, Trade AR) reconciled live against posted GL balances.
              </p>
            </div>
            {parityQuery.isPending ? (
              <span className="text-xs text-[#596375]">Computing parity...</span>
            ) : parityQuery.data ? (
              <StatusBadge
                status={parityQuery.data.allSubledgersReconciled && parityQuery.data.trialBalanceBalanced ? 'RECONCILED' : 'VARIANCE'}
                label={
                  parityQuery.data.allSubledgersReconciled && parityQuery.data.trialBalanceBalanced
                    ? `All Reconciled · TB Diff ${formatPhp(parityQuery.data.trialBalanceDifference)}`
                    : `Variance Detected · TB Diff ${formatPhp(parityQuery.data.trialBalanceDifference)}`
                }
              />
            ) : null}
          </div>

          {parityQuery.isPending ? (
            <div className="mt-4 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-6 text-center text-xs text-[#596375]">
              Verifying General Ledger and subledger balances...
            </div>
          ) : (
            <div className="mt-4 overflow-x-auto">
              <table className="w-full text-left text-xs tabular-nums">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2">Subledger Control Check</th>
                    <th className="px-3 py-2 text-right">Subledger Balance</th>
                    <th className="px-3 py-2 text-right">Posted GL Balance</th>
                    <th className="px-3 py-2 text-right">Variance</th>
                    <th className="px-3 py-2">Status</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(parityQuery.data?.checks ?? []).map((chk) => (
                    <tr key={`${chk.checkName}-${chk.systemAccountRole}`}>
                      <td className="px-3 py-2.5 font-semibold text-[#20252B]">{chk.checkName}</td>
                      <td className="px-3 py-2.5 text-right font-mono">{formatPhp(chk.subledgerBalance)}</td>
                      <td className="px-3 py-2.5 text-right font-mono">{formatPhp(chk.glBalance)}</td>
                      <td className={`px-3 py-2.5 text-right font-mono font-bold ${chk.isReconciled ? 'text-emerald-700' : 'text-rose-700'}`}>
                        {formatPhp(chk.variance)}
                      </td>
                      <td className="px-3 py-2.5">
                        <StatusBadge
                          status={chk.isReconciled ? 'RECONCILED' : 'VARIANCE'}
                          label={chk.isReconciled ? 'Reconciled' : 'Variance'}
                        />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      ) : null}

      {/* TAB 2: Trial Balance */}
      {tab === 'trial-balance' ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="text-sm font-bold text-[#1E3A5F]">General Ledger Trial Balance</h3>
              <p className="text-xs text-[#596375]">
                As of {tbQuery.data?.asOfBusinessDate ?? getManilaBusinessDate()} · Unposted Draft Journals: <strong>{tbQuery.data?.draftJournalCount ?? 0}</strong>
              </p>
            </div>
            {tbQuery.data ? (
              <div className="flex items-center gap-3 text-xs tabular-nums">
                <span>Debits: <strong className="font-mono">{formatPhp(tbQuery.data.totalDebits)}</strong></span>
                <span>Credits: <strong className="font-mono">{formatPhp(tbQuery.data.totalCredits)}</strong></span>
                <StatusBadge
                  status={tbQuery.data.isBalanced ? 'RECONCILED' : 'VARIANCE'}
                  label={tbQuery.data.isBalanced ? 'Balanced (₱0.00)' : `Diff ${formatPhp(tbQuery.data.trialBalanceDifference)}`}
                />
              </div>
            ) : null}
          </div>

          <div className="mt-4 overflow-x-auto">
            <table className="w-full text-left text-xs tabular-nums">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Code</th>
                  <th className="px-3 py-2">Account Title</th>
                  <th className="px-3 py-2">Category</th>
                  <th className="px-3 py-2 text-right">Total Debits</th>
                  <th className="px-3 py-2 text-right">Total Credits</th>
                  <th className="px-3 py-2 text-right">Net Balance</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(tbQuery.data?.rows ?? []).map((r) => (
                  <tr key={r.accountId}>
                    <td className="px-3 py-2 font-mono font-semibold text-[#1E3A5F]">{r.accountCode}</td>
                    <td className="px-3 py-2 font-medium">{r.accountTitle}</td>
                    <td className="px-3 py-2 text-[#596375]">{r.accountType}</td>
                    <td className="px-3 py-2 text-right font-mono">{formatPhp(r.totalDebits)}</td>
                    <td className="px-3 py-2 text-right font-mono">{formatPhp(r.totalCredits)}</td>
                    <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(r.netDebitLessCredit)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      ) : null}

      {/* TAB 3: General Journal (Manual Draft JV + Post + Reverse) */}
      {tab === 'journals' ? (
        <div className="space-y-5">
          <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
            <h3 className="text-sm font-bold text-[#1E3A5F]">Create Manual Adjusting Draft Journal Entry</h3>
            <p className="mt-0.5 text-xs text-[#596375]">
              Manual entries always save as Draft first and require a second distinct checker to post into the General Ledger.
            </p>
            <div className="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-3">
              <div>
                <label htmlFor="jv-date" className="block text-xs font-semibold">Business Date</label>
                <input id="jv-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={jvDate} onChange={(e) => setJvDate(e.target.value)} />
              </div>
              <div className="sm:col-span-2">
                <label htmlFor="jv-desc" className="block text-xs font-semibold">Journal Particulars / Description *</label>
                <input id="jv-desc" placeholder="e.g. Month-end accrued office utility expense" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={jvDesc} onChange={(e) => { setJvDesc(e.target.value); setJvIdemKey(createIdempotencyKey()); }} />
              </div>
            </div>

            <div className="mt-3 space-y-2">
              {jvLines.map((line, idx) => (
                <div key={idx} className="grid grid-cols-1 gap-2 sm:grid-cols-12">
                  <select
                    aria-label={`Line ${idx + 1} account`}
                    className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs sm:col-span-5"
                    value={line.accountId}
                    onChange={(e) => {
                      const next = [...jvLines];
                      next[idx] = { ...line, accountId: e.target.value };
                      setJvLines(next);
                      setJvIdemKey(createIdempotencyKey());
                    }}
                  >
                    <option value="">Select GL account...</option>
                    {(coaQuery.data ?? []).map((a) => (
                      <option key={a.id} value={a.id}>{a.accountCode} — {a.accountTitle}</option>
                    ))}
                  </select>
                  <input
                    type="number"
                    step="0.01"
                    min="0"
                    placeholder="Debit"
                    className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs sm:col-span-2"
                    value={line.debit}
                    onChange={(e) => {
                      const next = [...jvLines];
                      next[idx] = { ...line, debit: e.target.value, credit: e.target.value ? '' : line.credit };
                      setJvLines(next);
                      setJvIdemKey(createIdempotencyKey());
                    }}
                  />
                  <input
                    type="number"
                    step="0.01"
                    min="0"
                    placeholder="Credit"
                    className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs sm:col-span-2"
                    value={line.credit}
                    onChange={(e) => {
                      const next = [...jvLines];
                      next[idx] = { ...line, credit: e.target.value, debit: e.target.value ? '' : line.debit };
                      setJvLines(next);
                      setJvIdemKey(createIdempotencyKey());
                    }}
                  />
                  <input
                    placeholder="Memo"
                    className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs sm:col-span-2"
                    value={line.memo}
                    onChange={(e) => {
                      const next = [...jvLines];
                      next[idx] = { ...line, memo: e.target.value };
                      setJvLines(next);
                    }}
                  />
                  <div className="flex items-center justify-end sm:col-span-1">
                    {jvLines.length > 2 ? (
                      <button
                        type="button"
                        aria-label="Remove line"
                        onClick={() => setJvLines(jvLines.filter((_, i) => i !== idx))}
                        className="rounded p-1 text-rose-600 hover:bg-rose-50"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    ) : null}
                  </div>
                </div>
              ))}
            </div>

            <div className="mt-3 flex flex-wrap items-center justify-between gap-2 border-t border-[#E2E5E9] pt-3">
              <div className="flex items-center gap-3 text-xs tabular-nums">
                <button
                  type="button"
                  onClick={() => setJvLines([...jvLines, { accountId: '', debit: '', credit: '', memo: '' }])}
                  className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                >
                  <Plus className="h-3 w-3" /> Add Line
                </button>
                <span>Dr: <strong className="font-mono">{formatPhp(draftDebits)}</strong></span>
                <span>Cr: <strong className="font-mono">{formatPhp(draftCredits)}</strong></span>
                {draftDebits > 0 ? (
                  <StatusBadge status={draftBalanced ? 'RECONCILED' : 'VARIANCE'} label={draftBalanced ? 'Balanced' : 'Out of Balance'} />
                ) : null}
              </div>
              <button
                type="button"
                disabled={createManualJvMutation.isPending || !draftBalanced || !jvDesc.trim()}
                onClick={() => createManualJvMutation.mutate()}
                className="rounded bg-[#1E3A5F] px-4 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
              >
                {createManualJvMutation.isPending ? 'Saving Draft...' : 'Save Manual Draft JV'}
              </button>
            </div>
          </section>

          <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
            <h3 className="text-sm font-bold text-[#1E3A5F]">General Journal Register</h3>
            {(journalsQuery.data ?? []).length === 0 ? (
              <div className="mt-3">
                <EmptyState title="No journal entries yet" description="Automated operational entries and manual adjusting journals appear here." />
              </div>
            ) : (
              <div className="mt-3 overflow-x-auto">
                <table className="w-full text-left text-xs tabular-nums">
                  <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                    <tr>
                      <th className="px-3 py-2">Voucher No.</th>
                      <th className="px-3 py-2">Date</th>
                      <th className="px-3 py-2">Source</th>
                      <th className="px-3 py-2">Description</th>
                      <th className="px-3 py-2 text-right">Amount</th>
                      <th className="px-3 py-2">Status</th>
                      <th className="px-3 py-2 text-right">Actions</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-[#E2E5E9]">
                    {(journalsQuery.data ?? []).map((jv) => (
                      <tr key={jv.id}>
                        <td className="px-3 py-2 font-mono font-semibold text-[#1E3A5F] whitespace-nowrap">{jv.voucherNo}</td>
                        <td className="px-3 py-2 font-mono whitespace-nowrap">{jv.businessDate}</td>
                        <td className="px-3 py-2 text-[#596375] whitespace-nowrap">{jv.sourceModule}</td>
                        <td className="px-3 py-2">{jv.description}</td>
                        <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(jv.totalDebits)}</td>
                        <td className="px-3 py-2"><StatusBadge status={jv.status} /></td>
                        <td className="px-3 py-2 text-right whitespace-nowrap">
                          {jv.status === 'DRAFT' ? (
                            <button
                              type="button"
                              disabled={postDraftMutation.isPending}
                              onClick={() => postDraftMutation.mutate(jv.id)}
                              className="rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                            >
                              Post Draft (2nd Sign-Off)
                            </button>
                          ) : jv.status === 'POSTED' && jv.sourceModule === 'AccountingGl' ? (
                            <button
                              type="button"
                              onClick={() => {
                                setReversingJv(jv);
                                setReverseReason('');
                                setReverseIdemKey(createIdempotencyKey());
                              }}
                              className="inline-flex items-center gap-1 rounded border border-rose-300 px-2.5 py-1 text-[11px] font-semibold text-rose-700 hover:bg-rose-50"
                            >
                              <RotateCcw className="h-3 w-3" />
                              Reverse
                            </button>
                          ) : (
                            <span className="text-[#596375]">Immutable</span>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </div>
      ) : null}

      <ModalDialog
        open={Boolean(reversingJv)}
        title={reversingJv ? `Reverse Manual Journal — ${reversingJv.voucherNo}` : 'Reverse Journal'}
        subtitle="Creates a balanced contra-entry Draft JV that requires a second checker to post."
        onClose={() => setReversingJv(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="rev-reason" className="block font-semibold">Reversal Justification *</label>
            <input
              id="rev-reason"
              placeholder="e.g. Duplicate accrual entry posted in error"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-xs"
              value={reverseReason}
              onChange={(e) => setReverseReason(e.target.value)}
            />
          </div>
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setReversingJv(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">
              Cancel
            </button>
            <button
              type="button"
              disabled={reverseJvMutation.isPending || !reverseReason.trim()}
              onClick={() => reverseJvMutation.mutate()}
              className="rounded bg-rose-700 px-4 py-1.5 font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
            >
              {reverseJvMutation.isPending ? 'Creating Reversal Draft...' : 'Create Reversal Draft'}
            </button>
          </div>
        </div>
      </ModalDialog>
    </div>
  );
}
