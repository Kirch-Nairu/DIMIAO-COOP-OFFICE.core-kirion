import { useCallback, useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Calculator, CheckCircle2, RotateCcw, SlidersHorizontal, XCircle } from 'lucide-react';
import { apiRequest, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';
import { formatLoanProduct, hasRole, ROLES } from '../../shared/coopLabels';

interface PolicyVersion {
  id: string;
  policyDomain: string;
  policyKey: string;
  tier: string;
  versionNo: number;
  effectiveFrom: string;
  status: string;
  boardResolutionRef: string | null;
  smallBranchOverrideUsed: boolean;
  payloadJson: string;
  createdAtUtc: string;
}

interface DryRunPreview {
  isValid: boolean;
  errors: string[];
  samplePrincipal: number;
  sampleServiceCharge: number;
  sampleSavingsRetention: number;
  sampleCbuRetention: number;
  sampleNetProceeds: number;
  sampleMonthlyAmortization: number;
  totalDebits: number;
  totalCredits: number;
  journalPreview: Array<{ accountLabel: string; debit: number; credit: number }>;
}

type EditorTab = 'REGULAR_LOAN' | 'DIMINISHING_LOAN' | 'APPROVAL_MATRIX' | 'MIGS_RULE' | 'OPERATING_TOGGLES';

export function PolicyDashboardPage({ onboardingState, userRole }: { onboardingState?: string; userRole?: string }) {
  const qc = useQueryClient();
  const isLive = onboardingState === 'LIVE_OPERATIONS';
  const canEditPolicies = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]);
  const canApprovePolicies = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin]);

  const [tab, setTab] = useState<EditorTab>('REGULAR_LOAN');
  const [boardResolutionRef, setBoardResolutionRef] = useState('');
  const [effectiveFrom, setEffectiveFrom] = useState(getManilaBusinessDate());

  // Human percentage inputs for Loan Products (hydrated from active policy JSON!)
  const [ratePct, setRatePct] = useState('2.0');
  const [termMonths, setTermMonths] = useState('6');
  const [serviceChargePct, setServiceChargePct] = useState('3.0');
  const [savingsRetPct, setSavingsRetPct] = useState('0.5');
  const [cbuRetPct, setCbuRetPct] = useState('0.0');
  const [penaltyPct, setPenaltyPct] = useState('1.0');
  const [maturityPenaltyPct, setMaturityPenaltyPct] = useState('3.0');
  const [restructureTermMonths, setRestructureTermMonths] = useState('3');
  const [maxRestructures, setMaxRestructures] = useState('2');
  const [gracePeriodDays, setGracePeriodDays] = useState('0');
  const [maturityPenaltyBase, setMaturityPenaltyBase] = useState('PER_OVERDUE_INSTALLMENT');
  const [maturityPenaltyFrequency, setMaturityPenaltyFrequency] = useState('MONTHLY');
  const [earlyPayoffMode, setEarlyPayoffMode] = useState('FULL_SCHEDULED_INTEREST');
  const [maxConcurrentActiveLoans, setMaxConcurrentActiveLoans] = useState('1');
  const [maxLoanToCbuMultiple, setMaxLoanToCbuMultiple] = useState('0');
  const [underwritingGateMode, setUnderwritingGateMode] = useState('WARN');
  const [savingsRetentionHoldMode, setSavingsRetentionHoldMode] = useState('WITHDRAWABLE_ANYTIME');
  const [allowCashFirstOnly, setAllowCashFirstOnly] = useState(false);
  const [allowDualWaiver, setAllowDualWaiver] = useState(true);
  const [allowCapitalize, setAllowCapitalize] = useState(true);

  // Approval Matrix inputs
  const [highValDisb, setHighValDisb] = useState('25000');
  const [highValLoan, setHighValLoan] = useState('50000');
  const [requireWithdrawalDual, setRequireWithdrawalDual] = useState(true);

  // MIGS Rule inputs
  const [minPaidUpCbu, setMinPaidUpCbu] = useState('1200');
  const [maxPastDueDays, setMaxPastDueDays] = useState('30');
  const [minSeminars, setMinSeminars] = useState('1');
  const [requireActiveMembership, setRequireActiveMembership] = useState(true);
  const [regularMembersOnly, setRegularMembersOnly] = useState(false);
  const [requireGaAttendance, setRequireGaAttendance] = useState(false);

  // Operating Toggles inputs
  const [stageAsDraft, setStageAsDraft] = useState(false);
  const [includeLoanInterest, setIncludeLoanInterest] = useState(true);
  const [manualPenaltyReview, setManualPenaltyReview] = useState(true);
  const [maxMemberTradeArLimit, setMaxMemberTradeArLimit] = useState('0');

  // Rollback & Reject modals
  const [rollbackTarget, setRollbackTarget] = useState<PolicyVersion | null>(null);
  const [rollbackBrRef, setRollbackBrRef] = useState('');
  const [rollbackEffDate, setRollbackEffDate] = useState(getManilaBusinessDate());
  const [rejectTarget, setRejectTarget] = useState<PolicyVersion | null>(null);
  const [rejectReason, setRejectReason] = useState('');

  const [preview, setPreview] = useState<DryRunPreview | null>(null);
  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const policiesQuery = useQuery({
    queryKey: ['policies-list'],
    queryFn: () => apiRequest<PolicyVersion[]>('/api/v1/policies'),
  });

  const hydrateFromActivePolicies = useCallback((targetTab: EditorTab, list: PolicyVersion[] | undefined) => {
    if (!list || list.length === 0) return;

    const findActive = (domain: string, key: string) =>
      list.find((p) => p.policyDomain === domain && p.policyKey === key && p.status === 'ACTIVE');

    if (targetTab === 'REGULAR_LOAN' || targetTab === 'DIMINISHING_LOAN') {
      const active = findActive('LOAN_PRODUCT', targetTab);
      if (!active) return;
      try {
        const j = JSON.parse(active.payloadJson) as Record<string, unknown>;
        setRatePct(String(Number(((Number(j.monthlyInterestRate) || 0) * 100).toFixed(3))));
        setTermMonths(String(j.standardTermMonths ?? (targetTab === 'DIMINISHING_LOAN' ? 12 : 6)));
        setServiceChargePct(String(Number(((Number(j.serviceChargeRate) || 0) * 100).toFixed(3))));
        setSavingsRetPct(String(Number(((Number(j.savingsRetentionRate) || 0) * 100).toFixed(3))));
        setCbuRetPct(String(Number(((Number(j.cbuRetentionRate) || 0) * 100).toFixed(3))));
        setPenaltyPct(String(Number(((Number(j.monthlyPenaltyRate) || 0) * 100).toFixed(3))));
        setMaturityPenaltyPct(String(Number(((Number(j.maturityDefaultPenaltyRate) || 0) * 100).toFixed(3))));
        setRestructureTermMonths(String(j.restructureTermMonths ?? (targetTab === 'DIMINISHING_LOAN' ? 6 : 3)));
        setMaxRestructures(String(j.maxRestructures ?? 2));
        setGracePeriodDays(String(j.gracePeriodDays ?? 0));
        setMaturityPenaltyBase(String(j.maturityPenaltyBase ?? 'PER_OVERDUE_INSTALLMENT'));
        setMaturityPenaltyFrequency(String(j.maturityPenaltyFrequency ?? 'MONTHLY'));
        setEarlyPayoffMode(String(j.earlyPayoffMode ?? 'FULL_SCHEDULED_INTEREST'));
        setMaxConcurrentActiveLoans(String(j.maxConcurrentActiveLoans ?? 1));
        setMaxLoanToCbuMultiple(String(j.maxLoanToCbuMultiple ?? 0));
        setUnderwritingGateMode(String(j.underwritingGateMode ?? 'WARN'));
        setSavingsRetentionHoldMode(String(j.savingsRetentionHoldMode ?? 'WITHDRAWABLE_ANYTIME'));
        const modes = Array.isArray(j.allowedRestructureArrearsModes) ? (j.allowedRestructureArrearsModes as string[]) : ['DUAL_WAIVER', 'CAPITALIZE'];
        setAllowCashFirstOnly(modes.includes('CASH_FIRST_ONLY'));
        setAllowDualWaiver(modes.includes('DUAL_WAIVER'));
        setAllowCapitalize(modes.includes('CAPITALIZE'));
      } catch {
        // leave existing values if JSON cannot be parsed
      }
      return;
    }

    if (targetTab === 'APPROVAL_MATRIX') {
      const active = findActive('APPROVAL_MATRIX', 'DEFAULT');
      if (!active) return;
      try {
        const j = JSON.parse(active.payloadJson) as Record<string, unknown>;
        setHighValDisb(String(j.highValueDisbursementThreshold ?? 25000));
        setHighValLoan(String(j.highValueLoanThreshold ?? 50000));
        setRequireWithdrawalDual(Boolean(j.requireMakerCheckerOnWithdrawals ?? true));
      } catch {
        // ignore
      }
      return;
    }

    if (targetTab === 'MIGS_RULE') {
      const active = findActive('MIGS_RULE', 'DEFAULT');
      if (!active) return;
      try {
        const j = JSON.parse(active.payloadJson) as Record<string, unknown>;
        setMinPaidUpCbu(String(j.minimumPaidUpCbu ?? 1200));
        setMaxPastDueDays(String(j.maxAllowedPastDueDays ?? 30));
        setMinSeminars(String(j.minimumSeminarsPerYear ?? 1));
        setRequireActiveMembership(Boolean(j.requireActiveMembership ?? true));
        setRegularMembersOnly(Boolean(j.regularMembersOnly ?? false));
        setRequireGaAttendance(Boolean(j.requireGeneralAssemblyAttendance ?? false));
      } catch {
        // ignore
      }
      return;
    }

    const active = findActive('OPERATING_TOGGLES', 'DEFAULT');
    if (!active) return;
    try {
      const j = JSON.parse(active.payloadJson) as Record<string, unknown>;
      setStageAsDraft(Boolean(j.stageOperationalJournalsAsDraft ?? false));
      setIncludeLoanInterest(Boolean(j.includeLoanInterestInPatronage ?? true));
      setManualPenaltyReview(Boolean(j.requireManualPenaltyReview ?? true));
      setMaxMemberTradeArLimit(String(j.maxMemberTradeArLimit ?? 0));
    } catch {
      // ignore
    }
  }, []);

  useEffect(() => {
    hydrateFromActivePolicies(tab, policiesQuery.data);
  }, [tab, policiesQuery.data, hydrateFromActivePolicies]);

  const switchTab = (next: EditorTab) => {
    setTab(next);
    setPreview(null);
    hydrateFromActivePolicies(next, policiesQuery.data);
  };

  const buildActivePayload = (): { policyDomain: string; policyKey: string; payload: unknown } => {
    if (tab === 'REGULAR_LOAN' || tab === 'DIMINISHING_LOAN') {
      const isDim = tab === 'DIMINISHING_LOAN';
      const modes: string[] = [];
      if (allowCashFirstOnly) modes.push('CASH_FIRST_ONLY');
      if (allowDualWaiver) modes.push('DUAL_WAIVER');
      if (allowCapitalize) modes.push('CAPITALIZE');
      return {
        policyDomain: 'LOAN_PRODUCT',
        policyKey: tab,
        payload: {
          productCode: tab,
          productName: isDim ? 'Diminishing Balance Member Loan' : 'Regular Member Loan',
          interestMethod: isDim ? 'DIMINISHING_BALANCE' : 'FLAT_ADD_ON',
          monthlyInterestRate: (Number(ratePct) || 0) / 100,
          standardTermMonths: Number(termMonths) || 6,
          serviceChargeRate: (Number(serviceChargePct) || 0) / 100,
          savingsRetentionRate: (Number(savingsRetPct) || 0) / 100,
          cbuRetentionRate: (Number(cbuRetPct) || 0) / 100,
          monthlyPenaltyRate: (Number(penaltyPct) || 0) / 100,
          maturityDefaultPenaltyRate: (Number(maturityPenaltyPct) || 0) / 100,
          restructureMonthlyInterestRate: (Number(ratePct) || 0) / 100,
          restructureTermMonths: Number(restructureTermMonths) || (isDim ? 6 : 3),
          maxRestructures: Number(maxRestructures) || 0,
          paymentAllocationOrder: ['Penalty', 'Interest', 'Principal', 'Other'],
          gracePeriodDays: Number(gracePeriodDays) || 0,
          maturityPenaltyBase,
          maturityPenaltyFrequency,
          earlyPayoffMode,
          maxConcurrentActiveLoans: Number(maxConcurrentActiveLoans) || 0,
          maxLoanToCbuMultiple: Number(maxLoanToCbuMultiple) || 0,
          underwritingGateMode,
          savingsRetentionHoldMode,
          allowedRestructureArrearsModes: modes.length > 0 ? modes : ['CASH_FIRST_ONLY'],
        },
      };
    }

    if (tab === 'APPROVAL_MATRIX') {
      return {
        policyDomain: 'APPROVAL_MATRIX',
        policyKey: 'DEFAULT',
        payload: {
          highValueDisbursementThreshold: Number(highValDisb) || 0,
          highValueLoanThreshold: Number(highValLoan) || 0,
          requireMakerCheckerOnWithdrawals: requireWithdrawalDual,
        },
      };
    }

    if (tab === 'MIGS_RULE') {
      return {
        policyDomain: 'MIGS_RULE',
        policyKey: 'DEFAULT',
        payload: {
          minimumPaidUpCbu: Number(minPaidUpCbu) || 0,
          maxAllowedPastDueDays: Number(maxPastDueDays) || 0,
          minimumSeminarsPerYear: Number(minSeminars) || 0,
          requireActiveMembership,
          regularMembersOnly,
          requireGeneralAssemblyAttendance: requireGaAttendance,
        },
      };
    }

    return {
      policyDomain: 'OPERATING_TOGGLES',
      policyKey: 'DEFAULT',
      payload: {
        stageOperationalJournalsAsDraft: stageAsDraft,
        includeLoanInterestInPatronage: includeLoanInterest,
        requireManualPenaltyReview: manualPenaltyReview,
        maxMemberTradeArLimit: Number(maxMemberTradeArLimit) || 0,
      },
    };
  };

  const seedBaseline = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/policies/seed-baseline', {
        method: 'POST',
        body: JSON.stringify({ boardResolutionRef: boardResolutionRef.trim() || 'BR-2026-INIT' }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['policies-list'] });
      setNotice({ tone: 'success', text: 'Cooperative baseline policies seeded cleanly.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const simulateMutation = useMutation({
    mutationFn: () => {
      const { policyDomain, payload } = buildActivePayload();
      return apiRequest<DryRunPreview>('/api/v1/policies/simulate', {
        method: 'POST',
        body: JSON.stringify({ policyDomain, payload }),
      });
    },
    onSuccess: (res) => {
      setPreview(res);
      setNotice({ tone: 'info', text: 'Dry-run simulation passed with balanced GL preview.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const submitPolicyMutation = useMutation({
    mutationFn: () => {
      if (!boardResolutionRef.trim()) {
        return Promise.reject(new Error('Board Resolution Reference is mandatory for Tier 2 financial policies.'));
      }
      const { policyDomain, policyKey, payload } = buildActivePayload();
      return apiRequest('/api/v1/policies', {
        method: 'POST',
        body: JSON.stringify({
          policyDomain,
          policyKey,
          effectiveFrom,
          boardResolutionRef: boardResolutionRef.trim(),
          payload,
        }),
      });
    },
    onSuccess: () => {
      setBoardResolutionRef('');
      qc.invalidateQueries({ queryKey: ['policies-list'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Policy version submitted for dual-control 2nd sign-off.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveMutation = useMutation({
    mutationFn: (id: string) => apiRequest(`/api/v1/policies/${id}/approve`, { method: 'POST' }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['policies-list'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Policy version approved and activated prospectively (zero retroactive changes to existing loans).' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const rejectMutation = useMutation({
    mutationFn: () => {
      if (!rejectTarget) return Promise.reject(new Error('No policy selected.'));
      return apiRequest(`/api/v1/policies/${rejectTarget.id}/reject`, {
        method: 'POST',
        body: JSON.stringify({ reason: rejectReason.trim() || 'Rejected by reviewing officer' }),
      });
    },
    onSuccess: () => {
      setRejectTarget(null);
      setRejectReason('');
      qc.invalidateQueries({ queryKey: ['policies-list'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'info', text: 'Pending policy draft rejected and archived.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const rollbackMutation = useMutation({
    mutationFn: () => {
      if (!rollbackTarget || !rollbackBrRef.trim()) {
        return Promise.reject(new Error('Board Resolution Reference is required for policy rollback.'));
      }
      return apiRequest(`/api/v1/policies/${rollbackTarget.id}/rollback`, {
        method: 'POST',
        body: JSON.stringify({
          effectiveFrom: rollbackEffDate,
          boardResolutionRef: rollbackBrRef.trim(),
        }),
      });
    },
    onSuccess: () => {
      setRollbackTarget(null);
      setRollbackBrRef('');
      qc.invalidateQueries({ queryKey: ['policies-list'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Immutable rollback draft created. Approve with 2nd sign-off to activate.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const tabs: Array<{ id: EditorTab; label: string }> = [
    { id: 'REGULAR_LOAN', label: 'Regular Loan' },
    { id: 'DIMINISHING_LOAN', label: 'Diminishing Loan' },
    { id: 'APPROVAL_MATRIX', label: 'Approval Thresholds' },
    { id: 'MIGS_RULE', label: 'MIGS Standing Rules' },
    { id: 'OPERATING_TOGGLES', label: 'Operating Toggles' },
  ];

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Branch Head Policy Rules &amp; Governance</h2>
          <p className="text-xs text-[#596375]">
            Versioned cooperative rules hydrated directly from active policies with dry-run simulation, maker-checker approval, rejection, and immutable rollbacks.
          </p>
        </div>
        {!isLive && canEditPolicies ? (
          <button
            type="button"
            disabled={seedBaseline.isPending}
            onClick={() => seedBaseline.mutate()}
            className="rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
          >
            Seed Baseline Preset
          </button>
        ) : null}
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Policy Editor Panel */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap gap-2 border-b border-[#E2E5E9] pb-3">
          {tabs.map((t) => (
            <button
              key={t.id}
              type="button"
              onClick={() => switchTab(t.id)}
              className={`rounded px-3 py-1.5 text-xs font-semibold ${
                tab === t.id ? 'bg-[#1E3A5F] text-white' : 'border border-[#E2E5E9] text-[#596375] hover:bg-[#F4F5F7]'
              }`}
            >
              {t.label}
            </button>
          ))}
        </div>

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <div>
            <label htmlFor="pol-br" className="block text-xs font-semibold">Board Resolution Ref *</label>
            <input
              id="pol-br"
              placeholder="e.g. BR-2026-014"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
              value={boardResolutionRef}
              onChange={(e) => setBoardResolutionRef(e.target.value)}
            />
          </div>
          <div>
            <label htmlFor="pol-eff" className="block text-xs font-semibold">Effective From Date *</label>
            <input
              id="pol-eff"
              type="date"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
              value={effectiveFrom}
              onChange={(e) => setEffectiveFrom(e.target.value)}
            />
          </div>

          {tab === 'REGULAR_LOAN' || tab === 'DIMINISHING_LOAN' ? (
            <>
              <div>
                <label htmlFor="pol-rate" className="block text-xs font-semibold">Monthly Interest Rate (%)</label>
                <input id="pol-rate" type="number" step="0.1" min="0" max="25" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={ratePct} onChange={(e) => setRatePct(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-term" className="block text-xs font-semibold">Standard Term (Months)</label>
                <input id="pol-term" type="number" min="1" max="120" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={termMonths} onChange={(e) => setTermMonths(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-sc" className="block text-xs font-semibold">Service Charge (%)</label>
                <input id="pol-sc" type="number" step="0.1" min="0" max="20" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={serviceChargePct} onChange={(e) => setServiceChargePct(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-sav" className="block text-xs font-semibold">Savings Retention (%)</label>
                <input id="pol-sav" type="number" step="0.1" min="0" max="20" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={savingsRetPct} onChange={(e) => setSavingsRetPct(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-cbu" className="block text-xs font-semibold">CBU Retention (%)</label>
                <input id="pol-cbu" type="number" step="0.1" min="0" max="20" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={cbuRetPct} onChange={(e) => setCbuRetPct(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-pen" className="block text-xs font-semibold">Monthly / Maturity Penalty (%)</label>
                <div className="mt-1 grid grid-cols-2 gap-1.5">
                  <input id="pol-pen" aria-label="Monthly penalty percent" type="number" step="0.1" className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={penaltyPct} onChange={(e) => setPenaltyPct(e.target.value)} />
                  <input aria-label="Maturity default penalty percent" type="number" step="0.1" className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={maturityPenaltyPct} onChange={(e) => setMaturityPenaltyPct(e.target.value)} />
                </div>
              </div>
              <div>
                <label htmlFor="pol-rterm" className="block text-xs font-semibold">Restructure Term / Max Restructures</label>
                <div className="mt-1 grid grid-cols-2 gap-1.5">
                  <input id="pol-rterm" aria-label="Restructure term months" type="number" min="1" max="120" className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={restructureTermMonths} onChange={(e) => setRestructureTermMonths(e.target.value)} />
                  <input aria-label="Max restructures" type="number" min="0" max="10" className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={maxRestructures} onChange={(e) => setMaxRestructures(e.target.value)} />
                </div>
              </div>
              <div>
                <label htmlFor="pol-grace" className="block text-xs font-semibold">Grace Period (Days)</label>
                <input id="pol-grace" type="number" min="0" max="90" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={gracePeriodDays} onChange={(e) => setGracePeriodDays(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-mbase" className="block text-xs font-semibold">Maturity Penalty Base</label>
                <select id="pol-mbase" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={maturityPenaltyBase} onChange={(e) => setMaturityPenaltyBase(e.target.value)}>
                  <option value="PER_OVERDUE_INSTALLMENT">Per Overdue Installment</option>
                  <option value="TOTAL_REMAINING_BALANCE">Total Remaining Balance</option>
                </select>
              </div>
              <div>
                <label htmlFor="pol-mfreq" className="block text-xs font-semibold">Maturity Penalty Frequency</label>
                <select id="pol-mfreq" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={maturityPenaltyFrequency} onChange={(e) => setMaturityPenaltyFrequency(e.target.value)}>
                  <option value="MONTHLY">Monthly (per billing period)</option>
                  <option value="ONE_TIME">One-Time (post-maturity)</option>
                </select>
              </div>
              <div>
                <label htmlFor="pol-payoff" className="block text-xs font-semibold">Early Full Payoff Mode</label>
                <select id="pol-payoff" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={earlyPayoffMode} onChange={(e) => setEarlyPayoffMode(e.target.value)}>
                  <option value="FULL_SCHEDULED_INTEREST">Full Scheduled Interest</option>
                  <option value="PRORATED_UNEARNED_REBATE">Prorated Unearned Rebate</option>
                </select>
              </div>
              <div>
                <label htmlFor="pol-maxconc" className="block text-xs font-semibold">Max Active Loans / CBU Multiple</label>
                <div className="mt-1 grid grid-cols-2 gap-1.5">
                  <input id="pol-maxconc" aria-label="Max concurrent active loans" type="number" min="0" max="20" className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={maxConcurrentActiveLoans} onChange={(e) => setMaxConcurrentActiveLoans(e.target.value)} />
                  <input aria-label="Max loan to CBU multiple" type="number" step="0.5" min="0" max="50" className="rounded border border-[#C9CFD7] px-2 py-1.5 font-mono text-xs" value={maxLoanToCbuMultiple} onChange={(e) => setMaxLoanToCbuMultiple(e.target.value)} />
                </div>
              </div>
              <div>
                <label htmlFor="pol-uw" className="block text-xs font-semibold">Underwriting Gate Mode</label>
                <select id="pol-uw" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={underwritingGateMode} onChange={(e) => setUnderwritingGateMode(e.target.value)}>
                  <option value="WARN">Warn (Advisory)</option>
                  <option value="HARD_BLOCK">Hard Block</option>
                </select>
              </div>
              <div>
                <label htmlFor="pol-savhold" className="block text-xs font-semibold">Savings Retention Hold Mode</label>
                <select id="pol-savhold" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={savingsRetentionHoldMode} onChange={(e) => setSavingsRetentionHoldMode(e.target.value)}>
                  <option value="WITHDRAWABLE_ANYTIME">Withdrawable Anytime</option>
                  <option value="HOLD_UNTIL_LOAN_PAID_OFF">Hold Until Loan Paid Off</option>
                </select>
              </div>
              <div className="sm:col-span-2 lg:col-span-4 flex flex-wrap items-center gap-4 rounded border border-[#E2E5E9] bg-[#FAFBF9] px-3 py-2 text-xs">
                <span className="font-semibold text-[#1E3A5F]">Allowed Restructure Arrears Modes:</span>
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={allowCashFirstOnly} onChange={(e) => setAllowCashFirstOnly(e.target.checked)} /> Cash First Only</label>
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={allowDualWaiver} onChange={(e) => setAllowDualWaiver(e.target.checked)} /> Dual-Control Waiver</label>
                <label className="flex items-center gap-1.5"><input type="checkbox" checked={allowCapitalize} onChange={(e) => setAllowCapitalize(e.target.checked)} /> Capitalize into Restructured Principal</label>
              </div>
            </>
          ) : null}

          {tab === 'APPROVAL_MATRIX' ? (
            <>
              <div>
                <label htmlFor="pol-hvd" className="block text-xs font-semibold">High-Value Disbursement Threshold (PHP)</label>
                <input id="pol-hvd" type="number" step="100" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={highValDisb} onChange={(e) => setHighValDisb(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-hvl" className="block text-xs font-semibold">High-Value Loan Threshold (PHP)</label>
                <input id="pol-hvl" type="number" step="100" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={highValLoan} onChange={(e) => setHighValLoan(e.target.value)} />
              </div>
              <label className="flex items-center gap-2 pt-5 text-xs font-medium sm:col-span-2">
                <input type="checkbox" checked={requireWithdrawalDual} onChange={(e) => setRequireWithdrawalDual(e.target.checked)} />
                Require Maker-Checker Approval on Member Withdrawals
              </label>
            </>
          ) : null}

          {tab === 'MIGS_RULE' ? (
            <>
              <div>
                <label htmlFor="pol-mcbu" className="block text-xs font-semibold">Minimum Paid-Up CBU (PHP)</label>
                <input id="pol-mcbu" type="number" step="100" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={minPaidUpCbu} onChange={(e) => setMinPaidUpCbu(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-mdpd" className="block text-xs font-semibold">Max Allowed Past-Due Days</label>
                <input id="pol-mdpd" type="number" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={maxPastDueDays} onChange={(e) => setMaxPastDueDays(e.target.value)} />
              </div>
              <div>
                <label htmlFor="pol-msem" className="block text-xs font-semibold">Minimum Seminars / Year</label>
                <input id="pol-msem" type="number" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={minSeminars} onChange={(e) => setMinSeminars(e.target.value)} />
              </div>
              <div className="space-y-1.5 pt-2 text-xs sm:col-span-2 lg:col-span-4">
                <label className="flex items-center gap-2 font-medium">
                  <input type="checkbox" checked={requireActiveMembership} onChange={(e) => setRequireActiveMembership(e.target.checked)} />
                  Require Active Membership Status
                </label>
                <label className="flex items-center gap-2 font-medium">
                  <input type="checkbox" checked={regularMembersOnly} onChange={(e) => setRegularMembersOnly(e.target.checked)} />
                  Regular Members Only (Associate members flagged for advisory review)
                </label>
                <label className="flex items-center gap-2 font-medium">
                  <input type="checkbox" checked={requireGaAttendance} onChange={(e) => setRequireGaAttendance(e.target.checked)} />
                  Require Current-Year General Assembly Attendance (evaluated from Member Activities)
                </label>
              </div>
            </>
          ) : null}

          {tab === 'OPERATING_TOGGLES' ? (
            <div className="space-y-3 pt-2 text-xs sm:col-span-2 lg:col-span-4">
              <div className="max-w-xs">
                <label htmlFor="pol-arcap" className="block text-xs font-semibold">Max Member Trade AR Limit (PHP; 0 = unlimited)</label>
                <input id="pol-arcap" type="number" step="100" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm" value={maxMemberTradeArLimit} onChange={(e) => setMaxMemberTradeArLimit(e.target.value)} />
              </div>
              <label className="flex items-center gap-2 font-medium">
                <input type="checkbox" checked={stageAsDraft} onChange={(e) => setStageAsDraft(e.target.checked)} />
                Stage operational journals as Draft (require Bookkeeper posting before GL finality)
              </label>
              <label className="flex items-center gap-2 font-medium">
                <input type="checkbox" checked={includeLoanInterest} onChange={(e) => setIncludeLoanInterest(e.target.checked)} />
                Include member loan interest paid in patronage refund calculation
              </label>
              <label className="flex items-center gap-2 font-medium">
                <input type="checkbox" checked={manualPenaltyReview} onChange={(e) => setManualPenaltyReview(e.target.checked)} />
                Enforce manual Penalty Review Queue (zero silent auto-posting)
              </label>
            </div>
          ) : null}
        </div>

        <div className="mt-4 flex flex-wrap gap-2">
          <button
            type="button"
            disabled={simulateMutation.isPending}
            onClick={() => simulateMutation.mutate()}
            className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
          >
            <Calculator className="h-3.5 w-3.5" />
            Run ₱10,000 Dry-Run Preview
          </button>
          {canEditPolicies ? (
            <button
              type="button"
              disabled={submitPolicyMutation.isPending || !boardResolutionRef.trim()}
              onClick={() => submitPolicyMutation.mutate()}
              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              <SlidersHorizontal className="h-3.5 w-3.5" />
              Submit for 2nd Sign-Off
            </button>
          ) : null}
        </div>

        {/* Dry-Run Simulator Card */}
        {preview ? (
          <div className="mt-4 rounded-md border border-[#C5D4E6] bg-[#EEF4FA] p-4 text-xs tabular-nums">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <p className="font-bold text-[#1E3A5F]">Dry-Run Simulation Result</p>
              <StatusBadge status={preview.isValid ? 'RECONCILED' : 'VARIANCE'} label={preview.isValid ? 'Valid & Balanced' : 'Validation Errors'} />
            </div>
            {preview.samplePrincipal > 0 ? (
              <div className="mt-2.5 grid grid-cols-2 gap-2 sm:grid-cols-6">
                <div><span className="text-[#596375]">Sample Principal</span><p className="font-mono font-bold">{formatPhp(preview.samplePrincipal)}</p></div>
                <div><span className="text-[#596375]">Service Charge</span><p className="font-mono font-semibold">{formatPhp(preview.sampleServiceCharge)}</p></div>
                <div><span className="text-[#596375]">Savings Ret.</span><p className="font-mono font-semibold">{formatPhp(preview.sampleSavingsRetention)}</p></div>
                <div><span className="text-[#596375]">CBU Ret.</span><p className="font-mono font-semibold">{formatPhp(preview.sampleCbuRetention)}</p></div>
                <div><span className="text-[#596375]">Net Proceeds</span><p className="font-mono font-bold text-[#1E3A5F]">{formatPhp(preview.sampleNetProceeds)}</p></div>
                <div><span className="text-[#596375]">Monthly Amort.</span><p className="font-mono font-bold">{formatPhp(preview.sampleMonthlyAmortization)}</p></div>
              </div>
            ) : null}
            {preview.journalPreview.length > 0 ? (
              <div className="mt-3 rounded border border-[#C5D4E6] bg-white p-2.5">
                <p className="mb-1.5 text-[11px] font-semibold text-[#596375]">
                  Simulated GL Entry (Dr {formatPhp(preview.totalDebits)} = Cr {formatPhp(preview.totalCredits)})
                </p>
                <div className="space-y-1 font-mono text-[11px]">
                  {preview.journalPreview.map((jl, idx) => (
                    <div key={idx} className="flex justify-between">
                      <span>{jl.accountLabel}</span>
                      <span>{jl.debit > 0 ? `Dr ${formatPhp(jl.debit)}` : `Cr ${formatPhp(jl.credit)}`}</span>
                    </div>
                  ))}
                </div>
              </div>
            ) : null}
          </div>
        ) : null}
      </section>

      {/* Immutable Policy Version Ledger */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <h3 className="text-sm font-bold text-[#1E3A5F]">Policy Version History ({(policiesQuery.data ?? []).length})</h3>
        {(policiesQuery.data ?? []).length === 0 ? (
          <div className="mt-3">
            <EmptyState title="No policy versions configured" description="Seed the baseline cooperative policies or submit a new version above." />
          </div>
        ) : (
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Policy</th>
                  <th className="px-3 py-2">Governance Tier</th>
                  <th className="px-3 py-2">Ver</th>
                  <th className="px-3 py-2">Effective</th>
                  <th className="px-3 py-2">Board Ref</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(policiesQuery.data ?? []).map((p) => (
                  <tr key={p.id}>
                    <td className="px-3 py-2 font-semibold text-[#1E3A5F]">
                      {p.policyDomain === 'LOAN_PRODUCT' ? formatLoanProduct(p.policyKey) : `${p.policyDomain.replace(/_/g, ' ')} · ${p.policyKey}`}
                    </td>
                    <td className="px-3 py-2"><StatusBadge status={p.tier} /></td>
                    <td className="px-3 py-2 font-mono">v{p.versionNo}</td>
                    <td className="px-3 py-2 font-mono whitespace-nowrap">{p.effectiveFrom}</td>
                    <td className="px-3 py-2 font-mono text-[#596375]">{p.boardResolutionRef ?? '—'}</td>
                    <td className="px-3 py-2"><StatusBadge status={p.status} /></td>
                    <td className="px-3 py-2 text-right whitespace-nowrap">
                      {p.status === 'PENDING_APPROVAL' ? (
                        canApprovePolicies ? (
                          <div className="inline-flex items-center gap-1.5">
                            <button
                              type="button"
                              disabled={approveMutation.isPending}
                              onClick={() => approveMutation.mutate(p.id)}
                              className="inline-flex items-center gap-1 rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                            >
                              <CheckCircle2 className="h-3 w-3" />
                              Approve
                            </button>
                            <button
                              type="button"
                              onClick={() => {
                                setRejectTarget(p);
                                setRejectReason('');
                              }}
                              className="inline-flex items-center gap-1 rounded border border-rose-700 px-2 py-1 text-[11px] font-semibold text-rose-800 hover:bg-rose-50"
                            >
                              <XCircle className="h-3 w-3" />
                              Reject
                            </button>
                          </div>
                        ) : <span className="text-[#596375]">Pending Approval</span>
                      ) : p.status === 'SUPERSEDED' && canEditPolicies ? (
                        <button
                          type="button"
                          onClick={() => {
                            setRollbackTarget(p);
                            setRollbackBrRef('');
                            setRollbackEffDate(getManilaBusinessDate());
                          }}
                          className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
                        >
                          <RotateCcw className="h-3 w-3" />
                          Rollback
                        </button>
                      ) : (
                        <span className="text-[#596375]">{p.status === 'ACTIVE' ? 'Current' : 'Closed'}</span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <ModalDialog
        open={Boolean(rejectTarget)}
        title={rejectTarget ? `Reject Policy Draft — v${rejectTarget.versionNo} (${rejectTarget.policyKey})` : 'Reject Policy'}
        subtitle="Cancels this pending policy draft without altering active cooperative rules."
        onClose={() => setRejectTarget(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="rej-reason" className="block font-semibold">Reason for Rejection / Cancellation</label>
            <input id="rej-reason" placeholder="e.g. Superseded by revised Board memo" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={rejectReason} onChange={(e) => setRejectReason(e.target.value)} />
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setRejectTarget(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button
              type="button"
              disabled={rejectMutation.isPending}
              onClick={() => rejectMutation.mutate()}
              className="rounded bg-rose-700 px-4 py-1.5 font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
            >
              {rejectMutation.isPending ? 'Rejecting...' : 'Confirm Reject'}
            </button>
          </div>
        </div>
      </ModalDialog>

      <ModalDialog
        open={Boolean(rollbackTarget)}
        title={rollbackTarget ? `Rollback to v${rollbackTarget.versionNo} (${rollbackTarget.policyKey})` : 'Rollback Policy'}
        subtitle="Creates a new version copying the superseded payload; requires dual-control approval."
        onClose={() => setRollbackTarget(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="rb-eff" className="block font-semibold">Effective From Date *</label>
            <input id="rb-eff" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={rollbackEffDate} onChange={(e) => setRollbackEffDate(e.target.value)} />
          </div>
          <div>
            <label htmlFor="rb-br" className="block font-semibold">Board Resolution Ref *</label>
            <input id="rb-br" placeholder="e.g. BR-2026-RB01" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={rollbackBrRef} onChange={(e) => setRollbackBrRef(e.target.value)} />
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setRollbackTarget(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">
              Cancel
            </button>
            <button
              type="button"
              disabled={rollbackMutation.isPending || !rollbackBrRef.trim()}
              onClick={() => rollbackMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {rollbackMutation.isPending ? 'Creating Rollback...' : 'Create Rollback Version'}
            </button>
          </div>
        </div>
      </ModalDialog>
    </div>
  );
}
