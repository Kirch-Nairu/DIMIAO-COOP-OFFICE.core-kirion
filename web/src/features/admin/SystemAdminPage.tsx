import { useState, type ChangeEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, DatabaseBackup, Download, Lock, ShieldCheck, Upload } from 'lucide-react';
import { apiRequest, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, NoticeBanner, StatusBadge } from '../../shared/components';
import { hasRole, ROLES } from '../../shared/coopLabels';

interface OfficeProfile {
  id: string;
  cooperativeName: string;
  branchName: string;
  cdaRegistrationNo: string;
  municipality: string;
  province: string;
  fiscalYearStartMonth: number;
  memberIdPrefix: string;
  memberIdPadLength: number;
  memberCapacity: number;
  onboardingState: string;
  smallBranchOverrideEnabled: boolean;
  cutOffDate: string | null;
  enabledModules: string[];
}

interface BackupRun {
  id: string;
  startedAtUtc: string;
  backupType: string;
  filePath: string;
  sha256Hash: string | null;
  verified: boolean;
  status: string;
  notes: string | null;
}

interface DryRunPreview {
  isValid: boolean;
  memberRowCount: number;
  openingLoanCount: number;
  totalOpeningCbu: number;
  totalOpeningSavings: number;
  totalOpeningLoansReceivable: number;
  totalOpeningCashBank: number;
  totalOpeningTradeAr?: number;
  errors: Array<{ fileKind: string; rowNumber: number; field: string; message: string }>;
}

const SETUP_STEPS = [
  { key: 'STEP1_OFFICE_PROFILE', label: '1. Office Profile' },
  { key: 'STEP2_MODULES', label: '2. Modules' },
  { key: 'STEP3_POLICY_SEED', label: '3. Policy Baseline' },
  { key: 'STEP4_COA_POSTING', label: '4. COA & Bank' },
  { key: 'STEP5_STAFF_ROLES', label: '5. Staff & Roles' },
  { key: 'STEP6_MIGRATION', label: '6. Pilot & Cut-Off Lock' },
];

function resolveStepIndex(state: string | undefined): number {
  switch (state) {
    case 'STEP1_OFFICE_PROFILE': return 0;
    case 'STEP2_MODULES': return 1;
    case 'STEP3_POLICY_SEED': return 2;
    case 'STEP4_COA_POSTING': return 3;
    case 'STEP5_STAFF_ROLES': return 4;
    case 'STEP6A_PILOT_IMPORT':
    case 'STEP6B_CUTOFF_IMPORT':
    case 'STEP6C_PARITY_LOCK': return 5;
    case 'LIVE_OPERATIONS': return 6;
    default: return 0;
  }
}

