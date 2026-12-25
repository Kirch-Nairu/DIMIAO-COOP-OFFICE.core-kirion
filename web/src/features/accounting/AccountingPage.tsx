import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { BookOpen, CheckCircle2, Eye, FileSpreadsheet, FileText, ListTree, Lock, Plus, RotateCcw, Scale, Trash2 } from 'lucide-react';
import { apiRequest, createIdempotencyKey, downloadPdfBlob, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';
import { hasRole, ROLES } from '../../shared/coopLabels';

interface ChartAccount {
  id: string;
  accountCode: string;
  legacyAccountCode: string | null;
  accountTitle: string;
  accountType: string;
  normalBalance: string;
  systemRole: string | null;
  isActive: boolean;
}

interface JournalLineDetail {
  id: string;
  lineNo: number;
  accountId: string;
  accountCode: string;
  accountTitle: string;
  accountType: string;
  debit: number;
  credit: number;
  memo: string | null;
}

interface JournalEntryDetail {
  header: JournalEntry;
  lines: JournalLineDetail[];
}

interface FiscalPeriod {
  id: string;
  periodYear: number;
  periodMonth: number;
  status: string;
  notes: string | null;
  createdAtUtc: string;
  closedAtUtc: string | null;
}

interface StatementLine {
  accountId: string;
  accountCode: string;
  accountTitle: string;
  accountType: string;
  normalBalance: string;
  amount: number;
}

interface FinancialConditionStatement {
  asOfDate: string;
  assets: StatementLine[];
  liabilities: StatementLine[];
  equity: StatementLine[];
  totalAssets: number;
  totalLiabilities: number;
  totalEquity: number;
  currentNetSurplus: number;
  totalLiabilitiesAndEquity: number;
  balanceVariance: number;
  isBalanced: boolean;
}

interface OperationsStatement {
  fromDate: string;
  toDate: string;
  incomeRows: StatementLine[];
  expenseRows: StatementLine[];
  totalIncome: number;
  totalExpenses: number;
  netSurplus: number;
}

interface AccountLedgerLine {
  journalEntryId: string;
  voucherNo: string;
  businessDate: string;
  description: string;
  sourceModule: string;
  debit: number;
  credit: number;
  runningBalance: number;
  memo: string | null;
}

interface AccountLedgerCard {
  account: ChartAccount;
  fromDate: string | null;
  toDate: string | null;
  openingBalance: number;
  totalDebits: number;
  totalCredits: number;
  closingBalance: number;
  lines: AccountLedgerLine[];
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

export function AccountingPage({ onboardingState, userRole }: { onboardingState?: string; userRole?: string }) {
  const qc = useQueryClient();
  const canWriteAccounting = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.SystemAdmin]);
  const today = getManilaBusinessDate();
  const yearStart = `${today.slice(0, 4)}-01-01`;
  const [tab, setTab] = useState<'parity' | 'trial-balance' | 'statements' | 'ledger' | 'journals' | 'controls'>('parity');

  // Trial Balance date filters
  const [tbFromDate, setTbFromDate] = useState('');
  const [tbToDate, setTbToDate] = useState('');

  // CDA Financial Statements date filters
  const [bsAsOfDate, setBsAsOfDate] = useState(today);
  const [isFromDate, setIsFromDate] = useState(yearStart);
  const [isToDate, setIsToDate] = useState(today);

  // GL Account Ledger Card filters
  const [ledgerAccountId, setLedgerAccountId] = useState('');
  const [ledgerFromDate, setLedgerFromDate] = useState('');
  const [ledgerToDate, setLedgerToDate] = useState('');

  // Draft/Posted JV Line Inspector
  const [inspectingJvId, setInspectingJvId] = useState<string | null>(null);

  // Custom COA creator
  const [coaCode, setCoaCode] = useState('');
  const [coaLegacy, setCoaLegacy] = useState('');
  const [coaTitle, setCoaTitle] = useState('');
  const [coaType, setCoaType] = useState<'ASSET' | 'LIABILITY' | 'EQUITY' | 'INCOME' | 'EXPENSE'>('EXPENSE');
  const [coaNormal, setCoaNormal] = useState<'DEBIT' | 'CREDIT'>('DEBIT');

  // Fiscal period close request
  const [closeYear, setCloseYear] = useState(today.slice(0, 4));
  const [closeMonth, setCloseMonth] = useState(String(Number(today.slice(5, 7))));
  const [closeNotes, setCloseNotes] = useState('');
  const [closePeriodIdemKey, setClosePeriodIdemKey] = useState(() => createIdempotencyKey());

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
    queryKey: ['accounting-tb', tbFromDate, tbToDate],
    queryFn: () => {
      const qs = new URLSearchParams();
      if (tbFromDate) qs.set('fromDate', tbFromDate);
      if (tbToDate) qs.set('toDate', tbToDate);
      const q = qs.toString();
      return apiRequest<TrialBalance>(`/api/v1/accounting/trial-balance${q ? `?${q}` : ''}`);
    },
  });

  const parityQuery = useQuery({
    queryKey: ['accounting-parity'],
    queryFn: () => apiRequest<FullParityReport>('/api/v1/accounting/parity'),
  });

  const journalsQuery = useQuery({
    queryKey: ['accounting-journals'],
    queryFn: () => apiRequest<JournalEntry[]>('/api/v1/accounting/journals?limit=100'),
  });

  const jvDetailQuery = useQuery({
    queryKey: ['accounting-jv-detail', inspectingJvId],
    queryFn: () => apiRequest<JournalEntryDetail>(`/api/v1/accounting/journals/${inspectingJvId}`),
    enabled: Boolean(inspectingJvId),
  });

  const bsQuery = useQuery({
    queryKey: ['accounting-bs', bsAsOfDate],
    queryFn: () => apiRequest<FinancialConditionStatement>(`/api/v1/accounting/statements/financial-condition?asOfDate=${bsAsOfDate}`),
    enabled: tab === 'statements',
  });

  const isQuery = useQuery({
    queryKey: ['accounting-is', isFromDate, isToDate],
    queryFn: () => apiRequest<OperationsStatement>(`/api/v1/accounting/statements/operations?fromDate=${isFromDate}&toDate=${isToDate}`),
    enabled: tab === 'statements',
  });

  const effectiveLedgerAccountId = ledgerAccountId || (coaQuery.data?.[0]?.id ?? '');
  const ledgerQuery = useQuery({
    queryKey: ['accounting-ledger', effectiveLedgerAccountId, ledgerFromDate, ledgerToDate],
    queryFn: () => {
      const qs = new URLSearchParams();
      if (ledgerFromDate) qs.set('fromDate', ledgerFromDate);
      if (ledgerToDate) qs.set('toDate', ledgerToDate);
      const q = qs.toString();
      return apiRequest<AccountLedgerCard>(`/api/v1/accounting/accounts/${effectiveLedgerAccountId}/ledger${q ? `?${q}` : ''}`);
    },
    enabled: tab === 'ledger' && Boolean(effectiveLedgerAccountId),
  });

  const periodsQuery = useQuery({
    queryKey: ['accounting-periods'],
    queryFn: () => apiRequest<FiscalPeriod[]>('/api/v1/accounting/periods'),
  });

  const invalidateAll = () => {
    qc.invalidateQueries({ queryKey: ['accounting-tb'] });
    qc.invalidateQueries({ queryKey: ['accounting-parity'] });
    qc.invalidateQueries({ queryKey: ['accounting-journals'] });
    qc.invalidateQueries({ queryKey: ['accounting-coa'] });
    qc.invalidateQueries({ queryKey: ['accounting-bs'] });
    qc.invalidateQueries({ queryKey: ['accounting-is'] });
    qc.invalidateQueries({ queryKey: ['accounting-ledger'] });
    qc.invalidateQueries({ queryKey: ['accounting-periods'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
  };

  const createCoaMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/accounting/coa', {
        method: 'POST',
        body: JSON.stringify({
          accountCode: coaCode.trim(),
          legacyAccountCode: coaLegacy.trim() || null,
          accountTitle: coaTitle.trim(),
          accountType: coaType,
          normalBalance: coaNormal,
        }),
      }),
    onSuccess: () => {
      setCoaCode('');
      setCoaLegacy('');
      setCoaTitle('');
      invalidateAll();
      setNotice({ tone: 'success', text: 'Custom GL account created in Chart of Accounts.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const requestClosePeriodMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/accounting/periods/close-request', {
        method: 'POST',
        idempotencyKey: closePeriodIdemKey,
        body: JSON.stringify({
          periodYear: Number(closeYear),
          periodMonth: Number(closeMonth),
          notes: closeNotes.trim() || null,
        }),
      }),
    onSuccess: () => {
      setClosePeriodIdemKey(createIdempotencyKey());
      setCloseNotes('');
      invalidateAll();
      setNotice({ tone: 'info', text: 'Fiscal period close requested. A second distinct officer must approve to lock the period.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveClosePeriodMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest(`/api/v1/accounting/periods/${id}/approve`, {
        method: 'POST',
        idempotencyKey: `approve-period-${id}`,
      }),
    onSuccess: () => {
      invalidateAll();
      setNotice({ tone: 'success', text: 'Accounting period LOCKED (CLOSED). Backdated postings in this month are now blocked.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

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
            href={`/api/v1/exports/trial-balance.csv${tbToDate ? `?asOfDate=${tbToDate}` : ''}`}
            download
            className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
          >
            <FileSpreadsheet className="h-3.5 w-3.5" />
            Export Trial Balance CSV
          </a>
          <button
            type="button"
            onClick={async () => {
              try {
                const saved = await downloadPdfBlob('/api/v1/documents/trial-balance.pdf', 'trial-balance.pdf');
                setNotice({ tone: 'success', text: `Downloaded ${saved}.` });
              } catch (e) {
                setNotice({ tone: 'error', text: e instanceof Error ? e.message : 'Unable to generate Trial Balance PDF.' });
              }
            }}
            className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
          >
            <FileText className="h-3.5 w-3.5" />
            Download Trial Balance PDF
          </button>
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
          Trial Balance ({(tbQuery.data?.rows ?? []).length})
        </button>
        <button
          type="button"
          onClick={() => setTab('statements')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            tab === 'statements' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <FileSpreadsheet className="h-3.5 w-3.5" />
          CDA Statements
        </button>
        <button
          type="button"
          onClick={() => setTab('ledger')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            tab === 'ledger' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <ListTree className="h-3.5 w-3.5" />
          GL Account Card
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
        <button
          type="button"
          onClick={() => setTab('controls')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            tab === 'controls' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <Lock className="h-3.5 w-3.5" />
          COA &amp; Period Locks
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

      {/* TAB 2: Trial Balance (Date-Filtered) */}
      {tab === 'trial-balance' ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="text-sm font-bold text-[#1E3A5F]">General Ledger Trial Balance</h3>
              <p className="text-xs text-[#596375]">
                As of {tbQuery.data?.asOfBusinessDate ?? getManilaBusinessDate()} · Unposted Draft Journals: <strong>{tbQuery.data?.draftJournalCount ?? 0}</strong>
              </p>
            </div>
            <div className="flex flex-wrap items-center gap-2 text-xs">
              <label className="flex items-center gap-1">
                <span className="text-[#596375]">From:</span>
                <input type="date" className="rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={tbFromDate} onChange={(e) => setTbFromDate(e.target.value)} />
              </label>
              <label className="flex items-center gap-1">
                <span className="text-[#596375]">To / As-Of:</span>
                <input type="date" className="rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={tbToDate} onChange={(e) => setTbToDate(e.target.value)} />
              </label>
              {(tbFromDate || tbToDate) ? (
                <button type="button" onClick={() => { setTbFromDate(''); setTbToDate(''); }} className="rounded border border-[#C9CFD7] px-2 py-1 text-xs text-[#596375] hover:bg-[#F4F5F7]">
                  Clear
                </button>
              ) : null}
            </div>
          </div>
          {tbQuery.data ? (
            <div className="mt-3 flex flex-wrap items-center gap-3 text-xs tabular-nums">
              <span>Debits: <strong className="font-mono">{formatPhp(tbQuery.data.totalDebits)}</strong></span>
              <span>Credits: <strong className="font-mono">{formatPhp(tbQuery.data.totalCredits)}</strong></span>
              <StatusBadge
                status={tbQuery.data.isBalanced ? 'RECONCILED' : 'VARIANCE'}
                label={tbQuery.data.isBalanced ? 'Balanced (₱0.00)' : `Diff ${formatPhp(tbQuery.data.trialBalanceDifference)}`}
              />
            </div>
          ) : null}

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

      {/* TAB 2B: CDA Financial Statements */}
      {tab === 'statements' ? (
        <div className="grid grid-cols-1 gap-5 lg:grid-cols-2">
          {/* Statement of Financial Condition (Balance Sheet) */}
          <section className="rounded-lg border border-[#E2E5E9] bg-white p-5 space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div>
                <h3 className="text-sm font-bold text-[#1E3A5F]">CDA Statement of Financial Condition</h3>
                <p className="text-xs text-[#596375]">Assets = Liabilities + Equity + Current Net Surplus</p>
              </div>
              <input type="date" className="rounded border border-[#C9CFD7] px-2.5 py-1 text-xs" value={bsAsOfDate} onChange={(e) => setBsAsOfDate(e.target.value)} />
            </div>
            {bsQuery.data ? (
              <div className="space-y-3 text-xs tabular-nums">
                <StatusBadge
                  status={bsQuery.data.isBalanced ? 'RECONCILED' : 'VARIANCE'}
                  label={bsQuery.data.isBalanced ? `Balanced · Assets ${formatPhp(bsQuery.data.totalAssets)}` : `Variance ${formatPhp(bsQuery.data.balanceVariance)}`}
                />
                <div>
                  <h4 className="font-bold text-[#1E3A5F] border-b border-[#E2E5E9] pb-1">ASSETS</h4>
                  {bsQuery.data.assets.map((r) => (
                    <div key={r.accountId} className="flex justify-between py-1">
                      <span><span className="font-mono text-[#596375] mr-1.5">{r.accountCode}</span>{r.accountTitle}</span>
                      <span className="font-mono">{formatPhp(r.amount)}</span>
                    </div>
                  ))}
                  <div className="flex justify-between border-t border-[#E2E5E9] pt-1 font-bold">
                    <span>Total Assets</span>
                    <span className="font-mono">{formatPhp(bsQuery.data.totalAssets)}</span>
                  </div>
                </div>
                <div>
                  <h4 className="font-bold text-[#1E3A5F] border-b border-[#E2E5E9] pb-1">LIABILITIES</h4>
                  {bsQuery.data.liabilities.map((r) => (
                    <div key={r.accountId} className="flex justify-between py-1">
                      <span><span className="font-mono text-[#596375] mr-1.5">{r.accountCode}</span>{r.accountTitle}</span>
                      <span className="font-mono">{formatPhp(r.amount)}</span>
                    </div>
                  ))}
                  <div className="flex justify-between border-t border-[#E2E5E9] pt-1 font-semibold">
                    <span>Total Liabilities</span>
                    <span className="font-mono">{formatPhp(bsQuery.data.totalLiabilities)}</span>
                  </div>
                </div>
                <div>
                  <h4 className="font-bold text-[#1E3A5F] border-b border-[#E2E5E9] pb-1">EQUITY &amp; STATUTORY FUNDS</h4>
                  {bsQuery.data.equity.map((r) => (
                    <div key={r.accountId} className="flex justify-between py-1">
                      <span><span className="font-mono text-[#596375] mr-1.5">{r.accountCode}</span>{r.accountTitle}</span>
                      <span className="font-mono">{formatPhp(r.amount)}</span>
                    </div>
                  ))}
                  <div className="flex justify-between py-1 italic text-[#1E3A5F]">
                    <span>Current Net Surplus (Undistributed)</span>
                    <span className="font-mono">{formatPhp(bsQuery.data.currentNetSurplus)}</span>
                  </div>
                  <div className="flex justify-between border-t border-[#E2E5E9] pt-1 font-bold">
                    <span>Total Liabilities, Equity &amp; Net Surplus</span>
                    <span className="font-mono">{formatPhp(bsQuery.data.totalLiabilitiesAndEquity)}</span>
                  </div>
                </div>
              </div>
            ) : <p className="text-xs text-[#596375]">Loading Balance Sheet...</p>}
          </section>

          {/* Statement of Operations (Income Statement) */}
          <section className="rounded-lg border border-[#E2E5E9] bg-white p-5 space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div>
                <h3 className="text-sm font-bold text-[#1E3A5F]">CDA Statement of Operations</h3>
                <p className="text-xs text-[#596375]">Revenues, Operating Expenses &amp; Net Surplus</p>
              </div>
              <div className="flex items-center gap-1.5 text-xs">
                <input type="date" className="rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={isFromDate} onChange={(e) => setIsFromDate(e.target.value)} />
                <span>to</span>
                <input type="date" className="rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={isToDate} onChange={(e) => setIsToDate(e.target.value)} />
              </div>
            </div>
            {isQuery.data ? (
              <div className="space-y-3 text-xs tabular-nums">
                <div>
                  <h4 className="font-bold text-[#1E3A5F] border-b border-[#E2E5E9] pb-1">INCOME / REVENUES</h4>
                  {isQuery.data.incomeRows.length === 0 ? <p className="py-1 text-[#596375]">No posted revenues in period.</p> : isQuery.data.incomeRows.map((r) => (
                    <div key={r.accountId} className="flex justify-between py-1">
                      <span><span className="font-mono text-[#596375] mr-1.5">{r.accountCode}</span>{r.accountTitle}</span>
                      <span className="font-mono">{formatPhp(r.amount)}</span>
                    </div>
                  ))}
                  <div className="flex justify-between border-t border-[#E2E5E9] pt-1 font-semibold">
                    <span>Total Revenues</span>
                    <span className="font-mono">{formatPhp(isQuery.data.totalIncome)}</span>
                  </div>
                </div>
                <div>
                  <h4 className="font-bold text-[#1E3A5F] border-b border-[#E2E5E9] pb-1">OPERATING EXPENSES</h4>
                  {isQuery.data.expenseRows.length === 0 ? <p className="py-1 text-[#596375]">No posted expenses in period.</p> : isQuery.data.expenseRows.map((r) => (
                    <div key={r.accountId} className="flex justify-between py-1">
                      <span><span className="font-mono text-[#596375] mr-1.5">{r.accountCode}</span>{r.accountTitle}</span>
                      <span className="font-mono">{formatPhp(r.amount)}</span>
                    </div>
                  ))}
                  <div className="flex justify-between border-t border-[#E2E5E9] pt-1 font-semibold">
                    <span>Total Expenses</span>
                    <span className="font-mono">{formatPhp(isQuery.data.totalExpenses)}</span>
                  </div>
                </div>
                <div className="flex justify-between rounded bg-[#FAFBF9] border border-[#E2E5E9] p-3 text-sm font-bold text-[#1E3A5F]">
                  <span>Net Surplus / (Deficit)</span>
                  <span className="font-mono">{formatPhp(isQuery.data.netSurplus)}</span>
                </div>
              </div>
            ) : <p className="text-xs text-[#596375]">Loading Statement of Operations...</p>}
          </section>
        </div>
      ) : null}

      {/* TAB 2C: GL Account Ledger Card */}
      {tab === 'ledger' ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5 space-y-4">
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-4">
            <div className="sm:col-span-2">
              <label className="block text-xs font-semibold">GL Account</label>
              <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={effectiveLedgerAccountId} onChange={(e) => setLedgerAccountId(e.target.value)}>
                {(coaQuery.data ?? []).map((a) => (
                  <option key={a.id} value={a.id}>{a.accountCode} — {a.accountTitle} ({a.accountType})</option>
                ))}
              </select>
            </div>
            <div>
              <label className="block text-xs font-semibold">From Date</label>
              <input type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={ledgerFromDate} onChange={(e) => setLedgerFromDate(e.target.value)} />
            </div>
            <div>
              <label className="block text-xs font-semibold">To Date</label>
              <input type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={ledgerToDate} onChange={(e) => setLedgerToDate(e.target.value)} />
            </div>
          </div>

          {ledgerQuery.data ? (
            <div className="space-y-3">
              <div className="flex flex-wrap gap-4 rounded bg-[#FAFBF9] border border-[#E2E5E9] px-4 py-2.5 text-xs tabular-nums">
                <span>Opening: <strong className="font-mono">{formatPhp(ledgerQuery.data.openingBalance)}</strong></span>
                <span>Period Debits: <strong className="font-mono">{formatPhp(ledgerQuery.data.totalDebits)}</strong></span>
                <span>Period Credits: <strong className="font-mono">{formatPhp(ledgerQuery.data.totalCredits)}</strong></span>
                <span>Closing: <strong className="font-mono text-[#1E3A5F]">{formatPhp(ledgerQuery.data.closingBalance)}</strong></span>
              </div>
              <div className="overflow-x-auto">
                <table className="w-full text-left text-xs tabular-nums">
                  <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                    <tr>
                      <th className="px-3 py-2">Date</th>
                      <th className="px-3 py-2">Voucher No.</th>
                      <th className="px-3 py-2">Description / Memo</th>
                      <th className="px-3 py-2 text-right">Debit</th>
                      <th className="px-3 py-2 text-right">Credit</th>
                      <th className="px-3 py-2 text-right">Running Balance</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-[#E2E5E9]">
                    {ledgerQuery.data.lines.map((l, idx) => (
                      <tr key={`${l.journalEntryId}-${idx}`}>
                        <td className="px-3 py-2 font-mono whitespace-nowrap">{l.businessDate}</td>
                        <td className="px-3 py-2 font-mono font-semibold text-[#1E3A5F] whitespace-nowrap">{l.voucherNo}</td>
                        <td className="px-3 py-2">{l.description}{l.memo ? <span className="text-[#596375]"> · {l.memo}</span> : null}</td>
                        <td className="px-3 py-2 text-right font-mono">{l.debit > 0 ? formatPhp(l.debit) : '—'}</td>
                        <td className="px-3 py-2 text-right font-mono">{l.credit > 0 ? formatPhp(l.credit) : '—'}</td>
                        <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(l.runningBalance)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          ) : null}
        </section>
      ) : null}

      {/* TAB 3: General Journal (Manual Draft JV + Line Inspector + Post + Reverse) */}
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
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              onClick={() => setInspectingJvId(jv.id)}
                              className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                            >
                              <Eye className="h-3 w-3" /> Lines
                            </button>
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
                          </div>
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

      {/* TAB 4: Custom COA Creator & Fiscal Period Locking */}
      {tab === 'controls' ? (
        <div className="grid grid-cols-1 gap-5 lg:grid-cols-2">
          <section className="rounded-lg border border-[#E2E5E9] bg-white p-5 space-y-3">
            <h3 className="text-sm font-bold text-[#1E3A5F]">Create Custom Chart of Accounts Entry</h3>
            <p className="text-xs text-[#596375]">Add custom bank sub-accounts, expense lines, or cooperative fund accounts.</p>
            <div className="grid grid-cols-2 gap-2.5 text-xs">
              <div>
                <label className="block font-semibold">Account Code *</label>
                <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" placeholder="e.g. 50280" value={coaCode} onChange={(e) => setCoaCode(e.target.value)} />
              </div>
              <div>
                <label className="block font-semibold">Legacy 4-Digit Code</label>
                <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" placeholder="Optional" value={coaLegacy} onChange={(e) => setCoaLegacy(e.target.value)} />
              </div>
              <div className="col-span-2">
                <label className="block font-semibold">Account Title *</label>
                <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" placeholder="e.g. Security & Janitorial Services" value={coaTitle} onChange={(e) => setCoaTitle(e.target.value)} />
              </div>
              <div>
                <label className="block font-semibold">Account Type</label>
                <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={coaType} onChange={(e) => {
                  const t = e.target.value as 'ASSET' | 'LIABILITY' | 'EQUITY' | 'INCOME' | 'EXPENSE';
                  setCoaType(t);
                  setCoaNormal(t === 'ASSET' || t === 'EXPENSE' ? 'DEBIT' : 'CREDIT');
                }}>
                  <option value="ASSET">Asset</option>
                  <option value="LIABILITY">Liability</option>
                  <option value="EQUITY">Equity</option>
                  <option value="INCOME">Income</option>
                  <option value="EXPENSE">Expense</option>
                </select>
              </div>
              <div>
                <label className="block font-semibold">Normal Balance</label>
                <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={coaNormal} onChange={(e) => setCoaNormal(e.target.value as 'DEBIT' | 'CREDIT')}>
                  <option value="DEBIT">Debit</option>
                  <option value="CREDIT">Credit</option>
                </select>
              </div>
            </div>
              <button
                type="button"
                disabled={createCoaMutation.isPending || !coaCode.trim() || !coaTitle.trim() || !canWriteAccounting}
                onClick={() => createCoaMutation.mutate()}
                className="rounded bg-[#1E3A5F] px-4 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
              >
                {createCoaMutation.isPending ? 'Creating...' : 'Create GL Account'}
              </button>
          </section>

          <section className="rounded-lg border border-[#E2E5E9] bg-white p-5 space-y-3">
            <h3 className="text-sm font-bold text-[#1E3A5F]">Monthly / Annual Accounting Period Lock</h3>
            <p className="text-xs text-[#596375]">Dual-control (Bookkeeper + Branch Head) period closing blocks any backdated operational or manual posting into a closed month.</p>
            <div className="grid grid-cols-3 gap-2 text-xs">
              <div>
                <label className="block font-semibold">Year</label>
                <input type="number" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" value={closeYear} onChange={(e) => { setCloseYear(e.target.value); setClosePeriodIdemKey(createIdempotencyKey()); }} />
              </div>
              <div>
                <label className="block font-semibold">Month (1–12)</label>
                <input type="number" min={1} max={12} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" value={closeMonth} onChange={(e) => { setCloseMonth(e.target.value); setClosePeriodIdemKey(createIdempotencyKey()); }} />
              </div>
              <div>
                <label className="block font-semibold">Notes</label>
                <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" placeholder="Month-end close" value={closeNotes} onChange={(e) => setCloseNotes(e.target.value)} />
              </div>
            </div>
            {canWriteAccounting ? (
              <button
                type="button"
                disabled={requestClosePeriodMutation.isPending}
                onClick={() => requestClosePeriodMutation.mutate()}
                className="rounded bg-amber-700 px-4 py-1.5 text-xs font-semibold text-white hover:bg-amber-800 disabled:opacity-50"
              >
                {requestClosePeriodMutation.isPending ? 'Requesting...' : 'Request Period Close'}
              </button>
            ) : null}

            <div className="mt-3 overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-2.5 py-1.5">Period</th>
                    <th className="px-2.5 py-1.5">Status</th>
                    <th className="px-2.5 py-1.5">Notes</th>
                    <th className="px-2.5 py-1.5 text-right">Action</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(periodsQuery.data ?? []).map((p) => (
                    <tr key={p.id}>
                      <td className="px-2.5 py-1.5 font-mono font-semibold">{p.periodYear}-{String(p.periodMonth).padStart(2, '0')}</td>
                      <td className="px-2.5 py-1.5"><StatusBadge status={p.status} /></td>
                      <td className="px-2.5 py-1.5 text-[#596375]">{p.notes ?? '—'}</td>
                      <td className="px-2.5 py-1.5 text-right">
                        {p.status === 'PENDING_CLOSE' ? (
                          canWriteAccounting ? (
                            <button
                              type="button"
                              disabled={approveClosePeriodMutation.isPending}
                              onClick={() => approveClosePeriodMutation.mutate(p.id)}
                              className="rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                            >
                              Approve &amp; Lock
                            </button>
                          ) : <span className="text-[#596375]">Pending Approval</span>
                        ) : <span className="text-[#596375]">Locked</span>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        </div>
      ) : null}

      {/* Journal Entry Line Inspector Modal */}
      <ModalDialog
        open={Boolean(inspectingJvId)}
        title={jvDetailQuery.data ? `Journal Entry ${jvDetailQuery.data.header.voucherNo}` : 'Inspecting Journal Lines...'}
        subtitle={jvDetailQuery.data ? `${jvDetailQuery.data.header.businessDate} · ${jvDetailQuery.data.header.sourceModule} · ${jvDetailQuery.data.header.description}` : undefined}
        onClose={() => setInspectingJvId(null)}
      >
        {jvDetailQuery.data ? (
          <div className="space-y-3 text-xs tabular-nums">
            <div className="flex items-center justify-between">
              <StatusBadge status={jvDetailQuery.data.header.status} />
              <span>Total Dr/Cr: <strong className="font-mono">{formatPhp(jvDetailQuery.data.header.totalDebits)}</strong></span>
            </div>
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-2 py-1.5">#</th>
                  <th className="px-2 py-1.5">Account</th>
                  <th className="px-2 py-1.5">Memo</th>
                  <th className="px-2 py-1.5 text-right">Debit</th>
                  <th className="px-2 py-1.5 text-right">Credit</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {jvDetailQuery.data.lines.map((l) => (
                  <tr key={l.id}>
                    <td className="px-2 py-1.5 font-mono">{l.lineNo}</td>
                    <td className="px-2 py-1.5"><span className="font-mono font-semibold">{l.accountCode}</span> — {l.accountTitle}</td>
                    <td className="px-2 py-1.5 text-[#596375]">{l.memo ?? '—'}</td>
                    <td className="px-2 py-1.5 text-right font-mono">{l.debit > 0 ? formatPhp(l.debit) : '—'}</td>
                    <td className="px-2 py-1.5 text-right font-mono">{l.credit > 0 ? formatPhp(l.credit) : '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : <p className="text-xs text-[#596375]">Loading journal lines...</p>}
      </ModalDialog>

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
