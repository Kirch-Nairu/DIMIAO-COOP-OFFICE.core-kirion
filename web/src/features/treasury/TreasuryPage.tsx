import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownLeft, ArrowLeftRight, ArrowUpRight, Calculator, CheckSquare, Landmark, Plus, Printer, RotateCcw, Scale } from 'lucide-react';
import {
  apiRequest,
  createIdempotencyKey,
  formatPhp,
  getManilaBusinessDate,
  openPostPdfBlob,
} from '../../shared/apiClient';
import { EmptyState, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';
import { hasRole, ROLES } from '../../shared/coopLabels';

interface ChartAccountOption {
  id: string;
  accountCode: string;
  accountTitle: string;
  accountType: string;
  normalBalance: string;
  systemRole: string | null;
  isActive: boolean;
}

interface DisbursementRequestItem {
  id: string;
  cashBankAccountId: string;
  businessDate: string;
  amount: number;
  counterAccountId: string;
  payeeName: string;
  description: string;
  cvRef: string | null;
  status: string;
  rejectionReason: string | null;
}

interface DailyCashCountItem {
  id: string;
  cashBankAccountId: string;
  businessDate: string;
  systemBookBalance: number;
  physicalCountedAmount: number;
  varianceAmount: number;
  remarks: string | null;
  status: string;
}

interface BankReconciliationItem {
  id: string;
  cashBankAccountId: string;
  statementDate: string;
  bankStatementBalance: number;
  depositsInTransit: number;
  outstandingChecks: number;
  adjustedBankBalance: number;
  glBookBalance: number;
  varianceAmount: number;
  notes: string | null;
  status: string;
}

const PROTECTED_CONTROL_ROLES = new Set([
  'CASH_ON_HAND', 'PETTY_CASH', 'BANK_GENERAL', 'BANK_SAVINGS',
  'LOANS_RECEIVABLE', 'MEMBERS_SHARE_CAPITAL', 'MEMBERS_SAVINGS', 'TRADE_AR',
]);

interface CashBankAccount {
  id: string;
  accountCode: string;
  accountName: string;
  accountKind: string;
  bankName: string | null;
  glAccountId: string;
  currentBalance: number;
  isActive: boolean;
}

interface CashTransactionItem {
  id: string;
  referenceNo: string;
  businessDate: string;
  direction: string;
  cashBankAccountId: string;
  accountCode: string;
  accountName: string;
  amount: number;
  counterpartyName: string;
  memberId: string | null;
  sourceModule: string;
  orCvRef: string | null;
  recordedAtUtc: string;
}

interface TreasuryReversalItem {
  id: string;
  transactionId: string;
  businessDate: string;
  reason: string;
  status: string;
}

export function TreasuryPage({ userRole }: { userRole?: string }) {
  const qc = useQueryClient();
  const canManageAccounts = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]);
  const canApproveHighValue = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin]);
  const canRejectHighValue = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]);
  const canApproveReversal = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.SystemAdmin]);
  const canVerifyCashCount = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canViewBankRecon = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canPrepareBankRecon = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.SystemAdmin]);
  const canApproveBankRecon = hasRole(userRole, [ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const [tab, setTab] = useState<'receipt' | 'disbursement' | 'transfer' | 'cash-count' | 'bank-recon'>('receipt');

  // Cash Receipt form
  const [recAccountId, setRecAccountId] = useState('');
  const [recCounterAccountId, setRecCounterAccountId] = useState('');
  const [recAmount, setRecAmount] = useState('');
  const [recCounterparty, setRecCounterparty] = useState('');
  const [recDesc, setRecDesc] = useState('');
  const [recOrRef, setRecOrRef] = useState('');
  const [recDate, setRecDate] = useState(getManilaBusinessDate());
  const [recIdemKey, setRecIdemKey] = useState(() => createIdempotencyKey());

  // Disbursement / Expense form
  const [disbAccountId, setDisbAccountId] = useState('');
  const [disbCounterAccountId, setDisbCounterAccountId] = useState('');
  const [disbAmount, setDisbAmount] = useState('');
  const [disbPayee, setDisbPayee] = useState('');
  const [disbDesc, setDisbDesc] = useState('');
  const [disbCvRef, setDisbCvRef] = useState('');
  const [disbDate, setDisbDate] = useState(getManilaBusinessDate());
  const [disbIdemKey, setDisbIdemKey] = useState(() => createIdempotencyKey());
  const [disbReqIdemKey, setDisbReqIdemKey] = useState(() => createIdempotencyKey());

  // Custom Cash/Bank account modal
  const [showAddAccount, setShowAddAccount] = useState(false);
  const [newAcctCode, setNewAcctCode] = useState('');
  const [newAcctName, setNewAcctName] = useState('');
  const [newAcctKind, setNewAcctKind] = useState<'CASH' | 'BANK'>('BANK');
  const [newBankName, setNewBankName] = useState('');
  const [newAcctGlId, setNewAcctGlId] = useState('');

  // High-value disbursement reject modal
  const [rejectDisbTarget, setRejectDisbTarget] = useState<DisbursementRequestItem | null>(null);
  const [rejectDisbReason, setRejectDisbReason] = useState('');

  // Daily Cash Count form
  const [ccAccountId, setCcAccountId] = useState('');
  const [ccDate, setCcDate] = useState(getManilaBusinessDate());
  const [ccPhysical, setCcPhysical] = useState('');
  const [ccRemarks, setCcRemarks] = useState('');

  // Bank Reconciliation form
  const [brAccountId, setBrAccountId] = useState('');
  const [brStmtDate, setBrStmtDate] = useState(getManilaBusinessDate());
  const [brStmtBal, setBrStmtBal] = useState('');
  const [brDit, setBrDit] = useState('0');
  const [brOc, setBrOc] = useState('0');
  const [brNotes, setBrNotes] = useState('');

  // Inter-Account Transfer form
  const [fromAcctId, setFromAcctId] = useState('');
  const [toAcctId, setToAcctId] = useState('');
  const [transferAmount, setTransferAmount] = useState('');
  const [transferSlipRef, setTransferSlipRef] = useState('');
  const [transferRemarks, setTransferRemarks] = useState('');
  const [transferDate, setTransferDate] = useState(getManilaBusinessDate());
  const [transferIdemKey, setTransferIdemKey] = useState(() => createIdempotencyKey());

  const [printingTxId, setPrintingTxId] = useState<string | null>(null);
  const [reverseTxTarget, setReverseTxTarget] = useState<CashTransactionItem | null>(null);
  const [reverseTxReason, setReverseTxReason] = useState('');
  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const accountsQuery = useQuery({
    queryKey: ['treasury-accounts'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const coaQuery = useQuery({
    queryKey: ['treasury-coa'],
    queryFn: () => apiRequest<ChartAccountOption[]>('/api/v1/accounting/coa'),
  });

  const transactionsQuery = useQuery({
    queryKey: ['treasury-transactions'],
    queryFn: () => apiRequest<CashTransactionItem[]>('/api/v1/treasury/transactions?limit=50'),
  });

  const reversalsQuery = useQuery({
    queryKey: ['treasury-reversals'],
    queryFn: () => apiRequest<TreasuryReversalItem[]>('/api/v1/treasury/reversals?status=PENDING_APPROVAL'),
  });

  const disbRequestsQuery = useQuery({
    queryKey: ['treasury-disb-requests'],
    queryFn: () => apiRequest<DisbursementRequestItem[]>('/api/v1/treasury/disbursement-requests'),
  });

  const cashCountsQuery = useQuery({
    queryKey: ['treasury-cash-counts'],
    queryFn: () => apiRequest<DailyCashCountItem[]>('/api/v1/treasury/cash-counts'),
  });

  const bankReconsQuery = useQuery({
    queryKey: ['treasury-bank-recons'],
    queryFn: () => apiRequest<BankReconciliationItem[]>('/api/v1/treasury/bank-reconciliations'),
    enabled: canViewBankRecon,
  });

  const accounts = useMemo(() => accountsQuery.data ?? [], [accountsQuery.data]);
  const treasuryGlIds = useMemo(() => new Set(accounts.map((a) => a.glAccountId)), [accounts]);
  const nonControlCoa = useMemo(
    () =>
      (coaQuery.data ?? []).filter(
        (c) => c.isActive && (!c.systemRole || !PROTECTED_CONTROL_ROLES.has(c.systemRole)) && !treasuryGlIds.has(c.id),
      ),
    [coaQuery.data, treasuryGlIds],
  );

  const receiptCoaOptions = useMemo(() => {
    const preferred = nonControlCoa.filter((c) => c.accountType === 'INCOME' || c.accountType === 'LIABILITY' || c.accountType === 'EQUITY');
    return preferred.length > 0 ? preferred : nonControlCoa;
  }, [nonControlCoa]);

  const disbursementCoaOptions = useMemo(() => {
    const expenses = nonControlCoa.filter((c) => c.accountType === 'EXPENSE');
    const others = nonControlCoa.filter((c) => c.accountType !== 'EXPENSE');
    return [...expenses, ...others];
  }, [nonControlCoa]);

  const assetCoaOptions = useMemo(
    () =>
      (coaQuery.data ?? []).filter(
        (c) =>
          c.isActive &&
          c.accountType === 'ASSET' &&
          c.normalBalance === 'DEBIT' &&
          !treasuryGlIds.has(c.id) &&
          c.systemRole !== 'LOANS_RECEIVABLE' &&
          c.systemRole !== 'TRADE_AR',
      ),
    [coaQuery.data, treasuryGlIds],
  );

  const defaultCash = accounts.find((a) => a.accountCode === 'CASH_ON_HAND') ?? accounts[0];
  const defaultBank = accounts.find((a) => a.accountCode === 'BANK_GENERAL') ?? accounts[1] ?? accounts[0];

  const effectiveRecAcct = recAccountId || (defaultCash?.id ?? '');
  const effectiveRecCounterId = recCounterAccountId || (receiptCoaOptions.find((c) => c.systemRole === 'OTHER_OPERATING_INCOME')?.id ?? receiptCoaOptions[0]?.id ?? '');
  const effectiveDisbAcct = disbAccountId || (defaultCash?.id ?? '');
  const effectiveDisbCounterId = disbCounterAccountId || (disbursementCoaOptions.find((c) => c.systemRole === 'OFFICE_ADMIN_EXPENSE')?.id ?? disbursementCoaOptions[0]?.id ?? '');
  const effectiveFromAcct = fromAcctId || (defaultCash?.id ?? '');
  const effectiveToAcct = toAcctId || (defaultBank?.id ?? '');
  const effectiveCcAcct = ccAccountId || (defaultCash?.id ?? '');
  const effectiveBrAcct = brAccountId || (defaultBank?.id ?? '');

  const invalidateTreasury = () => {
    qc.invalidateQueries({ queryKey: ['treasury-accounts'] });
    qc.invalidateQueries({ queryKey: ['treasury-transactions'] });
    qc.invalidateQueries({ queryKey: ['treasury-reversals'] });
    qc.invalidateQueries({ queryKey: ['treasury-disb-requests'] });
    qc.invalidateQueries({ queryKey: ['treasury-cash-counts'] });
    qc.invalidateQueries({ queryKey: ['treasury-bank-recons'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
  };

  const requestReverseTxMutation = useMutation({
    mutationFn: () => {
      if (!reverseTxTarget) return Promise.reject(new Error('No transaction selected.'));
      return apiRequest(`/api/v1/treasury/transactions/${reverseTxTarget.id}/reverse-request`, {
        method: 'POST',
        idempotencyKey: `tr-rev-req-${reverseTxTarget.id}`,
        body: JSON.stringify({ businessDate: getManilaBusinessDate(), reason: reverseTxReason.trim() }),
      });
    },
    onSuccess: () => {
      setReverseTxTarget(null);
      setReverseTxReason('');
      invalidateTreasury();
      setNotice({ tone: 'info', text: 'Treasury reversal requested. Requires 2nd sign-off (Bookkeeper / Branch Head) to execute.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveReverseTxMutation = useMutation({
    mutationFn: (txId: string) =>
      apiRequest(`/api/v1/treasury/transactions/${txId}/approve`, {
        method: 'POST',
        idempotencyKey: `tr-rev-app-${txId}`,
      }),
    onSuccess: () => {
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Treasury reversal approved: cash balance & GL reversed, physical serial permanently VOIDED.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const receiptMutation = useMutation({
    mutationFn: () => {
      if (!effectiveRecAcct) return Promise.reject(new Error('Select a receiving Cash/Bank account.'));
      if (!effectiveRecCounterId) return Promise.reject(new Error('Select a credit GL account.'));
      const amt = Number(recAmount);
      if (!amt || amt <= 0) return Promise.reject(new Error('Enter a positive receipt amount.'));
      return apiRequest('/api/v1/treasury/receipts', {
        method: 'POST',
        idempotencyKey: recIdemKey,
        body: JSON.stringify({
          cashBankAccountId: effectiveRecAcct,
          businessDate: recDate,
          amount: amt,
          counterAccountId: effectiveRecCounterId,
          counterpartyName: recCounterparty.trim(),
          description: recDesc.trim(),
          orRef: recOrRef.trim() || null,
        }),
      });
    },
    onSuccess: () => {
      setRecIdemKey(createIdempotencyKey());
      setRecAmount('');
      setRecCounterparty('');
      setRecDesc('');
      setRecOrRef('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Cash receipt recorded and balanced GL entry posted.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const disbursementMutation = useMutation({
    mutationFn: () => {
      if (!effectiveDisbAcct) return Promise.reject(new Error('Select a disbursing Cash/Bank account.'));
      if (!effectiveDisbCounterId) return Promise.reject(new Error('Select an expense / debit GL account.'));
      const amt = Number(disbAmount);
      if (!amt || amt <= 0) return Promise.reject(new Error('Enter a positive disbursement amount.'));
      return apiRequest('/api/v1/treasury/disbursements', {
        method: 'POST',
        idempotencyKey: disbIdemKey,
        body: JSON.stringify({
          cashBankAccountId: effectiveDisbAcct,
          businessDate: disbDate,
          amount: amt,
          counterAccountId: effectiveDisbCounterId,
          payeeName: disbPayee.trim(),
          description: disbDesc.trim(),
          cvRef: disbCvRef.trim() || null,
        }),
      });
    },
    onSuccess: () => {
      setDisbIdemKey(createIdempotencyKey());
      setDisbAmount('');
      setDisbPayee('');
      setDisbDesc('');
      setDisbCvRef('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Cash disbursement recorded and balanced GL entry posted.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const submitDisbRequestMutation = useMutation({
    mutationFn: () => {
      if (!effectiveDisbAcct || !effectiveDisbCounterId) return Promise.reject(new Error('Select disbursing account and expense GL account.'));
      const amt = Number(disbAmount);
      if (!amt || amt <= 0) return Promise.reject(new Error('Enter a positive disbursement amount.'));
      return apiRequest('/api/v1/treasury/disbursement-requests', {
        method: 'POST',
        idempotencyKey: disbReqIdemKey,
        body: JSON.stringify({
          cashBankAccountId: effectiveDisbAcct,
          businessDate: disbDate,
          amount: amt,
          counterAccountId: effectiveDisbCounterId,
          payeeName: disbPayee.trim(),
          description: disbDesc.trim(),
          cvRef: disbCvRef.trim() || null,
        }),
      });
    },
    onSuccess: () => {
      setDisbReqIdemKey(createIdempotencyKey());
      setDisbAmount('');
      setDisbPayee('');
      setDisbDesc('');
      setDisbCvRef('');
      invalidateTreasury();
      setNotice({ tone: 'info', text: 'Disbursement submitted to the High-Value Approval Queue for Branch Head sign-off.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveDisbRequestMutation = useMutation({
    mutationFn: (id: string) =>
      apiRequest(`/api/v1/treasury/disbursement-requests/${id}/approve`, {
        method: 'POST',
        idempotencyKey: `approve-disb-${id}`,
      }),
    onSuccess: () => {
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'High-value disbursement approved, disbursed, and posted atomically to GL.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const rejectDisbRequestMutation = useMutation({
    mutationFn: () => {
      if (!rejectDisbTarget) return Promise.reject(new Error('No request selected.'));
      return apiRequest(`/api/v1/treasury/disbursement-requests/${rejectDisbTarget.id}/reject`, {
        method: 'POST',
        body: JSON.stringify({ reason: rejectDisbReason.trim() }),
      });
    },
    onSuccess: () => {
      setRejectDisbTarget(null);
      setRejectDisbReason('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Disbursement request rejected.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const createAccountMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/treasury/accounts', {
        method: 'POST',
        body: JSON.stringify({
          accountCode: newAcctCode.trim(),
          accountName: newAcctName.trim(),
          accountKind: newAcctKind,
          bankName: newBankName.trim() || null,
          maskedAccountNumber: null,
          glAccountId: newAcctGlId,
        }),
      }),
    onSuccess: () => {
      setShowAddAccount(false);
      setNewAcctCode('');
      setNewAcctName('');
      setNewBankName('');
      setNewAcctGlId('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Custom Cash/Bank treasury account created.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const recordCashCountMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/treasury/cash-counts', {
        method: 'POST',
        body: JSON.stringify({
          cashBankAccountId: effectiveCcAcct,
          businessDate: ccDate,
          physicalCountedAmount: Number(ccPhysical),
          denominationsJson: '{}',
          remarks: ccRemarks.trim() || null,
        }),
      }),
    onSuccess: () => {
      setCcPhysical('');
      setCcRemarks('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Daily physical cash count recorded against live book balance.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const verifyCashCountMutation = useMutation({
    mutationFn: (id: string) => apiRequest(`/api/v1/treasury/cash-counts/${id}/verify`, { method: 'POST' }),
    onSuccess: () => {
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Daily physical cash count verified by second officer.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const createBankReconMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/treasury/bank-reconciliations', {
        method: 'POST',
        body: JSON.stringify({
          cashBankAccountId: effectiveBrAcct,
          statementDate: brStmtDate,
          bankStatementBalance: Number(brStmtBal),
          depositsInTransit: Number(brDit) || 0,
          outstandingChecks: Number(brOc) || 0,
          notes: brNotes.trim() || null,
        }),
      }),
    onSuccess: () => {
      setBrStmtBal('');
      setBrDit('0');
      setBrOc('0');
      setBrNotes('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Bank reconciliation worksheet saved for Branch Head approval.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveBankReconMutation = useMutation({
    mutationFn: (id: string) => apiRequest(`/api/v1/treasury/bank-reconciliations/${id}/approve`, { method: 'POST' }),
    onSuccess: () => {
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Bank reconciliation approved.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const transferMutation = useMutation({
    mutationFn: () => {
      if (!effectiveFromAcct || !effectiveToAcct || effectiveFromAcct === effectiveToAcct) {
        return Promise.reject(new Error('Select two distinct Cash/Bank accounts for the transfer.'));
      }
      const amt = Number(transferAmount);
      if (!amt || amt <= 0) return Promise.reject(new Error('Enter a positive transfer amount.'));
      return apiRequest('/api/v1/treasury/transfers', {
        method: 'POST',
        idempotencyKey: transferIdemKey,
        body: JSON.stringify({
          fromAccountId: effectiveFromAcct,
          toAccountId: effectiveToAcct,
          businessDate: transferDate,
          amount: amt,
          slipRef: transferSlipRef.trim() || null,
          remarks: transferRemarks.trim() || 'Inter-account treasury transfer',
        }),
      });
    },
    onSuccess: () => {
      setTransferIdemKey(createIdempotencyKey());
      setTransferAmount('');
      setTransferSlipRef('');
      setTransferRemarks('');
      invalidateTreasury();
      setNotice({ tone: 'success', text: 'Inter-account Cash/Bank transfer posted symmetrically.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const handlePrintPdf = async (tx: CashTransactionItem, kind: 'slip' | 'voucher') => {
    setPrintingTxId(tx.id);
    try {
      if (kind === 'slip') {
        await openPostPdfBlob(
          '/api/v1/documents/payment-slip.pdf',
          { cashTransactionId: tx.id, remarks: `${tx.sourceModule} — ${tx.referenceNo}` },
          `${tx.referenceNo}-payment-slip.pdf`,
        );
      } else {
        await openPostPdfBlob(
          '/api/v1/documents/cash-voucher.pdf',
          { cashTransactionId: tx.id, descriptionOverride: `${tx.sourceModule} disbursement to ${tx.counterpartyName}` },
          `${tx.referenceNo}-cash-voucher.pdf`,
        );
      }
    } catch (e) {
      setNotice({ tone: 'error', text: e instanceof Error ? e.message : 'Unable to generate PDF document.' });
    } finally {
      setPrintingTxId(null);
    }
  };

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Cash &amp; Treasury Operations</h2>
          <p className="text-xs text-[#596375]">
            Monitor live Cash and Bank balances, record standalone receipts, expenses, and bank transfers, verify daily cash counts, and reconcile bank statements.
          </p>
        </div>
        {canManageAccounts ? (
          <button
            type="button"
            onClick={() => setShowAddAccount(true)}
            className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
          >
            <Plus className="h-3.5 w-3.5" /> Add Cash/Bank Account
          </button>
        ) : null}
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Live Cash & Bank Account Cards */}
      <section className="grid grid-cols-1 gap-3.5 sm:grid-cols-2 lg:grid-cols-4">
        {accounts.map((a) => (
          <div key={a.id} className="rounded-lg border border-[#E2E5E9] bg-white p-4">
            <div className="flex items-center justify-between">
              <span className="text-xs font-semibold text-[#596375]">{a.accountName}</span>
              <Landmark className="h-4 w-4 text-[#1E3A5F]" />
            </div>
            <p className="mt-2 font-mono text-lg font-bold text-[#1E3A5F] tabular-nums">{formatPhp(a.currentBalance)}</p>
            <p className="mt-1 text-[11px] text-[#596375]">
              {a.accountKind === 'BANK' ? (a.bankName ?? 'Depository Bank') : 'Office Cash Account'} · {a.accountCode}
            </p>
          </div>
        ))}
      </section>

      {/* 3-Tab Operational Entry Panel */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap gap-2 border-b border-[#E2E5E9] pb-3">
          <button
            type="button"
            onClick={() => setTab('receipt')}
            className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
              tab === 'receipt' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
            }`}
          >
            <ArrowDownLeft className="h-3.5 w-3.5" />
            Record Cash Receipt
          </button>
          <button
            type="button"
            onClick={() => setTab('disbursement')}
            className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
              tab === 'disbursement' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
            }`}
          >
            <ArrowUpRight className="h-3.5 w-3.5" />
            Record Expense / Disbursement
          </button>
          <button
            type="button"
            onClick={() => setTab('transfer')}
            className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
              tab === 'transfer' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
            }`}
          >
            <ArrowLeftRight className="h-3.5 w-3.5" />
            Inter-Account Bank Transfer
          </button>
          <button
            type="button"
            onClick={() => setTab('cash-count')}
            className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
              tab === 'cash-count' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
            }`}
          >
            <Calculator className="h-3.5 w-3.5" />
            Daily Cash Count
          </button>
          {canViewBankRecon ? (
            <button
              type="button"
              onClick={() => setTab('bank-recon')}
              className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
                tab === 'bank-recon' ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
              }`}
            >
              <Scale className="h-3.5 w-3.5" />
              Bank Reconciliation
            </button>
          ) : null}
        </div>

        {tab === 'receipt' ? (
          <div className="mt-4 space-y-3">
            <p className="text-xs text-[#596375]">
              For non-loan / non-CBU miscellaneous receipts (fees, grants, operating income). Member CBU, Savings, and Loan collections must use their respective modules.
            </p>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
              <div>
                <label htmlFor="tr-rec-acct" className="block text-xs font-semibold">Receiving Account</label>
                <select id="tr-rec-acct" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={effectiveRecAcct} onChange={(e) => setRecAccountId(e.target.value)}>
                  {accounts.map((a) => <option key={a.id} value={a.id}>{a.accountName}</option>)}
                </select>
              </div>
              <div>
                <label htmlFor="tr-rec-role" className="block text-xs font-semibold">Credit GL Account</label>
                <select id="tr-rec-role" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={effectiveRecCounterId} onChange={(e) => setRecCounterAccountId(e.target.value)}>
                  {receiptCoaOptions.map((c) => <option key={c.id} value={c.id}>{c.accountCode} — {c.accountTitle}</option>)}
                </select>
              </div>
              <div>
                <label htmlFor="tr-rec-amt" className="block text-xs font-semibold">Amount (PHP) *</label>
                <input id="tr-rec-amt" type="number" step="0.01" min="0.01" placeholder="0.00" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={recAmount} onChange={(e) => { setRecAmount(e.target.value); setRecIdemKey(createIdempotencyKey()); }} />
              </div>
              <div>
                <label htmlFor="tr-rec-from" className="block text-xs font-semibold">Received From *</label>
                <input id="tr-rec-from" placeholder="Payor / organization name" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={recCounterparty} onChange={(e) => setRecCounterparty(e.target.value)} />
              </div>
              <div>
                <label htmlFor="tr-rec-desc" className="block text-xs font-semibold">Particulars / Description *</label>
                <input id="tr-rec-desc" placeholder="e.g. Membership ID fee" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={recDesc} onChange={(e) => setRecDesc(e.target.value)} />
              </div>
              <div className="grid grid-cols-2 gap-2">
                <div>
                  <label htmlFor="tr-rec-date" className="block text-xs font-semibold">Date</label>
                  <input id="tr-rec-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={recDate} onChange={(e) => setRecDate(e.target.value)} />
                </div>
                <div>
                  <label htmlFor="tr-rec-or" className="block text-xs font-semibold">BIR OR No.</label>
                  <input id="tr-rec-or" placeholder="Optional" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={recOrRef} onChange={(e) => setRecOrRef(e.target.value)} />
                </div>
              </div>
            </div>
            <button
              type="button"
              disabled={receiptMutation.isPending || !recAmount || !recCounterparty.trim() || !recDesc.trim()}
              onClick={() => receiptMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {receiptMutation.isPending ? 'Posting Receipt...' : 'Post Cash Receipt'}
            </button>
          </div>
        ) : null}

        {tab === 'disbursement' ? (
          <div className="mt-4 space-y-3">
            <p className="text-xs text-[#596375]">
              Record office operating expenses or vendor disbursements. Disbursements at or above the Approval Matrix threshold require Branch Head / Bookkeeper authority.
            </p>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
              <div>
                <label htmlFor="tr-disb-acct" className="block text-xs font-semibold">Disbursing Account</label>
                <select id="tr-disb-acct" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={effectiveDisbAcct} onChange={(e) => setDisbAccountId(e.target.value)}>
                  {accounts.map((a) => <option key={a.id} value={a.id}>{a.accountName} ({formatPhp(a.currentBalance)})</option>)}
                </select>
              </div>
              <div>
                <label htmlFor="tr-disb-role" className="block text-xs font-semibold">Expense / Debit GL Account (All Non-Control Accounts)</label>
                <select id="tr-disb-role" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={effectiveDisbCounterId} onChange={(e) => setDisbCounterAccountId(e.target.value)}>
                  {disbursementCoaOptions.map((c) => <option key={c.id} value={c.id}>{c.accountCode} — {c.accountTitle} ({c.accountType})</option>)}
                </select>
              </div>
              <div>
                <label htmlFor="tr-disb-amt" className="block text-xs font-semibold">Amount (PHP) *</label>
                <input id="tr-disb-amt" type="number" step="0.01" min="0.01" placeholder="0.00" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={disbAmount} onChange={(e) => { setDisbAmount(e.target.value); setDisbIdemKey(createIdempotencyKey()); setDisbReqIdemKey(createIdempotencyKey()); }} />
              </div>
              <div>
                <label htmlFor="tr-disb-payee" className="block text-xs font-semibold">Payee Name *</label>
                <input id="tr-disb-payee" placeholder="Supplier or payee full name" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={disbPayee} onChange={(e) => setDisbPayee(e.target.value)} />
              </div>
              <div>
                <label htmlFor="tr-disb-desc" className="block text-xs font-semibold">Particulars / Description *</label>
                <input id="tr-disb-desc" placeholder="e.g. Monthly office electricity bill" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={disbDesc} onChange={(e) => setDisbDesc(e.target.value)} />
              </div>
              <div className="grid grid-cols-2 gap-2">
                <div>
                  <label htmlFor="tr-disb-date" className="block text-xs font-semibold">Date</label>
                  <input id="tr-disb-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={disbDate} onChange={(e) => setDisbDate(e.target.value)} />
                </div>
                <div>
                  <label htmlFor="tr-disb-cv" className="block text-xs font-semibold">CV No.</label>
                  <input id="tr-disb-cv" placeholder="Optional" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={disbCvRef} onChange={(e) => setDisbCvRef(e.target.value)} />
                </div>
              </div>
            </div>
            <div className="flex flex-wrap gap-2">
              <button
                type="button"
                disabled={disbursementMutation.isPending || !disbAmount || !disbPayee.trim() || !disbDesc.trim()}
                onClick={() => disbursementMutation.mutate()}
                className="rounded bg-rose-700 px-5 py-2 text-xs font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
              >
                {disbursementMutation.isPending ? 'Posting Disbursement...' : 'Post Cash Disbursement'}
              </button>
              <button
                type="button"
                disabled={submitDisbRequestMutation.isPending || !disbAmount || !disbPayee.trim() || !disbDesc.trim()}
                onClick={() => submitDisbRequestMutation.mutate()}
                className="rounded border border-amber-700 px-4 py-2 text-xs font-semibold text-amber-800 hover:bg-amber-50 disabled:opacity-50"
              >
                {submitDisbRequestMutation.isPending ? 'Submitting...' : 'Submit for Branch Head Approval'}
              </button>
            </div>
          </div>
        ) : null}

        {tab === 'transfer' ? (
          <div className="mt-4 space-y-3">
            <p className="text-xs text-[#596375]">
              Move funds symmetrically between Cash on Hand, Petty Cash, and Bank Depository accounts with a single balanced GL entry.
            </p>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-5">
              <div>
                <label htmlFor="tr-from" className="block text-xs font-semibold">From Account</label>
                <select id="tr-from" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={effectiveFromAcct} onChange={(e) => { setFromAcctId(e.target.value); setTransferIdemKey(createIdempotencyKey()); }}>
                  {accounts.map((a) => <option key={a.id} value={a.id}>{a.accountName} ({formatPhp(a.currentBalance)})</option>)}
                </select>
              </div>
              <div>
                <label htmlFor="tr-to" className="block text-xs font-semibold">To Account</label>
                <select id="tr-to" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={effectiveToAcct} onChange={(e) => { setToAcctId(e.target.value); setTransferIdemKey(createIdempotencyKey()); }}>
                  {accounts.map((a) => <option key={a.id} value={a.id}>{a.accountName}</option>)}
                </select>
              </div>
              <div>
                <label htmlFor="tr-amt" className="block text-xs font-semibold">Amount (PHP) *</label>
                <input id="tr-amt" type="number" step="0.01" min="0.01" placeholder="0.00" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono text-sm" value={transferAmount} onChange={(e) => { setTransferAmount(e.target.value); setTransferIdemKey(createIdempotencyKey()); }} />
              </div>
              <div>
                <label htmlFor="tr-slip" className="block text-xs font-semibold">Deposit / Transfer Slip Ref</label>
                <input id="tr-slip" placeholder="e.g. DEP-2026-014" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={transferSlipRef} onChange={(e) => setTransferSlipRef(e.target.value)} />
              </div>
              <div>
                <label htmlFor="tr-date" className="block text-xs font-semibold">Date</label>
                <input id="tr-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={transferDate} onChange={(e) => setTransferDate(e.target.value)} />
              </div>
            </div>
            <input placeholder="Transfer remarks (e.g. Daily cash deposit to cooperative depository bank)" className="w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-xs" value={transferRemarks} onChange={(e) => setTransferRemarks(e.target.value)} />
            <button
              type="button"
              disabled={transferMutation.isPending || !transferAmount || effectiveFromAcct === effectiveToAcct}
              onClick={() => transferMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {transferMutation.isPending ? 'Posting Transfer...' : 'Post Inter-Account Transfer'}
            </button>
          </div>
        ) : null}
        {tab === 'cash-count' ? (
          <div className="mt-4 space-y-4">
            <p className="text-xs text-[#596375]">
              Record end-of-day physical bill &amp; coin count against the live system book balance for Bookkeeper / Branch Head verification.
            </p>
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-4">
              <div>
                <label className="block text-xs font-semibold">Cash Account</label>
                <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={effectiveCcAcct} onChange={(e) => setCcAccountId(e.target.value)}>
                  {accounts.filter((a) => a.accountKind === 'CASH').map((a) => (
                    <option key={a.id} value={a.id}>{a.accountName} (Book: {formatPhp(a.currentBalance)})</option>
                  ))}
                </select>
              </div>
              <div>
                <label className="block text-xs font-semibold">Business Date</label>
                <input type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={ccDate} onChange={(e) => setCcDate(e.target.value)} />
              </div>
              <div>
                <label className="block text-xs font-semibold">Physical Counted (PHP) *</label>
                <input type="number" step="0.01" min="0" placeholder="0.00" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono text-sm" value={ccPhysical} onChange={(e) => setCcPhysical(e.target.value)} />
              </div>
              <div>
                <label className="block text-xs font-semibold">Remarks</label>
                <input placeholder="e.g. Vault & drawer verified" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={ccRemarks} onChange={(e) => setCcRemarks(e.target.value)} />
              </div>
            </div>
            <button
              type="button"
              disabled={recordCashCountMutation.isPending || ccPhysical === ''}
              onClick={() => recordCashCountMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {recordCashCountMutation.isPending ? 'Saving...' : 'Submit Daily Cash Count'}
            </button>

            {(cashCountsQuery.data ?? []).length > 0 ? (
              <div className="overflow-x-auto">
                <table className="w-full text-left text-xs tabular-nums">
                  <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                    <tr>
                      <th className="px-3 py-2">Date</th>
                      <th className="px-3 py-2 text-right">Book Balance</th>
                      <th className="px-3 py-2 text-right">Physical Count</th>
                      <th className="px-3 py-2 text-right">Variance</th>
                      <th className="px-3 py-2">Status</th>
                      <th className="px-3 py-2 text-right">Action</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-[#E2E5E9]">
                    {(cashCountsQuery.data ?? []).map((cc) => (
                      <tr key={cc.id}>
                        <td className="px-3 py-2 font-mono">{cc.businessDate}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatPhp(cc.systemBookBalance)}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatPhp(cc.physicalCountedAmount)}</td>
                        <td className={`px-3 py-2 text-right font-mono font-bold ${cc.varianceAmount === 0 ? 'text-emerald-700' : 'text-rose-700'}`}>{formatPhp(cc.varianceAmount)}</td>
                        <td className="px-3 py-2"><StatusBadge status={cc.status} /></td>
                        <td className="px-3 py-2 text-right">
                          {cc.status === 'SUBMITTED' ? (
                            canVerifyCashCount ? (
                              <button type="button" disabled={verifyCashCountMutation.isPending} onClick={() => verifyCashCountMutation.mutate(cc.id)} className="rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50">
                                Verify Count
                              </button>
                            ) : <span className="text-[#596375]">Awaiting Verification</span>
                          ) : <span className="text-[#596375]">Verified</span>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ) : null}
          </div>
        ) : null}

        {tab === 'bank-recon' && canViewBankRecon ? (
          <div className="mt-4 space-y-4">
            <p className="text-xs text-[#596375]">
              Reconcile depository bank statements against posted General Ledger book balance (Adjusted Bank = Statement + Deposits in Transit − Outstanding Checks).
            </p>
            {canPrepareBankRecon ? (
              <>
                <div className="grid grid-cols-1 gap-3 sm:grid-cols-3 lg:grid-cols-6">
                  <div className="lg:col-span-2">
                    <label className="block text-xs font-semibold">Bank Account</label>
                    <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={effectiveBrAcct} onChange={(e) => setBrAccountId(e.target.value)}>
                      {accounts.filter((a) => a.accountKind === 'BANK').map((a) => (
                        <option key={a.id} value={a.id}>{a.accountName} (Book: {formatPhp(a.currentBalance)})</option>
                      ))}
                    </select>
                  </div>
                  <div>
                    <label className="block text-xs font-semibold">Statement Date</label>
                    <input type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={brStmtDate} onChange={(e) => setBrStmtDate(e.target.value)} />
                  </div>
                  <div>
                    <label className="block text-xs font-semibold">Bank Statement Bal *</label>
                    <input type="number" step="0.01" placeholder="0.00" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={brStmtBal} onChange={(e) => setBrStmtBal(e.target.value)} />
                  </div>
                  <div>
                    <label className="block text-xs font-semibold">Deposits in Transit</label>
                    <input type="number" step="0.01" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={brDit} onChange={(e) => setBrDit(e.target.value)} />
                  </div>
                  <div>
                    <label className="block text-xs font-semibold">Outstanding Checks</label>
                    <input type="number" step="0.01" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={brOc} onChange={(e) => setBrOc(e.target.value)} />
                  </div>
                </div>
                <input placeholder="Reconciliation notes (e.g. Month-end bank statement matched)" className="w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-xs" value={brNotes} onChange={(e) => setBrNotes(e.target.value)} />
                <button
                  type="button"
                  disabled={createBankReconMutation.isPending || brStmtBal === ''}
                  onClick={() => createBankReconMutation.mutate()}
                  className="rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                >
                  {createBankReconMutation.isPending ? 'Saving...' : 'Prepare Bank Reconciliation'}
                </button>
              </>
            ) : null}

            {(bankReconsQuery.data ?? []).length > 0 ? (
              <div className="overflow-x-auto">
                <table className="w-full text-left text-xs tabular-nums">
                  <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                    <tr>
                      <th className="px-3 py-2">Stmt Date</th>
                      <th className="px-3 py-2 text-right">Bank Bal</th>
                      <th className="px-3 py-2 text-right">Adjusted Bank</th>
                      <th className="px-3 py-2 text-right">GL Book Bal</th>
                      <th className="px-3 py-2 text-right">Variance</th>
                      <th className="px-3 py-2">Status</th>
                      <th className="px-3 py-2 text-right">Action</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-[#E2E5E9]">
                    {(bankReconsQuery.data ?? []).map((br) => (
                      <tr key={br.id}>
                        <td className="px-3 py-2 font-mono">{br.statementDate}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatPhp(br.bankStatementBalance)}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatPhp(br.adjustedBankBalance)}</td>
                        <td className="px-3 py-2 text-right font-mono">{formatPhp(br.glBookBalance)}</td>
                        <td className={`px-3 py-2 text-right font-mono font-bold ${br.varianceAmount === 0 ? 'text-emerald-700' : 'text-rose-700'}`}>{formatPhp(br.varianceAmount)}</td>
                        <td className="px-3 py-2"><StatusBadge status={br.status} /></td>
                        <td className="px-3 py-2 text-right">
                          {br.status === 'DRAFT' ? (
                            canApproveBankRecon ? (
                              <button type="button" disabled={approveBankReconMutation.isPending} onClick={() => approveBankReconMutation.mutate(br.id)} className="rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50">
                                Approve
                              </button>
                            ) : <span className="text-[#596375]">Awaiting Approval</span>
                          ) : <span className="text-[#596375]">Approved</span>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ) : null}
          </div>
        ) : null}
      </section>

      {/* High-Value Disbursement Pending Approval Queue */}
      {(disbRequestsQuery.data ?? []).length > 0 ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex items-center gap-2">
            <CheckSquare className="h-4 w-4 text-amber-700" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">High-Value Disbursement Approval Queue</h3>
          </div>
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs tabular-nums">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Date</th>
                  <th className="px-3 py-2">Payee</th>
                  <th className="px-3 py-2">Description</th>
                  <th className="px-3 py-2 text-right">Amount</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(disbRequestsQuery.data ?? []).map((dr) => (
                  <tr key={dr.id}>
                    <td className="px-3 py-2 font-mono">{dr.businessDate}</td>
                    <td className="px-3 py-2 font-semibold">{dr.payeeName}</td>
                    <td className="px-3 py-2 text-[#596375]">{dr.description}</td>
                    <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(dr.amount)}</td>
                    <td className="px-3 py-2"><StatusBadge status={dr.status} /></td>
                    <td className="px-3 py-2 text-right">
                      {dr.status === 'PENDING_APPROVAL' ? (
                        (canApproveHighValue || canRejectHighValue) ? (
                          <div className="inline-flex gap-1.5">
                            {canApproveHighValue ? (
                              <button type="button" disabled={approveDisbRequestMutation.isPending} onClick={() => approveDisbRequestMutation.mutate(dr.id)} className="rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50">
                                Approve &amp; Disburse
                              </button>
                            ) : null}
                            {canRejectHighValue ? (
                              <button type="button" disabled={rejectDisbRequestMutation.isPending} onClick={() => { setRejectDisbTarget(dr); setRejectDisbReason(''); }} className="rounded border border-rose-300 px-2 py-1 text-[11px] font-semibold text-rose-700 hover:bg-rose-50 disabled:opacity-50">
                                Reject
                              </button>
                            ) : null}
                          </div>
                        ) : <span className="text-[#596375]">Awaiting Branch Head</span>
                      ) : <span className="text-[#596375]">{dr.status === 'REJECTED' ? 'Rejected' : 'Posted'}</span>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      ) : null}

      {/* Recent Cash Transactions Register with 1-Click Official PDF Printing */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-bold text-[#1E3A5F]">Recent Cash &amp; Bank Transactions Register</h3>
          <span className="text-xs text-[#596375]">Latest {(transactionsQuery.data ?? []).length} movements · DB-bound PDF printing</span>
        </div>

        {(transactionsQuery.data ?? []).length === 0 ? (
          <div className="mt-3">
            <EmptyState
              title="No treasury transactions recorded yet"
              description="Receipts, disbursements, loan releases, capital deposits, and bank transfers will appear here with instant PDF printing."
            />
          </div>
        ) : (
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs tabular-nums">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Date</th>
                  <th className="px-3 py-2">Ref No.</th>
                  <th className="px-3 py-2">Account</th>
                  <th className="px-3 py-2">Type</th>
                  <th className="px-3 py-2">Counterparty</th>
                  <th className="px-3 py-2">OR / CV</th>
                  <th className="px-3 py-2 text-right">Amount</th>
                  <th className="px-3 py-2 text-right">Official PDF</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(transactionsQuery.data ?? []).map((tx) => (
                  <tr key={tx.id}>
                    <td className="px-3 py-2 font-mono whitespace-nowrap">{tx.businessDate}</td>
                    <td className="px-3 py-2 font-mono font-semibold text-[#1E3A5F] whitespace-nowrap">{tx.referenceNo}</td>
                    <td className="px-3 py-2">{tx.accountName}</td>
                    <td className="px-3 py-2"><StatusBadge status={tx.direction} /></td>
                    <td className="px-3 py-2">
                      <span className="font-medium">{tx.counterpartyName}</span>
                      <span className="ml-1.5 text-[11px] text-[#596375]">({tx.sourceModule})</span>
                    </td>
                    <td className="px-3 py-2 font-mono text-[#596375]">{tx.orCvRef ?? '—'}</td>
                    <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(tx.amount)}</td>
                    <td className="px-3 py-2 text-right whitespace-nowrap">
                      <div className="inline-flex items-center gap-1.5">
                        {tx.direction === 'RECEIPT' ? (
                          <button
                            type="button"
                            disabled={printingTxId === tx.id}
                            onClick={() => handlePrintPdf(tx, 'slip')}
                            className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#1E3A5F] hover:text-white disabled:opacity-50"
                          >
                            <Printer className="h-3 w-3" />
                            Slip PDF
                          </button>
                        ) : tx.direction === 'DISBURSEMENT' ? (
                          <button
                            type="button"
                            disabled={printingTxId === tx.id}
                            onClick={() => handlePrintPdf(tx, 'voucher')}
                            className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#1E3A5F] hover:text-white disabled:opacity-50"
                          >
                            <Printer className="h-3 w-3" />
                            Voucher PDF
                          </button>
                        ) : null}
                        {tx.sourceModule === 'Treasury' && tx.direction !== 'OPENING' ? (
                          (reversalsQuery.data ?? []).some((r) => r.transactionId === tx.id && r.status === 'PENDING_APPROVAL') ? (
                            canApproveReversal ? (
                              <button
                                type="button"
                                disabled={approveReverseTxMutation.isPending}
                                onClick={() => approveReverseTxMutation.mutate(tx.id)}
                                className="rounded bg-rose-700 px-2 py-1 text-[11px] font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
                              >
                                Approve Reversal
                              </button>
                            ) : (
                              <span className="text-[#596375]">Reversal Pending</span>
                            )
                          ) : (
                            <button
                              type="button"
                              onClick={() => {
                                setReverseTxTarget(tx);
                                setReverseTxReason('');
                              }}
                              className="inline-flex items-center gap-1 rounded border border-rose-700 px-2 py-1 text-[11px] font-semibold text-rose-800 hover:bg-rose-50"
                            >
                              <RotateCcw className="h-3 w-3" /> Reverse
                            </button>
                          )
                        ) : null}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <ModalDialog open={showAddAccount} title="Add Custom Cash / Bank Account" subtitle="Bind a new Treasury Cash or Bank account 1:1 to an active Asset GL account." onClose={() => setShowAddAccount(false)}>
        <div className="space-y-3 text-xs">
          <div className="grid grid-cols-2 gap-2.5">
            <div><label className="block font-semibold">Account Code *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" placeholder="e.g. BANK_LANDBANK" value={newAcctCode} onChange={(e) => setNewAcctCode(e.target.value)} /></div>
            <div><label className="block font-semibold">Kind</label><select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={newAcctKind} onChange={(e) => setNewAcctKind(e.target.value as 'CASH' | 'BANK')}><option value="BANK">Bank Account</option><option value="CASH">Cash Account</option></select></div>
          </div>
          <div><label className="block font-semibold">Account Name *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" placeholder="e.g. LandBank Tagbilaran Checking" value={newAcctName} onChange={(e) => setNewAcctName(e.target.value)} /></div>
          <div><label className="block font-semibold">Bank Name (optional)</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" placeholder="e.g. Land Bank of the Philippines" value={newBankName} onChange={(e) => setNewBankName(e.target.value)} /></div>
          <div>
            <label className="block font-semibold">Linked Asset GL Account *</label>
            <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={newAcctGlId} onChange={(e) => setNewAcctGlId(e.target.value)}>
              <option value="">Select Asset GL account...</option>
              {assetCoaOptions.map((c) => <option key={c.id} value={c.id}>{c.accountCode} — {c.accountTitle}</option>)}
            </select>
          </div>
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setShowAddAccount(false)} className="rounded border border-[#C9CFD7] px-3 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button type="button" disabled={createAccountMutation.isPending || !newAcctCode.trim() || !newAcctName.trim() || !newAcctGlId} onClick={() => createAccountMutation.mutate()} className="rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white disabled:opacity-50">Create Account</button>
          </div>
        </div>
      </ModalDialog>

      <ModalDialog open={Boolean(rejectDisbTarget)} title="Reject Disbursement Request" subtitle={rejectDisbTarget ? `${rejectDisbTarget.payeeName} — ${formatPhp(rejectDisbTarget.amount)}` : undefined} onClose={() => setRejectDisbTarget(null)}>
        <div className="space-y-3 text-xs">
          <div><label className="block font-semibold">Rejection Reason *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={rejectDisbReason} onChange={(e) => setRejectDisbReason(e.target.value)} placeholder="State reason for rejecting this disbursement..." /></div>
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setRejectDisbTarget(null)} className="rounded border border-[#C9CFD7] px-3 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button type="button" disabled={rejectDisbRequestMutation.isPending || !rejectDisbReason.trim()} onClick={() => rejectDisbRequestMutation.mutate()} className="rounded bg-rose-700 px-4 py-1.5 font-semibold text-white disabled:opacity-50">Confirm Reject</button>
          </div>
        </div>
      </ModalDialog>

      <ModalDialog open={Boolean(reverseTxTarget)} title={reverseTxTarget ? `Reverse Treasury Transaction — ${reverseTxTarget.referenceNo}` : 'Reverse Transaction'} subtitle="Reverses standalone Treasury receipt/disbursement/transfer atomically with GL and permanently voids physical serial." onClose={() => setReverseTxTarget(null)}>
        <div className="space-y-3 text-xs">
          <div><label className="block font-semibold">Documented Reversal Reason (min 4 chars) *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={reverseTxReason} onChange={(e) => setReverseTxReason(e.target.value)} placeholder="e.g. Incorrect expense amount; re-issued under new CV" /></div>
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setReverseTxTarget(null)} className="rounded border border-[#C9CFD7] px-3 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button type="button" disabled={requestReverseTxMutation.isPending || reverseTxReason.trim().length < 4} onClick={() => requestReverseTxMutation.mutate()} className="rounded bg-rose-700 px-4 py-1.5 font-semibold text-white disabled:opacity-50">Submit Reversal Request</button>
          </div>
        </div>
      </ModalDialog>
    </div>
  );
}
