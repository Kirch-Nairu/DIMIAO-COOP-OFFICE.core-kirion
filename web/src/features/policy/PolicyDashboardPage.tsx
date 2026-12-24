import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';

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

export function PolicyDashboardPage() {
  const qc = useQueryClient();
  const policiesQuery = useQuery({
    queryKey: ['policies'],
    queryFn: () => apiRequest<PolicyVersion[]>('/api/v1/policies'),
  });

  const [boardRes, setBoardRes] = useState('BR-2026-001');
  const [monthlyRate, setMonthlyRate] = useState('0.02');
  const [serviceRate, setServiceRate] = useState('0.03');
  const [savingsRate, setSavingsRate] = useState('0.005');
  const [interestMethod, setInterestMethod] = useState<'FLAT_ADD_ON' | 'DIMINISHING_BALANCE'>('FLAT_ADD_ON');
  const [preview, setPreview] = useState<DryRunPreview | null>(null);
  const [statusMsg, setStatusMsg] = useState<string | null>(null);

  const buildLoanPayload = () => ({
    productCode: 'REGULAR_LOAN',
    productName: 'DiCoPro Standard Member Loan',
    interestMethod,
    monthlyInterestRate: Number(monthlyRate),
    standardTermMonths: 6,
    serviceChargeRate: Number(serviceRate),
    savingsRetentionRate: Number(savingsRate),
    cbuRetentionRate: 0,
    monthlyPenaltyRate: 0.01,
    maturityDefaultPenaltyRate: 0.03,
    restructureMonthlyInterestRate: Number(monthlyRate),
    restructureTermMonths: 3,
    maxRestructures: 2,
    paymentAllocationOrder: ['Penalty', 'Interest', 'Principal', 'Other'],
  });

  const seedMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/policies/seed-baseline', {
        method: 'POST',
        body: JSON.stringify({ boardResolutionRef: boardRes }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['policies'] });
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setStatusMsg('Seeded DiCoPro MPC Baseline Policies.');
    },
    onError: (e: Error) => setStatusMsg(e.message),
  });

  const simulateMutation = useMutation({
    mutationFn: () =>
      apiRequest<DryRunPreview>('/api/v1/policies/simulate', {
        method: 'POST',
        body: JSON.stringify({ policyDomain: 'LOAN_PRODUCT', payload: buildLoanPayload() }),
      }),
    onSuccess: (data) => {
      setPreview(data);
      setStatusMsg(null);
    },
    onError: (e: Error) => setStatusMsg(e.message),
  });

  const publishMutation = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/policies', {
        method: 'POST',
        body: JSON.stringify({
          policyDomain: 'LOAN_PRODUCT',
          policyKey: 'REGULAR_LOAN',
          effectiveFrom: getManilaBusinessDate(),
          boardResolutionRef: boardRes,
          payload: buildLoanPayload(),
        }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['policies'] });
      setStatusMsg('Submitted Tier 2 loan policy version for second approval (or published under small-branch override).');
    },
    onError: (e: Error) => setStatusMsg(e.message),
  });

  const approveMutation = useMutation({
    mutationFn: (id: string) => apiRequest(`/api/v1/policies/${id}/approve`, { method: 'POST' }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['policies'] });
      setStatusMsg('Policy version approved and activated.');
    },
    onError: (e: Error) => setStatusMsg(e.message),
  });

  return (
    <div className="space-y-4">
      <section className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="text-base font-bold text-[#24364B]">Branch-Head Policy Governance &amp; Dry-Run Simulator</h2>
            <p className="text-xs text-[#596375]">
              Tier 2 financial rules require Effective Date, Board Resolution Ref, Dry-Run check, and Bookkeeper/Oversight second sign-off.
            </p>
          </div>
          <button
            type="button"
            className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white"
            onClick={() => seedMutation.mutate()}
          >
            Seed DiCoPro Baseline Preset
          </button>
        </div>

        {statusMsg ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{statusMsg}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-5">
          <div>
            <label htmlFor="pol-br" className="block text-xs font-semibold">Board Resolution Ref</label>
            <input id="pol-br" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm" value={boardRes} onChange={(e) => setBoardRes(e.target.value)} />
          </div>
          <div>
            <label htmlFor="pol-method" className="block text-xs font-semibold">Interest Method</label>
            <select
              id="pol-method"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm"
              value={interestMethod}
              onChange={(e) => setInterestMethod(e.target.value as 'FLAT_ADD_ON' | 'DIMINISHING_BALANCE')}
            >
              <option value="FLAT_ADD_ON">Flat Add-On (DiCoPro Default)</option>
              <option value="DIMINISHING_BALANCE">Diminishing Balance</option>
            </select>
          </div>
          <div>
            <label htmlFor="pol-rate" className="block text-xs font-semibold">Monthly Rate (e.g. 0.02)</label>
            <input id="pol-rate" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm tabular-nums" value={monthlyRate} onChange={(e) => setMonthlyRate(e.target.value)} />
          </div>
          <div>
            <label htmlFor="pol-sc" className="block text-xs font-semibold">Service Charge Rate</label>
            <input id="pol-sc" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm tabular-nums" value={serviceRate} onChange={(e) => setServiceRate(e.target.value)} />
          </div>
          <div>
            <label htmlFor="pol-sav" className="block text-xs font-semibold">Savings Retention Rate</label>
            <input id="pol-sav" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-sm tabular-nums" value={savingsRate} onChange={(e) => setSavingsRate(e.target.value)} />
          </div>
        </div>

        <div className="mt-3 flex flex-wrap gap-2">
          <button type="button" className="rounded border border-[#24364B] px-3 py-1.5 text-xs font-semibold text-[#24364B]" onClick={() => simulateMutation.mutate()}>
            Run ₱10,000 Dry-Run Preview
          </button>
          <button type="button" className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white" onClick={() => publishMutation.mutate()}>
            Submit Tier 2 Policy Version
          </button>
        </div>

        {preview ? (
          <div className="mt-4 rounded border border-[#E2E5E9] bg-[#F7F7F5] p-3 text-xs">
            <div className="font-semibold text-[#24364B]">
              Dry-Run Simulation (₱10,000 Sample Loan): Net Proceeds {formatPhp(preview.sampleNetProceeds)} · Balanced DR {formatPhp(preview.totalDebits)} / CR {formatPhp(preview.totalCredits)}
            </div>
            <ul className="mt-2 space-y-1 font-mono">
              {preview.journalPreview.map((line) => (
                <li key={line.accountLabel}>
                  {line.accountLabel}: DR {formatPhp(line.debit)} | CR {formatPhp(line.credit)}
                </li>
              ))}
            </ul>
          </div>
        ) : null}
      </section>

      <section className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <h3 className="text-sm font-bold text-[#24364B]">Versioned Policy History</h3>
        <div className="mt-3 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-3 py-2">Domain / Key</th>
                <th className="px-3 py-2">Ver</th>
                <th className="px-3 py-2">Tier</th>
                <th className="px-3 py-2">Effective</th>
                <th className="px-3 py-2">Board Res</th>
                <th className="px-3 py-2">Status</th>
                <th className="px-3 py-2 text-right">Action</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9]">
              {(policiesQuery.data ?? []).map((p) => (
                <tr key={p.id}>
                  <td className="px-3 py-2 font-semibold">{p.policyDomain} / {p.policyKey}</td>
                  <td className="px-3 py-2 font-mono">v{p.versionNo}</td>
                  <td className="px-3 py-2">{p.tier}</td>
                  <td className="px-3 py-2 font-mono">{p.effectiveFrom}</td>
                  <td className="px-3 py-2 font-mono">{p.boardResolutionRef ?? '—'}</td>
                  <td className="px-3 py-2 font-semibold">{p.status}</td>
                  <td className="px-3 py-2 text-right">
                    {p.status === 'PENDING_APPROVAL' ? (
                      <button
                        type="button"
                        className="rounded bg-[#315E91] px-2.5 py-1 text-xs font-semibold text-white"
                        onClick={() => approveMutation.mutate(p.id)}
                      >
                        Approve (2nd Sign-Off)
                      </button>
                    ) : null}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </div>
  );
}