export function SystemAdminPage({ userRole }: { userRole: string }) {
  const qc = useQueryClient();

  const canViewBackups = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin, ROLES.AuditOversight]);
  const canRunBackup = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin]);
  const canManageOfficeAndLock = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin]);
  const canRunMigrationImport = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]);

  const officeQuery = useQuery({
    queryKey: ['office-profile'],
    queryFn: () => apiRequest<OfficeProfile>('/api/v1/platform/office'),
  });

  const backupsQuery = useQuery({
    queryKey: ['backup-runs'],
    queryFn: () => apiRequest<BackupRun[]>('/api/v1/audit/backups?limit=25'),
    enabled: canViewBackups,
  });

  const office = officeQuery.data;
  const isLive = office?.onboardingState === 'LIVE_OPERATIONS';
  const currentStepIdx = resolveStepIndex(office?.onboardingState);

  // Office Profile draft fields (null = track server value; string = user-edited value allowing empty input)
  const [coopName, setCoopName] = useState<string | null>(null);
  const [branchName, setBranchName] = useState<string | null>(null);
  const [cdaNo, setCdaNo] = useState<string | null>(null);
  const [municipality, setMunicipality] = useState<string | null>(null);
  const [province, setProvince] = useState<string | null>(null);
  const [fiscalMonth, setFiscalMonth] = useState<string | null>(null);
  const [memberIdPrefix, setMemberIdPrefix] = useState<string | null>(null);
  const [memberIdPad, setMemberIdPad] = useState<string | null>(null);
  const [memberCap, setMemberCap] = useState<string | null>(null);
  const [smallBranchOverride, setSmallBranchOverride] = useState<boolean | null>(null);
  const [modulesDraft, setModulesDraft] = useState<string[] | null>(null);

  const ALL_COOP_MODULES = [
    { key: 'Membership', label: 'Membership & Governance' },
    { key: 'AgriNcfrs', label: 'Agri & NCFRS Profiling' },
    { key: 'CbuShareCapital', label: 'Share Capital (CBU)' },
    { key: 'Savings', label: 'Member Savings Deposits' },
    { key: 'Lending', label: 'Lending & Collections' },
    { key: 'CommercialPatronage', label: 'Commercial Trading & Patronage' },
    { key: 'Treasury', label: 'Cash & Treasury' },
    { key: 'AccountingGl', label: 'Accounting & General Ledger' },
    { key: 'Documents', label: 'Official PDF Documents & Serials' },
  ];

  // Migration CSV state (ZERO pre-filled fake CSV text; real .csv file upload pickers + optional paste toggle)
  const [cutOffDate, setCutOffDate] = useState(getManilaBusinessDate());
  const [membersCsv, setMembersCsv] = useState('');
  const [membersFileName, setMembersFileName] = useState('');
  const [balancesCsv, setBalancesCsv] = useState('');
  const [balancesFileName, setBalancesFileName] = useState('');
  const [openingLoansCsv, setOpeningLoansCsv] = useState('');
  const [openingLoansFileName, setOpeningLoansFileName] = useState('');
  const [cashBankCsv, setCashBankCsv] = useState('');
  const [cashBankFileName, setCashBankFileName] = useState('');
  const [showRawPaste, setShowRawPaste] = useState(false);

  const [pilotNotes, setPilotNotes] = useState('');
  const [boardResolutionRef, setBoardResolutionRef] = useState('');
  const [preview, setPreview] = useState<DryRunPreview | null>(null);
  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const handleCsvFile = (
    e: ChangeEvent<HTMLInputElement>,
    setText: (v: string) => void,
    setName: (v: string) => void,
  ) => {
    const file = e.target.files?.[0];
    if (!file) return;
    setName(file.name);
    const reader = new FileReader();
    reader.onload = () => {
      setText(typeof reader.result === 'string' ? reader.result : '');
    };
    reader.readAsText(file);
  };

  const saveOfficeMutation = useMutation({
    mutationFn: () =>
      apiRequest<OfficeProfile>('/api/v1/platform/onboarding/office-profile', {
        method: 'PUT',
        body: JSON.stringify({
          cooperativeName: (coopName ?? office?.cooperativeName ?? 'DiCoPro MPC').trim(),
          branchName: (branchName ?? office?.branchName ?? 'Main Office').trim(),
          cdaRegistrationNo: (cdaNo ?? office?.cdaRegistrationNo ?? 'PENDING').trim(),
          municipality: (municipality ?? office?.municipality ?? 'Dimiao').trim(),
          province: (province ?? office?.province ?? 'Bohol').trim(),
          fiscalYearStartMonth: Number(fiscalMonth ?? office?.fiscalYearStartMonth ?? 1) || 1,
          memberIdPrefix: (memberIdPrefix ?? office?.memberIdPrefix ?? 'DCP-').trim(),
          memberIdPadLength: Number(memberIdPad ?? office?.memberIdPadLength ?? 4) || 4,
          memberCapacity: Number(memberCap ?? office?.memberCapacity ?? 1200) || 1200,
          smallBranchOverrideEnabled: smallBranchOverride ?? office?.smallBranchOverrideEnabled ?? false,
        }),
      }),
    onSuccess: (updated) => {
      qc.setQueryData(['office-profile'], updated);
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setCoopName(null);
      setBranchName(null);
      setCdaNo(null);
      setMunicipality(null);
      setProvince(null);
      setFiscalMonth(null);
      setMemberIdPrefix(null);
      setMemberIdPad(null);
      setMemberCap(null);
      setSmallBranchOverride(null);
      setNotice({ tone: 'success', text: `Saved office profile for ${updated.cooperativeName} — ${updated.branchName}.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const saveModulesMutation = useMutation({
    mutationFn: () =>
      apiRequest<OfficeProfile>('/api/v1/platform/onboarding/modules', {
        method: 'PUT',
        body: JSON.stringify({
          enabledModules: modulesDraft ?? office?.enabledModules ?? ALL_COOP_MODULES.map((m) => m.key),
        }),
      }),
    onSuccess: (updated) => {
      qc.setQueryData(['office-profile'], updated);
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setModulesDraft(null);
      setNotice({ tone: 'success', text: `Saved ${updated.enabledModules.length} enabled cooperative modules.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const validateCsv = useMutation({
    mutationFn: () =>
      apiRequest<DryRunPreview>('/api/v1/migration/validate', {
        method: 'POST',
        body: JSON.stringify({ cutOffDate, membersCsv, openingBalancesCsv: balancesCsv, cashBankCsv, openingLoansCsv: openingLoansCsv.trim() || null }),
      }),
    onSuccess: (res) => {
      setPreview(res);
      setNotice({
        tone: res.isValid ? 'success' : 'error',
        text: res.isValid
          ? `Dry-Run PASSED: ${res.memberRowCount} member(s), ${res.openingLoanCount} loan(s), CBU ${formatPhp(res.totalOpeningCbu)}, Savings ${formatPhp(res.totalOpeningSavings)}, Loans ${formatPhp(res.totalOpeningLoansReceivable)}, Trade AR ${formatPhp(res.totalOpeningTradeAr ?? 0)}, Cash/Bank ${formatPhp(res.totalOpeningCashBank)}.`
          : `Dry-Run caught ${res.errors.length} validation error(s). Fix before importing.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const pilotImport = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/pilot-import', {
        method: 'POST',
        body: JSON.stringify({ cutOffDate, membersCsv, openingBalancesCsv: balancesCsv, cashBankCsv, openingLoansCsv: openingLoansCsv.trim() || null }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setNotice({ tone: 'success', text: 'Pilot import complete. Review balances and complete Pilot Sign-Off.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const pilotSignOff = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/pilot-signoff', {
        method: 'POST',
        body: JSON.stringify({ notes: pilotNotes.trim() || 'Branch Head verified pilot trial balance and member records.' }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setNotice({ tone: 'success', text: 'Pilot signed off. Ready for Full Cut-Off Import.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const fullCutOffImport = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/cutoff-import', {
        method: 'POST',
        body: JSON.stringify({ cutOffDate, membersCsv, openingBalancesCsv: balancesCsv, cashBankCsv, openingLoansCsv: openingLoansCsv.trim() || null }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setNotice({ tone: 'success', text: 'Full cut-off opening balances imported. Proceed to Lock Opening Balances for Live Operations.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const lockOpeningBalances = useMutation({
    mutationFn: () => {
      if (!boardResolutionRef.trim()) {
        return Promise.reject(new Error('Board Resolution Reference is mandatory to lock opening balances.'));
      }
      return apiRequest('/api/v1/migration/lock-opening-balances', {
        method: 'POST',
        body: JSON.stringify({
          boardResolutionRef: boardResolutionRef.trim(),
          remarks: 'Opening balance parity verified at ₱0.00 variance for Live Operations.',
        }),
      });
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setNotice({ tone: 'success', text: 'Opening balances LOCKED! System is now in Live Operations.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const runBackup = useMutation({
    mutationFn: () => apiRequest('/api/v1/ops/backups/run', { method: 'POST' }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['backup-runs'] });
      setNotice({ tone: 'success', text: 'AES-256-GCM encrypted backup created with SHA-256 checksum.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const verifyBackup = useMutation({
    mutationFn: (backupFileName: string) =>
      apiRequest<{ summary: string }>('/api/v1/ops/backups/verify', {
        method: 'POST',
        body: JSON.stringify({ backupFileName }),
      }),
    onSuccess: (res) => {
      qc.invalidateQueries({ queryKey: ['backup-runs'] });
      setNotice({ tone: 'success', text: res.summary });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-lg font-bold text-[#1E3A5F]">Encrypted Backups &amp; Guided Office Setup</h2>
        <p className="text-xs text-[#596375]">
          Run AES-256-GCM PostgreSQL backups with live restore-drill verification and manage cooperative office setup &amp; cut-off migration.
        </p>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {officeQuery.isError ? (
        <NoticeBanner
          tone="error"
          message={officeQuery.error instanceof Error ? officeQuery.error.message : 'Unable to load cooperative office profile.'}
        />
      ) : null}

      {/* Encrypted Backups & Restore Drills */}
      {canViewBackups ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-2">
              <DatabaseBackup className="h-4 w-4 text-[#1E3A5F]" />
              <div>
                <h3 className="text-sm font-bold text-[#1E3A5F]">AES-256-GCM Encrypted Backups &amp; Restore Drills</h3>
                <p className="text-xs text-[#596375]">Encrypted locally with fail-closed key management and verified via disposable PostgreSQL restore drills.</p>
              </div>
            </div>
            {canRunBackup ? (
              <button
                type="button"
                disabled={runBackup.isPending}
                onClick={() => runBackup.mutate()}
                className="rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
              >
                {runBackup.isPending ? 'Encrypting Backup...' : 'Run Encrypted Backup Now'}
              </button>
            ) : null}
          </div>

          {backupsQuery.isError ? (
            <div className="mt-4">
              <NoticeBanner
                tone="error"
                message={backupsQuery.error instanceof Error ? backupsQuery.error.message : 'Unable to load encrypted backup history.'}
              />
            </div>
          ) : backupsQuery.isPending ? (
            <p className="mt-4 text-xs text-[#596375]">Loading encrypted backup history...</p>
          ) : (backupsQuery.data ?? []).length === 0 ? (
            <div className="mt-4">
              <EmptyState
                title="No encrypted backups recorded yet"
                description={
                  canRunBackup
                    ? 'Click Run Encrypted Backup Now to produce an AES-256-GCM archive and SHA-256 digest.'
                    : 'Encrypted backups created by the Branch Head or System Admin will appear here for restore-drill verification.'
                }
              />
            </div>
          ) : (
            <div className="mt-4 overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2">Timestamp (UTC)</th>
                    <th className="px-3 py-2">Type</th>
                    <th className="px-3 py-2">Archive File</th>
                    <th className="px-3 py-2">Status</th>
                    <th className="px-3 py-2">Notes</th>
                    <th className="px-3 py-2 text-right">Restore Drill</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(backupsQuery.data ?? []).map((b) => {
                    const fileName = b.filePath.split(/[/\\]/).pop() ?? b.filePath;
                    return (
                      <tr key={b.id}>
                        <td className="px-3 py-2 font-mono whitespace-nowrap">{b.startedAtUtc.slice(0, 19).replace('T', ' ')}</td>
                        <td className="px-3 py-2 font-semibold">{b.backupType}</td>
                        <td className="px-3 py-2 font-mono text-[#1E3A5F]">{fileName}</td>
                        <td className="px-3 py-2"><StatusBadge status={b.verified ? 'VERIFIED' : b.status} /></td>
                        <td className="px-3 py-2 text-[#596375]">{b.notes ?? '—'}</td>
                        <td className="px-3 py-2 text-right">
                          {fileName.endsWith('.dcbackup') ? (
                            <button
                              type="button"
                              disabled={verifyBackup.isPending}
                              onClick={() => verifyBackup.mutate(fileName)}
                              className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#1E3A5F] hover:text-white disabled:opacity-50"
                            >
                              <ShieldCheck className="h-3 w-3" />
                              Verify Restore
                            </button>
                          ) : null}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
        </section>
      ) : null}

      {/* 6-Step Guided Onboarding & Cut-Off Migration Wizard */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-bold text-[#1E3A5F]">Guided Office Setup &amp; Cut-Off Migration Wizard</h3>
            <p className="text-xs text-[#596375]">Structured 6-step progression from fresh installation to audited Live Operations.</p>
          </div>
          <StatusBadge
            status={isLive ? 'LIVE_OPERATIONS' : 'PENDING_APPROVAL'}
            label={isLive ? 'Live Operations Active' : 'Setup Mode'}
            tone={isLive ? 'emerald' : 'amber'}
          />
        </div>

        {/* 6-Step Horizontal Progress Stepper */}
        <ol className="mt-4 grid grid-cols-2 gap-2 sm:grid-cols-3 xl:grid-cols-6">
          {SETUP_STEPS.map((s, idx) => {
            const completed = idx < currentStepIdx || isLive;
            const active = !isLive && idx === currentStepIdx;
            return (
              <li
                key={s.key}
                className={`rounded-md border px-2.5 py-2 text-[11px] font-semibold leading-tight ${
                  completed
                    ? 'border-emerald-200 bg-emerald-50 text-emerald-800'
                    : active
                      ? 'border-[#1E3A5F] bg-[#EEF4FA] text-[#1E3A5F]'
                      : 'border-[#E2E5E9] bg-[#FAFBF9] text-[#596375]'
                }`}
              >
                <div className="flex items-center gap-1.5">
                  {completed ? <CheckCircle2 className="h-3.5 w-3.5 shrink-0 text-emerald-700" /> : null}
                  <span>{s.label}</span>
                </div>
              </li>
            );
          })}
        </ol>

        {/* Office Profile Form */}
        <div className="mt-5 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h4 className="text-xs font-bold text-[#1E3A5F]">Office Identity &amp; CDA Registration</h4>
            {!canManageOfficeAndLock ? (
              <span className="text-[11px] text-[#596375]">Read-only (Branch Head / System Admin required to edit)</span>
            ) : null}
          </div>
          <div className="mt-2.5 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-5">
            <div>
              <label htmlFor="adm-coop" className="block text-[11px] font-semibold">Cooperative Name</label>
              <input
                id="adm-coop"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={coopName ?? office?.cooperativeName ?? ''}
                onChange={(e) => setCoopName(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-branch" className="block text-[11px] font-semibold">Branch Name</label>
              <input
                id="adm-branch"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={branchName ?? office?.branchName ?? ''}
                onChange={(e) => setBranchName(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-cda" className="block text-[11px] font-semibold">CDA Registration No.</label>
              <input
                id="adm-cda"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={cdaNo ?? office?.cdaRegistrationNo ?? ''}
                onChange={(e) => setCdaNo(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-mun" className="block text-[11px] font-semibold">Municipality</label>
              <input
                id="adm-mun"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={municipality ?? office?.municipality ?? ''}
                onChange={(e) => setMunicipality(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-prov" className="block text-[11px] font-semibold">Province</label>
              <input
                id="adm-prov"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={province ?? office?.province ?? ''}
                onChange={(e) => setProvince(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-fym" className="block text-[11px] font-semibold">Fiscal Year Start Month (1–12)</label>
              <input
                id="adm-fym"
                type="number"
                min="1"
                max="12"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={fiscalMonth ?? String(office?.fiscalYearStartMonth ?? 1)}
                onChange={(e) => setFiscalMonth(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-prefix" className="block text-[11px] font-semibold">Member ID Prefix</label>
              <input
                id="adm-prefix"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={memberIdPrefix ?? office?.memberIdPrefix ?? 'DCP-'}
                onChange={(e) => setMemberIdPrefix(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-pad" className="block text-[11px] font-semibold">Member ID Pad Length (3–8)</label>
              <input
                id="adm-pad"
                type="number"
                min="3"
                max="8"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={memberIdPad ?? String(office?.memberIdPadLength ?? 4)}
                onChange={(e) => setMemberIdPad(e.target.value)}
              />
            </div>
            <div>
              <label htmlFor="adm-cap" className="block text-[11px] font-semibold">Member Capacity</label>
              <input
                id="adm-cap"
                type="number"
                min="100"
                disabled={!canManageOfficeAndLock}
                className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                value={memberCap ?? String(office?.memberCapacity ?? 1200)}
                onChange={(e) => setMemberCap(e.target.value)}
              />
            </div>
            <div className="flex items-end pb-1">
              <label className="flex items-center gap-2 text-[11px] font-medium">
                <input
                  type="checkbox"
                  disabled={!canManageOfficeAndLock || isLive}
                  checked={smallBranchOverride ?? office?.smallBranchOverrideEnabled ?? false}
                  onChange={(e) => setSmallBranchOverride(e.target.checked)}
                />
                Small-Branch Single-Approver Override {isLive ? '(Locked in Live)' : '(Onboarding Only)'}
              </label>
            </div>
          </div>
          {canManageOfficeAndLock ? (
            <button
              type="button"
              disabled={saveOfficeMutation.isPending}
              onClick={() => saveOfficeMutation.mutate()}
              className="mt-3 rounded bg-[#1E3A5F] px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {saveOfficeMutation.isPending ? 'Saving...' : 'Save Office Profile'}
            </button>
          ) : null}
        </div>

        {/* Step 2: Module Activation */}
        <div className="mt-4 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h4 className="text-xs font-bold text-[#1E3A5F]">Step 2 · Cooperative Module Activation</h4>
            <span className="text-[11px] text-[#596375]">Disabled operational modules are hidden from navigation and blocked server-side.</span>
          </div>
          <div className="mt-2.5 grid grid-cols-1 gap-2 sm:grid-cols-3">
            {ALL_COOP_MODULES.map((m) => {
              const activeList = modulesDraft ?? office?.enabledModules ?? [];
              const checked = activeList.some((x) => x.toLowerCase() === m.key.toLowerCase());
              return (
                <label key={m.key} className="flex items-center gap-2 text-xs font-medium text-[#20252B]">
                  <input
                    type="checkbox"
                    disabled={!canManageOfficeAndLock}
                    checked={checked}
                    onChange={(e) => {
                      const next = e.target.checked
                        ? Array.from(new Set([...activeList, m.key]))
                        : activeList.filter((x) => x.toLowerCase() !== m.key.toLowerCase());
                      setModulesDraft(next);
                    }}
                  />
                  {m.label}
                </label>
              );
            })}
          </div>
          {canManageOfficeAndLock ? (
            <button
              type="button"
              disabled={saveModulesMutation.isPending}
              onClick={() => saveModulesMutation.mutate()}
              className="mt-3 rounded border border-[#1E3A5F] px-3.5 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
            >
              {saveModulesMutation.isPending ? 'Saving Modules...' : 'Save Enabled Modules'}
            </button>
          ) : null}
        </div>

        {/* Live Lock Banner OR Active CSV Migration Controls */}
        {isLive ? (
          <div className="mt-5 flex items-start gap-3 rounded-lg border border-emerald-300 bg-emerald-50 p-4">
            <Lock className="mt-0.5 h-5 w-5 shrink-0 text-emerald-700" />
            <div>
              <p className="text-sm font-bold text-emerald-900">Opening Balances Locked — Live Operations Active</p>
              <p className="mt-0.5 text-xs text-emerald-800">
                Pilot import, cut-off opening balance import, and baseline re-seeding are permanently sealed to protect live cooperative books.
                {office?.cutOffDate ? ` Cut-off Date: ${office.cutOffDate}.` : ''}
              </p>
            </div>
          </div>
        ) : canRunMigrationImport ? (
          <div className="mt-5 space-y-4 border-t border-[#E2E5E9] pt-4">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <Upload className="h-4 w-4 text-[#1E3A5F]" />
                <h4 className="text-xs font-bold text-[#1E3A5F]">Cut-Off CSV Import &amp; Parity Lock</h4>
              </div>
              <div className="flex flex-wrap items-center gap-2 text-xs">
                <a href="/api/v1/migration/templates/members" className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                  <Download className="h-3 w-3" /> Members (25-Col)
                </a>
                <a href="/api/v1/migration/templates/opening-balances" className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                  <Download className="h-3 w-3" /> Balances + AR
                </a>
                <a href="/api/v1/migration/templates/opening-loans" className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                  <Download className="h-3 w-3" /> Multi-Loans CSV
                </a>
                <a href="/api/v1/migration/templates/cash-bank" className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1 font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]">
                  <Download className="h-3 w-3" /> Cash/Bank CSV
                </a>
                <button
                  type="button"
                  onClick={() => setShowRawPaste((p) => !p)}
                  className="text-[11px] font-semibold text-[#596375] underline"
                >
                  {showRawPaste ? 'Hide raw paste' : 'Paste CSV manually'}
                </button>
              </div>
            </div>

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-5">
              <div>
                <label htmlFor="mig-date" className="block text-xs font-semibold">Cut-Off Date</label>
                <input id="mig-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={cutOffDate} onChange={(e) => setCutOffDate(e.target.value)} />
              </div>
              <div>
                <label htmlFor="mig-f-mem" className="block text-xs font-semibold">Members CSV (25-Col)</label>
                <input id="mig-f-mem" type="file" accept=".csv,text/csv" onChange={(e) => handleCsvFile(e, setMembersCsv, setMembersFileName)} className="mt-1 block w-full text-xs" />
                {membersFileName ? <p className="mt-0.5 text-[11px] text-emerald-700">Loaded: {membersFileName}</p> : null}
              </div>
              <div>
                <label htmlFor="mig-f-bal" className="block text-xs font-semibold">Opening Balances + AR</label>
                <input id="mig-f-bal" type="file" accept=".csv,text/csv" onChange={(e) => handleCsvFile(e, setBalancesCsv, setBalancesFileName)} className="mt-1 block w-full text-xs" />
                {balancesFileName ? <p className="mt-0.5 text-[11px] text-emerald-700">Loaded: {balancesFileName}</p> : null}
              </div>
              <div>
                <label htmlFor="mig-f-loans" className="block text-xs font-semibold">Extra Loans CSV (optional)</label>
                <input id="mig-f-loans" type="file" accept=".csv,text/csv" onChange={(e) => handleCsvFile(e, setOpeningLoansCsv, setOpeningLoansFileName)} className="mt-1 block w-full text-xs" />
                {openingLoansFileName ? <p className="mt-0.5 text-[11px] text-emerald-700">Loaded: {openingLoansFileName}</p> : null}
              </div>
              <div>
                <label htmlFor="mig-f-cb" className="block text-xs font-semibold">Cash / Bank CSV File</label>
                <input id="mig-f-cb" type="file" accept=".csv,text/csv" onChange={(e) => handleCsvFile(e, setCashBankCsv, setCashBankFileName)} className="mt-1 block w-full text-xs" />
                {cashBankFileName ? <p className="mt-0.5 text-[11px] text-emerald-700">Loaded: {cashBankFileName}</p> : null}
              </div>
            </div>

            {showRawPaste ? (
              <div className="grid grid-cols-1 gap-3 lg:grid-cols-4">
                <textarea rows={4} placeholder="Paste Members CSV content..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={membersCsv} onChange={(e) => setMembersCsv(e.target.value)} />
                <textarea rows={4} placeholder="Paste Opening Balances CSV content..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={balancesCsv} onChange={(e) => setBalancesCsv(e.target.value)} />
                <textarea rows={4} placeholder="Paste Extra Multi-Loans CSV (optional)..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={openingLoansCsv} onChange={(e) => setOpeningLoansCsv(e.target.value)} />
                <textarea rows={4} placeholder="Paste Cash/Bank CSV content..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={cashBankCsv} onChange={(e) => setCashBankCsv(e.target.value)} />
              </div>
            ) : null}

            {canManageOfficeAndLock ? (
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <input placeholder="Pilot sign-off verification notes" className="rounded border border-[#C9CFD7] px-3 py-1.5 text-xs" value={pilotNotes} onChange={(e) => setPilotNotes(e.target.value)} />
                <input placeholder="Board Resolution Ref for Opening Balance Lock *" className="rounded border border-[#C9CFD7] px-3 py-1.5 text-xs" value={boardResolutionRef} onChange={(e) => setBoardResolutionRef(e.target.value)} />
              </div>
            ) : null}

            <div className="flex flex-wrap gap-2">
              <button type="button" disabled={validateCsv.isPending} onClick={() => validateCsv.mutate()} className="rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50">
                1. Dry-Run Validate
              </button>
              <button type="button" disabled={pilotImport.isPending} onClick={() => pilotImport.mutate()} className="rounded bg-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50">
                2. Pilot Import
              </button>
              {canManageOfficeAndLock ? (
                <button type="button" disabled={pilotSignOff.isPending} onClick={() => pilotSignOff.mutate()} className="rounded bg-amber-700 px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50">
                  3. Pilot Sign-Off
                </button>
              ) : null}
              <button type="button" disabled={fullCutOffImport.isPending} onClick={() => fullCutOffImport.mutate()} className="rounded bg-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50">
                4. Full Cut-Off Import
              </button>
              {canManageOfficeAndLock ? (
                <button type="button" disabled={lockOpeningBalances.isPending || !boardResolutionRef.trim()} onClick={() => lockOpeningBalances.mutate()} className="rounded bg-emerald-700 px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-emerald-800 disabled:opacity-50">
                  5. Lock Opening Balances → Go Live
                </button>
              ) : null}
            </div>

            {preview ? (
              <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-3.5 text-xs tabular-nums">
                <p className="font-bold text-[#1E3A5F]">
                  Validation Summary: {preview.memberRowCount} members · {preview.openingLoanCount} opening loans · CBU {formatPhp(preview.totalOpeningCbu)} · Savings {formatPhp(preview.totalOpeningSavings)} · Loans {formatPhp(preview.totalOpeningLoansReceivable)} · Cash/Bank {formatPhp(preview.totalOpeningCashBank)}
                </p>
                {preview.errors.length > 0 ? (
                  <ul className="mt-2 list-disc space-y-0.5 pl-4 text-rose-700">
                    {preview.errors.slice(0, 12).map((err, i) => (
                      <li key={i}>[{err.fileKind} row {err.rowNumber}] {err.field}: {err.message}</li>
                    ))}
                  </ul>
                ) : null}
              </div>
            ) : null}
          </div>
        ) : (
          <div className="mt-5 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4 text-xs text-[#596375]">
            Cut-off migration import and opening balance lock controls are restricted to Branch Head, Bookkeeper, and System Admin roles.
          </div>
        )}
      </section>
    </div>
  );
}
