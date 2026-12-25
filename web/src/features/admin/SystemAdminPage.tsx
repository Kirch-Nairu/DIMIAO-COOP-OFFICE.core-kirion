import { useState, type ChangeEvent } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeft,
  ArrowRight,
  BookOpenCheck,
  Building2,
  CheckCircle2,
  Compass,
  DatabaseBackup,
  Download,
  Landmark,
  Layers,
  Lock,
  ShieldCheck,
  SlidersHorizontal,
  Upload,
  UserPlus,
  Users,
} from 'lucide-react';
import { apiRequest, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, NoticeBanner, StatusBadge } from '../../shared/components';
import { formatRoleLabel, hasRole, ROLES } from '../../shared/coopLabels';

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

interface PolicySummaryRow {
  id: string;
  policyDomain: string;
  policyKey: string;
  status: string;
  versionNo: number;
}

interface CoaAccountRow {
  id: string;
  accountCode: string;
  accountTitle: string;
  accountType: string;
}

interface TreasuryAccountRow {
  id: string;
  accountCode: string;
  accountName: string;
  accountKind: string;
}

interface CatalogItemRow {
  id: string;
  itemCode: string;
  itemName: string;
}

interface StaffUserRow {
  id: string;
  username: string;
  fullName: string;
  role: string;
  isActive: boolean;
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

const SETUP_STEPS = [
  { index: 0, key: 'STEP1_OFFICE_PROFILE', short: 'Office Profile', title: '1. Office Identity & CDA Profile', icon: Building2 },
  { index: 1, key: 'STEP2_MODULES', short: 'Modules', title: '2. Cooperative Modules', icon: Layers },
  { index: 2, key: 'STEP3_POLICY_SEED', short: 'Policy Baseline', title: '3. Policy Rules Baseline', icon: SlidersHorizontal },
  { index: 3, key: 'STEP4_COA_POSTING', short: 'COA & Bank', title: '4. Chart of Accounts & Banks', icon: Landmark },
  { index: 4, key: 'STEP5_STAFF_ROLES', short: 'Staff & Roles', title: '5. Staff Accounts & Controls', icon: Users },
  { index: 5, key: 'STEP6_MIGRATION', short: 'Pilot & Go-Live', title: '6. Cut-Off Migration & Go-Live', icon: Upload },
];

const ALL_COOP_MODULES = [
  { key: 'Membership', label: 'Membership & Governance', desc: 'Member registry, MIGS tracking, seminars & GA activities.' },
  { key: 'AgriNcfrs', label: 'Agri & NCFRS Profiling', desc: 'RSBSA/NCFRS IDs, coconut/rice farmer flags & farm hectares.' },
  { key: 'CbuShareCapital', label: 'Share Capital (CBU)', desc: 'Member capital build-up ledger & RA 9520 withdrawal guards.' },
  { key: 'Savings', label: 'Member Savings Deposits', desc: 'Voluntary & loan-retention savings accounts with passbook logs.' },
  { key: 'Lending', label: 'Lending & Collections', desc: 'Loan applications, amortization schedules, penalties & restructuring.' },
  { key: 'CommercialPatronage', label: 'Commercial Trading & Patronage', desc: 'Coco Peat, Coir, Rice, Trucking sales, Trade AR & patronage.' },
  { key: 'Treasury', label: 'Cash & Treasury', desc: 'Cash/Bank vaults, vouchers, transfers, cash counts & bank recon.' },
  { key: 'AccountingGl', label: 'Accounting & General Ledger', desc: 'Double-entry journals, Trial Balance, CDA Statements & period locks.' },
  { key: 'Documents', label: 'Official PDF Documents & Serials', desc: 'QuestPDF receipts, disclosures, SOAs & BIR OR/CV serial guards.' },
];

const ROLE_GUIDE = [
  { role: ROLES.Bookkeeper, desc: 'Prepares accounting journals, runs cut-off imports, bank reconciliation, and CDA reports.' },
  { role: ROLES.LoanOfficer, desc: 'Processes loan applications, amortization schedules, renewals, and member profiling.' },
  { role: ROLES.Cashier, desc: 'Receives counter cash payments, deposits, and daily cash count sheets.' },
  { role: ROLES.SalesClerk, desc: 'Issues commercial trading invoices (Coco Peat, Coir, Rice, Trucking) and collects Trade AR.' },
  { role: ROLES.AuditOversight, desc: 'Read-only access to audit trails, RA 10173 PII logs, books, and backup restore drills.' },
  { role: ROLES.BranchHead, desc: 'Second-approver authority for policies, loans, withdrawals, disbursements, and opening lock.' },
];

function resolveServerStepIndex(state: string | undefined): number {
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

function StepGuideCard({
  title,
  summary,
  bullets,
  tip,
}: {
  title: string;
  summary: string;
  bullets: string[];
  tip: string;
}) {
  return (
    <aside className="rounded-lg border border-[#C5D4E6] bg-[#EEF4FA] p-4 text-xs text-[#1E3A5F]">
      <div className="flex items-center gap-1.5 font-bold">
        <Compass className="h-4 w-4 shrink-0 text-[#1E3A5F]" />
        <span>Setup Guide · {title}</span>
      </div>
      <p className="mt-2 leading-relaxed text-[#243B55]">{summary}</p>
      <ul className="mt-2.5 list-disc space-y-1.5 pl-4 text-[11px] leading-relaxed text-[#2B4360]">
        {bullets.map((b) => (
          <li key={b}>{b}</li>
        ))}
      </ul>
      <div className="mt-3 rounded-md border border-[#C5D4E6] bg-white/80 px-3 py-2 text-[11px] text-[#243B55]">
        <strong className="text-[#1E3A5F]">Tip:</strong> {tip}
      </div>
    </aside>
  );
}

export function SystemAdminPage({
  userRole,
  focusSetup = false,
}: {
  userRole: string;
  focusSetup?: boolean;
}) {
  const qc = useQueryClient();

  const canViewBackups = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin, ROLES.AuditOversight]);
  const canRunBackup = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin]);
  const canManageOfficeAndLock = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin]);
  const canRunMigrationImport = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]);
  const canViewStaff = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin, ROLES.AuditOversight]);
  const isSystemAdmin = userRole === ROLES.SystemAdmin;

  const officeQuery = useQuery({
    queryKey: ['office-profile'],
    queryFn: () => apiRequest<OfficeProfile>('/api/v1/platform/office'),
  });

  const office = officeQuery.data;
  const isLive = office?.onboardingState === 'LIVE_OPERATIONS';
  const serverStepIdx = resolveServerStepIndex(office?.onboardingState);

  // User-selected step index (null = automatically track the active backend step)
  const [selectedStep, setSelectedStep] = useState<number | null>(null);
  const [step5Acknowledged, setStep5Acknowledged] = useState(false);

  const maxUnlockedStep = isLive
    ? 5
    : serverStepIdx === 4 && step5Acknowledged
      ? 5
      : Math.min(serverStepIdx, 5);

  const activeStep = isLive
    ? (selectedStep ?? 5)
    : Math.min(selectedStep ?? (serverStepIdx === 4 && step5Acknowledged ? 5 : serverStepIdx), maxUnlockedStep);

  const showBackupsSection = canViewBackups && (!focusSetup || isLive);

  const backupsQuery = useQuery({
    queryKey: ['backup-runs'],
    queryFn: () => apiRequest<BackupRun[]>('/api/v1/audit/backups?limit=25'),
    enabled: showBackupsSection,
  });

  const policiesQuery = useQuery({
    queryKey: ['setup-policies'],
    queryFn: () => apiRequest<PolicySummaryRow[]>('/api/v1/policies'),
    enabled: !isLive && activeStep === 2,
  });

  const coaQuery = useQuery({
    queryKey: ['setup-coa'],
    queryFn: () => apiRequest<CoaAccountRow[]>('/api/v1/accounting/coa'),
    enabled: !isLive && activeStep === 3,
  });

  const treasuryAccountsQuery = useQuery({
    queryKey: ['setup-treasury-accounts'],
    queryFn: () => apiRequest<TreasuryAccountRow[]>('/api/v1/treasury/accounts'),
    enabled: !isLive && (activeStep === 3 || activeStep === 5),
  });

  const commercialEnabled = (office?.enabledModules ?? []).some(
    (m) => m.toLowerCase() === 'commercialpatronage',
  );

  const catalogQuery = useQuery({
    queryKey: ['setup-commercial-catalog'],
    queryFn: () => apiRequest<CatalogItemRow[]>('/api/v1/commercial/catalog'),
    enabled: !isLive && activeStep === 3 && commercialEnabled,
  });

  const staffQuery = useQuery({
    queryKey: ['setup-staff-users'],
    queryFn: () => apiRequest<StaffUserRow[]>('/api/v1/platform/users'),
    enabled: !isLive && activeStep === 4 && canViewStaff,
  });

  const parityQuery = useQuery({
    queryKey: ['setup-parity'],
    queryFn: () => apiRequest<ParityReport>('/api/v1/accounting/parity'),
    enabled: !isLive && activeStep === 5 && (office?.onboardingState === 'STEP6A_PILOT_IMPORT' || office?.onboardingState === 'STEP6C_PARITY_LOCK'),
  });

  // Step 1 drafts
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

  // Step 2 drafts
  const [modulesDraft, setModulesDraft] = useState<string[] | null>(null);

  // Step 3 drafts
  const [policyBoardRes, setPolicyBoardRes] = useState(`BR-${new Date().getFullYear()}-001`);

  // Step 4 drafts
  const [coaPreset, setCoaPreset] = useState<'CDA_MC_2022_24' | 'LEGACY_COOP_COA'>('CDA_MC_2022_24');

  // Step 5 inline staff creation drafts
  const [newStaffUsername, setNewStaffUsername] = useState('');
  const [newStaffFullName, setNewStaffFullName] = useState('');
  const [newStaffRole, setNewStaffRole] = useState<string>(ROLES.Bookkeeper);
  const [newStaffPassword, setNewStaffPassword] = useState('');

  // Step 6 migration CSV state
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

  const clearCsvBuffers = () => {
    setMembersCsv('');
    setMembersFileName('');
    setBalancesCsv('');
    setBalancesFileName('');
    setOpeningLoansCsv('');
    setOpeningLoansFileName('');
    setCashBankCsv('');
    setCashBankFileName('');
    setPreview(null);
  };

  const handleCsvFile = (
    e: ChangeEvent<HTMLInputElement>,
    setText: (v: string) => void,
    setName: (v: string) => void,
  ) => {
    const file = e.target.files?.[0];
    if (!file) return;
    setName(file.name);
    setPreview(null);
    const reader = new FileReader();
    reader.onload = () => {
      setText(typeof reader.result === 'string' ? reader.result : '');
    };
    reader.readAsText(file);
  };

  // Step 1 Mutation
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
      if (!isLive) setSelectedStep(1);
      setNotice({ tone: 'success', text: `Step 1 saved for ${updated.cooperativeName} — ${updated.branchName}.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  // Step 2 Mutation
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
      if (!isLive) setSelectedStep(2);
      setNotice({ tone: 'success', text: `Step 2 saved (${updated.enabledModules.length} modules enabled). Proceed to Step 3: Policy Baseline.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  // Step 3 Mutation
  const seedPolicyMutation = useMutation({
    mutationFn: () => {
      if (!policyBoardRes.trim()) {
        return Promise.reject(new Error('Enter a Board Resolution Reference (e.g., BR-2026-001) to seed baseline policies.'));
      }
      return apiRequest<PolicySummaryRow[]>('/api/v1/policies/seed-baseline', {
        method: 'POST',
        body: JSON.stringify({ boardResolutionRef: policyBoardRes.trim() }),
      });
    },
    onSuccess: (seeded) => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      qc.invalidateQueries({ queryKey: ['setup-policies'] });
      if (!isLive) setSelectedStep(3);
      setNotice({ tone: 'success', text: `Step 3 complete! Loaded ${seeded.length} versioned cooperative policy baselines. Proceed to Step 4: COA & Bank.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  // Step 4 Mutations
  const loadCoaMutation = useMutation({
    mutationFn: () =>
      apiRequest<CoaAccountRow[]>('/api/v1/accounting/coa/load-preset', {
        method: 'POST',
        body: JSON.stringify({ presetName: coaPreset }),
      }),
    onSuccess: (rows) => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      qc.invalidateQueries({ queryKey: ['setup-coa'] });
      setNotice({ tone: 'success', text: `Chart of Accounts loaded (${rows.length} accounts). Next, create the default Cash & Bank accounts below.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const seedTreasuryMutation = useMutation({
    mutationFn: () => apiRequest<TreasuryAccountRow[]>('/api/v1/treasury/accounts/seed-defaults', { method: 'POST' }),
    onSuccess: (rows) => {
      qc.invalidateQueries({ queryKey: ['setup-treasury-accounts'] });
      setNotice({ tone: 'success', text: `Created ${rows.length} default Cash & Bank accounts (Cash on Hand, Petty Cash, General & Savings Bank).` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const seedCatalogMutation = useMutation({
    mutationFn: () => apiRequest<CatalogItemRow[]>('/api/v1/commercial/catalog/seed-defaults', { method: 'POST' }),
    onSuccess: (rows) => {
      qc.invalidateQueries({ queryKey: ['setup-commercial-catalog'] });
      setNotice({ tone: 'success', text: `Loaded ${rows.length} default trading catalog items (Coco Peat, Coir, Bukid Rice, Trucking).` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  // Step 5 Mutation
  const createStaffMutation = useMutation({
    mutationFn: () =>
      apiRequest<StaffUserRow>('/api/v1/platform/users', {
        method: 'POST',
        body: JSON.stringify({
          username: newStaffUsername.trim(),
          fullName: newStaffFullName.trim(),
          role: newStaffRole,
          temporaryPassword: newStaffPassword,
        }),
      }),
    onSuccess: (created) => {
      qc.invalidateQueries({ queryKey: ['setup-staff-users'] });
      setNewStaffUsername('');
      setNewStaffFullName('');
      setNewStaffPassword('');
      setNotice({ tone: 'success', text: `Added ${created.fullName} (${formatRoleLabel(created.role)}). They will set a personal password on first sign-in.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  // Step 6 Mutations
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
          : `Dry-Run caught ${res.errors.length} validation error(s). Fix the highlighted rows before importing.`,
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
      clearCsvBuffers();
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      qc.invalidateQueries({ queryKey: ['setup-parity'] });
      setNotice({ tone: 'success', text: 'Pilot batch imported! Verify the ₱0.00 subledger parity below and complete Pilot Sign-Off.' });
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
      clearCsvBuffers();
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setNotice({ tone: 'success', text: 'Pilot signed off! Proceed to Stage 6C: Full Cut-Off Import.' });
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
      clearCsvBuffers();
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      qc.invalidateQueries({ queryKey: ['setup-parity'] });
      setNotice({ tone: 'success', text: 'Full cut-off balances imported! Proceed to Stage 6D to Lock Opening Balances and go live.' });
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
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Opening balances LOCKED! Welcome to Live Operations.' });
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

  // Computed helpers for step readiness
  const memberIdPreview = `${(memberIdPrefix ?? office?.memberIdPrefix ?? 'DCP-').trim()}${'1'.padStart(Math.max(3, Math.min(8, Number(memberIdPad ?? office?.memberIdPadLength ?? 4) || 4)), '0')}`;
  const seededPoliciesCount = (policiesQuery.data ?? []).length;
  const coaCount = (coaQuery.data ?? []).length;
  const treasuryCount = (treasuryAccountsQuery.data ?? []).length;
  const catalogCount = (catalogQuery.data ?? []).length;
  const staffList = staffQuery.data ?? [];
  const step4Ready = coaCount > 0 && treasuryCount > 0;
  const pilotReady = Boolean(preview?.isValid && preview.memberRowCount >= 10 && preview.memberRowCount <= 20);
  const fullBatchValidated = Boolean(preview?.isValid);
  const assignableRoles = isSystemAdmin
    ? [ROLES.Bookkeeper, ROLES.LoanOfficer, ROLES.Cashier, ROLES.SalesClerk, ROLES.AuditOversight, ROLES.BranchHead, ROLES.SystemAdmin]
    : [ROLES.Bookkeeper, ROLES.LoanOfficer, ROLES.Cashier, ROLES.SalesClerk, ROLES.AuditOversight, ROLES.BranchHead];

  const step6Substage: '6A' | '6B' | '6C' | '6D' =
    office?.onboardingState === 'STEP6A_PILOT_IMPORT'
      ? '6B'
      : office?.onboardingState === 'STEP6B_CUTOFF_IMPORT'
        ? '6C'
        : office?.onboardingState === 'STEP6C_PARITY_LOCK'
          ? '6D'
          : '6A';

  const progressPct = isLive ? 100 : Math.round(((activeStep + 1) / SETUP_STEPS.length) * 100);

  return (
    <div className="space-y-5">
      {/* Page Title */}
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">
            {!isLive && focusSetup ? 'Guided Cooperative Office Setup' : 'Backups & Guided Office Setup'}
          </h2>
          <p className="text-xs text-[#596375]">
            {!isLive && focusSetup
              ? 'Follow each step in order to configure your cooperative, chart of accounts, staff roles, and opening balances.'
              : 'Manage AES-256-GCM encrypted PostgreSQL backups, restore drills, and cooperative office settings.'}
          </p>
        </div>
        <StatusBadge
          status={isLive ? 'LIVE_OPERATIONS' : 'PENDING_APPROVAL'}
          label={isLive ? 'Live Operations Active' : `Setup · Step ${activeStep + 1} of 6`}
          tone={isLive ? 'emerald' : 'amber'}
        />
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {officeQuery.isError ? (
        <NoticeBanner
          tone="error"
          message={officeQuery.error instanceof Error ? officeQuery.error.message : 'Unable to load cooperative office profile.'}
        />
      ) : null}

      {/* Progressive 6-Step Guided Office Setup Wizard */}
      <section className="rounded-xl border border-[#E2E5E9] bg-white p-5 shadow-xs">
        {/* Progress Bar + Clickable 6-Step Stepper */}
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <BookOpenCheck className="h-4 w-4 text-[#1E3A5F]" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">
              {isLive ? 'Cooperative Office Configuration (Live Mode)' : (SETUP_STEPS[activeStep]?.title ?? 'Guided Office Setup')}
            </h3>
          </div>
          <span className="font-mono text-[11px] font-semibold text-[#596375]">
            {isLive ? '6 / 6 Completed' : `Step ${activeStep + 1} of 6 (${progressPct}%)`}
          </span>
        </div>

        <div className="mt-2.5 h-1.5 w-full overflow-hidden rounded-full bg-[#ECEFF3]">
          <div
            className={`h-full transition-all duration-300 ${isLive ? 'bg-emerald-600' : 'bg-[#1E3A5F]'}`}
            style={{ width: `${progressPct}%` }}
          />
        </div>

        <ol className="mt-4 grid grid-cols-2 gap-2 sm:grid-cols-3 xl:grid-cols-6">
          {SETUP_STEPS.map((s) => {
            const completed = s.index < serverStepIdx || isLive || (s.index === 4 && step5Acknowledged);
            const active = activeStep === s.index;
            const unlocked = s.index <= maxUnlockedStep || isLive;
            return (
              <li key={s.key}>
                <button
                  type="button"
                  disabled={!unlocked}
                  onClick={() => {
                    setNotice(null);
                    setSelectedStep(s.index);
                  }}
                  className={`flex w-full items-center gap-1.5 rounded-lg border px-2.5 py-2 text-left text-[11px] font-semibold leading-tight transition-colors ${
                    active
                      ? 'border-[#1E3A5F] bg-[#1E3A5F] text-white shadow-xs'
                      : completed
                        ? 'border-emerald-200 bg-emerald-50 text-emerald-800 hover:bg-emerald-100'
                        : unlocked
                          ? 'border-[#C5D4E6] bg-[#EEF4FA] text-[#1E3A5F] hover:bg-[#E2ECF7]'
                          : 'cursor-not-allowed border-[#E2E5E9] bg-[#FAFBF9] text-[#9AA3B0]'
                  }`}
                >
                  {completed ? (
                    <CheckCircle2 className={`h-3.5 w-3.5 shrink-0 ${active ? 'text-emerald-300' : 'text-emerald-700'}`} />
                  ) : !unlocked ? (
                    <Lock className="h-3 w-3 shrink-0 text-[#9AA3B0]" />
                  ) : (
                    <span className={`flex h-4 w-4 shrink-0 items-center justify-center rounded-full text-[10px] ${active ? 'bg-white/20 text-white' : 'bg-[#1E3A5F]/10 text-[#1E3A5F]'}`}>
                      {s.index + 1}
                    </span>
                  )}
                  <span>{s.index + 1}. {s.short}</span>
                </button>
              </li>
            );
          })}
        </ol>

        {/* ACTIVE STEP CONTENT (Strictly One Step At A Time!) */}
        <div className="mt-5">
          {/* STEP 1: OFFICE IDENTITY & CDA PROFILE */}
          {activeStep === 0 ? (
            <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
              <div className="space-y-4 rounded-lg border border-[#E2E5E9] bg-[#FAFBF9] p-4 lg:col-span-2">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <h4 className="text-sm font-bold text-[#1E3A5F]">Office Identity &amp; CDA Registration</h4>
                    <p className="text-xs text-[#596375]">Appears on Official Receipts, Loan Disclosures, Statements of Account, and CDA reports.</p>
                  </div>
                  <span className="rounded bg-white px-2.5 py-1 font-mono text-[11px] font-semibold text-[#1E3A5F] ring-1 ring-[#E2E5E9]">
                    Next Member ID: {memberIdPreview}
                  </span>
                </div>

                <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3">
                  <div>
                    <label htmlFor="adm-coop" className="block text-[11px] font-semibold text-[#20252B]">Cooperative Name *</label>
                    <input
                      id="adm-coop"
                      disabled={!canManageOfficeAndLock}
                      className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                      value={coopName ?? office?.cooperativeName ?? ''}
                      onChange={(e) => setCoopName(e.target.value)}
                    />
                  </div>
                  <div>
                    <label htmlFor="adm-branch" className="block text-[11px] font-semibold text-[#20252B]">Branch / Office Name *</label>
                    <input
                      id="adm-branch"
                      disabled={!canManageOfficeAndLock}
                      className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                      value={branchName ?? office?.branchName ?? ''}
                      onChange={(e) => setBranchName(e.target.value)}
                    />
                  </div>
                  <div>
                    <label htmlFor="adm-cda" className="block text-[11px] font-semibold text-[#20252B]">CDA Registration No.</label>
                    <input
                      id="adm-cda"
                      disabled={!canManageOfficeAndLock}
                      placeholder="e.g. 9520-07001942"
                      className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                      value={cdaNo ?? office?.cdaRegistrationNo ?? ''}
                      onChange={(e) => setCdaNo(e.target.value)}
                    />
                  </div>
                  <div>
                    <label htmlFor="adm-mun" className="block text-[11px] font-semibold text-[#20252B]">Municipality</label>
                    <input
                      id="adm-mun"
                      disabled={!canManageOfficeAndLock}
                      className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                      value={municipality ?? office?.municipality ?? ''}
                      onChange={(e) => setMunicipality(e.target.value)}
                    />
                  </div>
                  <div>
                    <label htmlFor="adm-prov" className="block text-[11px] font-semibold text-[#20252B]">Province</label>
                    <input
                      id="adm-prov"
                      disabled={!canManageOfficeAndLock}
                      className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                      value={province ?? office?.province ?? ''}
                      onChange={(e) => setProvince(e.target.value)}
                    />
                  </div>
                  <div>
                    <label htmlFor="adm-fym" className="block text-[11px] font-semibold text-[#20252B]">Fiscal Year Start Month (1–12)</label>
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
                    <label htmlFor="adm-prefix" className="block text-[11px] font-semibold text-[#20252B]">Member ID Prefix</label>
                    <input
                      id="adm-prefix"
                      disabled={!canManageOfficeAndLock}
                      className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs disabled:bg-[#F4F5F7] disabled:text-[#596375]"
                      value={memberIdPrefix ?? office?.memberIdPrefix ?? 'DCP-'}
                      onChange={(e) => setMemberIdPrefix(e.target.value)}
                    />
                  </div>
                  <div>
                    <label htmlFor="adm-pad" className="block text-[11px] font-semibold text-[#20252B]">ID Digit Length (3–8)</label>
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
                    <label htmlFor="adm-cap" className="block text-[11px] font-semibold text-[#20252B]">Target Member Capacity</label>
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
                </div>

                <div className="rounded-md border border-[#E2E5E9] bg-white p-3">
                  <label className="flex items-start gap-2.5 text-xs font-medium text-[#20252B]">
                    <input
                      type="checkbox"
                      className="mt-0.5"
                      disabled={!canManageOfficeAndLock || isLive}
                      checked={smallBranchOverride ?? office?.smallBranchOverrideEnabled ?? false}
                      onChange={(e) => setSmallBranchOverride(e.target.checked)}
                    />
                    <span>
                      <strong>Small-Branch Single-Approver Override</strong>{' '}
                      <span className="text-[#596375]">{isLive ? '(Locked in Live Mode)' : '(Onboarding Only)'}</span>
                      <span className="mt-0.5 block text-[11px] font-normal text-[#596375]">
                        Check this if you are setting up the office solo without a second staff account yet. Uncheck for strict 2-person maker-checker sign-off during cut-off lock.
                      </span>
                    </span>
                  </label>
                </div>

                {canManageOfficeAndLock ? (
                  <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                    <span className="text-[11px] text-[#596375]">You can come back and edit Office Profile details later.</span>
                    <button
                      type="button"
                      disabled={saveOfficeMutation.isPending}
                      onClick={() => saveOfficeMutation.mutate()}
                      className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                    >
                      {saveOfficeMutation.isPending ? 'Saving...' : isLive ? 'Save Office Profile' : 'Save & Continue to Step 2'}
                      {!isLive ? <ArrowRight className="h-3.5 w-3.5" /> : null}
                    </button>
                  </div>
                ) : (
                  <p className="text-[11px] text-[#596375]">Read-only: Branch Head or System Admin is required to update Office Profile.</p>
                )}
              </div>

              <StepGuideCard
                title="Office Identity"
                summary="Tell the system who your cooperative is and how member IDs should be formatted."
                bullets={[
                  'Cooperative Name, Branch, and CDA Registration No. print automatically on official PDFs and CAPR reports.',
                  'Fiscal Year Start Month is usually 1 (January) for Philippine cooperatives.',
                  'Enable Small-Branch Override only if one person is performing initial setup before hiring/adding a Bookkeeper.',
                ]}
                tip="If you don't have your CDA number on hand yet, leave PENDING-CDA-REG and update it later."
              />
            </div>
          ) : null}

          {/* STEP 2: COOPERATIVE MODULES */}
          {activeStep === 1 ? (
            <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
              <div className="space-y-4 rounded-lg border border-[#E2E5E9] bg-[#FAFBF9] p-4 lg:col-span-2">
                <div>
                  <h4 className="text-sm font-bold text-[#1E3A5F]">Choose Active Cooperative Modules</h4>
                  <p className="text-xs text-[#596375]">Enable the services your cooperative operates. Disabled modules are hidden from the sidebar and blocked server-side.</p>
                </div>

                <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
                  {ALL_COOP_MODULES.map((m) => {
                    const activeList = modulesDraft ?? office?.enabledModules ?? [];
                    const checked = activeList.some((x) => x.toLowerCase() === m.key.toLowerCase());
                    return (
                      <label
                        key={m.key}
                        className={`flex cursor-pointer items-start gap-2.5 rounded-md border p-3 transition-colors ${
                          checked ? 'border-[#1E3A5F]/40 bg-white' : 'border-[#E2E5E9] bg-[#F4F5F7]/70 opacity-75'
                        }`}
                      >
                        <input
                          type="checkbox"
                          className="mt-0.5"
                          disabled={!canManageOfficeAndLock}
                          checked={checked}
                          onChange={(e) => {
                            const next = e.target.checked
                              ? Array.from(new Set([...activeList, m.key]))
                              : activeList.filter((x) => x.toLowerCase() !== m.key.toLowerCase());
                            setModulesDraft(next);
                          }}
                        />
                        <span>
                          <span className="block text-xs font-bold text-[#1E3A5F]">{m.label}</span>
                          <span className="mt-0.5 block text-[11px] text-[#596375]">{m.desc}</span>
                        </span>
                      </label>
                    );
                  })}
                </div>

                <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                  <button
                    type="button"
                    onClick={() => setSelectedStep(0)}
                    className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                  >
                    <ArrowLeft className="h-3.5 w-3.5" /> Back to Step 1
                  </button>
                  {canManageOfficeAndLock ? (
                    <button
                      type="button"
                      disabled={saveModulesMutation.isPending}
                      onClick={() => saveModulesMutation.mutate()}
                      className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                    >
                      {saveModulesMutation.isPending ? 'Saving Modules...' : isLive ? 'Save Modules' : 'Save & Continue to Step 3'}
                      {!isLive ? <ArrowRight className="h-3.5 w-3.5" /> : null}
                    </button>
                  ) : null}
                </div>
              </div>

              <StepGuideCard
                title="Module Activation"
                summary="Keep the workspace focused by turning on only the services your branch actually runs."
                bullets={[
                  'All 9 modules are recommended for multipurpose agri-cooperatives (Lending + CBU/Savings + Trading + Accounting).',
                  'Turning off Commercial Trading hides Trading & Billing from staff menus if your office only does lending & savings.',
                ]}
                tip="Core accounting, treasury, and membership should always stay enabled for CDA compliance."
              />
            </div>
          ) : null}

          {/* STEP 3: POLICY BASELINE */}
          {activeStep === 2 ? (
            <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
              <div className="space-y-4 rounded-lg border border-[#E2E5E9] bg-[#FAFBF9] p-4 lg:col-span-2">
                <div>
                  <h4 className="text-sm font-bold text-[#1E3A5F]">Seed Versioned Cooperative Policy Baseline</h4>
                  <p className="text-xs text-[#596375]">
                    Loads your starting interest rates, fees, retentions, approval thresholds, and MIGS rules so nothing is hardcoded.
                  </p>
                </div>

                <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-3">
                  <div className="rounded-md border border-[#E2E5E9] bg-white p-3">
                    <p className="text-[11px] font-bold text-[#1E3A5F]">Lending Products</p>
                    <p className="mt-1 text-[11px] text-[#596375]">Regular Loan (2%/mo flat, 6 mo) &amp; Diminishing Loan, 3% service fee, 1.5% CBU &amp; 0.5% savings retention.</p>
                  </div>
                  <div className="rounded-md border border-[#E2E5E9] bg-white p-3">
                    <p className="text-[11px] font-bold text-[#1E3A5F]">Approval Matrix</p>
                    <p className="mt-1 text-[11px] text-[#596375]">Maker-checker thresholds for disbursements, loan approvals, and CBU/savings withdrawals.</p>
                  </div>
                  <div className="rounded-md border border-[#E2E5E9] bg-white p-3">
                    <p className="text-[11px] font-bold text-[#1E3A5F]">MIGS &amp; Operations</p>
                    <p className="mt-1 text-[11px] text-[#596375]">Minimum CBU, zero-arrears rule, General Assembly &amp; seminar compliance toggles.</p>
                  </div>
                </div>

                {seededPoliciesCount > 0 || serverStepIdx > 2 || isLive ? (
                  <div className="flex items-start gap-2.5 rounded-lg border border-emerald-300 bg-emerald-50 p-3.5 text-xs text-emerald-900">
                    <CheckCircle2 className="mt-0.5 h-4 w-4 shrink-0 text-emerald-700" />
                    <div>
                      <p className="font-bold">Policy Baseline Active ({seededPoliciesCount > 0 ? `${seededPoliciesCount} policy rules loaded` : 'Seeded'})</p>
                      <p className="mt-0.5 text-[11px] text-emerald-800">
                        You can customize any interest rate, fee, or threshold anytime under <strong>Policy Rules</strong> — old loan contracts remain protected.
                      </p>
                    </div>
                  </div>
                ) : (
                  <div className="rounded-md border border-[#E2E5E9] bg-white p-3.5">
                    <label htmlFor="setup-policy-br" className="block text-xs font-semibold text-[#20252B]">
                      Board Resolution Reference *
                    </label>
                    <input
                      id="setup-policy-br"
                      placeholder="e.g. BR-2026-001"
                      disabled={!canManageOfficeAndLock}
                      className="mt-1 w-full max-w-sm rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-xs"
                      value={policyBoardRes}
                      onChange={(e) => setPolicyBoardRes(e.target.value)}
                    />
                    <p className="mt-1 text-[11px] text-[#596375]">
                      Recorded in the immutable audit trail as the founding Board authority for your baseline cooperative rules.
                    </p>
                  </div>
                )}

                <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                  <button
                    type="button"
                    onClick={() => setSelectedStep(1)}
                    className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                  >
                    <ArrowLeft className="h-3.5 w-3.5" /> Back to Step 2
                  </button>

                  {seededPoliciesCount > 0 || serverStepIdx > 2 || isLive ? (
                    <button
                      type="button"
                      onClick={() => setSelectedStep(3)}
                      className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
                    >
                      Continue to Step 4: COA &amp; Bank <ArrowRight className="h-3.5 w-3.5" />
                    </button>
                  ) : canManageOfficeAndLock ? (
                    <button
                      type="button"
                      disabled={seedPolicyMutation.isPending || !policyBoardRes.trim()}
                      onClick={() => seedPolicyMutation.mutate()}
                      className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                    >
                      <SlidersHorizontal className="h-3.5 w-3.5" />
                      {seedPolicyMutation.isPending ? 'Seeding Policies...' : 'Seed Policy Baseline & Continue'}
                      <ArrowRight className="h-3.5 w-3.5" />
                    </button>
                  ) : (
                    <span className="text-[11px] text-[#596375]">Ask the Branch Head to seed the Policy Baseline.</span>
                  )}
                </div>
              </div>

              <StepGuideCard
                title="Policy Baseline"
                summary="Every financial rule in DiCoPro MPC is versioned and effective-dated — never hardcoded."
                bullets={[
                  'Clicking Seed loads standard Philippine cooperative defaults for Lending, CBU/Savings retentions, MIGS, and approvals.',
                  'Future changes require a Dry-Run preview and only affect new loans/transactions from their effective date forward.',
                ]}
                tip="Just enter your founding Board Resolution number (or BR-2026-001) and click Seed to advance immediately."
              />
            </div>
          ) : null}

          {/* STEP 4: CHART OF ACCOUNTS, CASH/BANK & CATALOG */}
          {activeStep === 3 ? (
            <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
              <div className="space-y-4 rounded-lg border border-[#E2E5E9] bg-[#FAFBF9] p-4 lg:col-span-2">
                <div>
                  <h4 className="text-sm font-bold text-[#1E3A5F]">Chart of Accounts, Cash/Bank Vaults &amp; Trading Catalog</h4>
                  <p className="text-xs text-[#596375]">Complete 4A and 4B below so the ledger can receive opening cash, CBU, savings, and loan balances.</p>
                </div>

                {/* 4A: Chart of Accounts */}
                <div className="rounded-md border border-[#E2E5E9] bg-white p-4">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <span className="text-xs font-bold text-[#1E3A5F]">4A. Chart of Accounts (Required)</span>
                    <StatusBadge
                      status={coaCount > 0 || serverStepIdx > 3 || isLive ? 'ACTIVE' : 'PENDING_APPROVAL'}
                      label={coaCount > 0 ? `${coaCount} Accounts Loaded` : serverStepIdx > 3 || isLive ? 'Loaded' : 'Action Needed'}
                      tone={coaCount > 0 || serverStepIdx > 3 || isLive ? 'emerald' : 'amber'}
                    />
                  </div>
                  {coaCount === 0 && serverStepIdx <= 3 && !isLive ? (
                    <div className="mt-3 space-y-3">
                      <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
                        <label className={`cursor-pointer rounded-md border p-3 text-xs ${coaPreset === 'CDA_MC_2022_24' ? 'border-[#1E3A5F] bg-[#EEF4FA]' : 'border-[#E2E5E9]'}`}>
                          <input
                            type="radio"
                            name="coa-preset"
                            checked={coaPreset === 'CDA_MC_2022_24'}
                            onChange={() => setCoaPreset('CDA_MC_2022_24')}
                            className="mr-2"
                          />
                          <strong className="text-[#1E3A5F]">CDA Standard COA (MC 2022-24)</strong>
                          <span className="mt-1 block text-[11px] text-[#596375]">Recommended. Official Philippine CDA 5-digit account codes ready for CAPR filing.</span>
                        </label>
                        <label className={`cursor-pointer rounded-md border p-3 text-xs ${coaPreset === 'LEGACY_COOP_COA' ? 'border-[#1E3A5F] bg-[#EEF4FA]' : 'border-[#E2E5E9]'}`}>
                          <input
                            type="radio"
                            name="coa-preset"
                            checked={coaPreset === 'LEGACY_COOP_COA'}
                            onChange={() => setCoaPreset('LEGACY_COOP_COA')}
                            className="mr-2"
                          />
                          <strong className="text-[#1E3A5F]">Legacy Cooperative COA</strong>
                          <span className="mt-1 block text-[11px] text-[#596375]">Mapped to traditional workbook codes while still supporting CDA statements.</span>
                        </label>
                      </div>
                      {canRunMigrationImport ? (
                        <button
                          type="button"
                          disabled={loadCoaMutation.isPending}
                          onClick={() => loadCoaMutation.mutate()}
                          className="rounded bg-[#1E3A5F] px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                        >
                          {loadCoaMutation.isPending ? 'Loading Chart of Accounts...' : 'Load Selected Chart of Accounts'}
                        </button>
                      ) : null}
                    </div>
                  ) : (
                    <p className="mt-1.5 text-[11px] text-emerald-800">Double-entry Chart of Accounts is active. Custom accounts can be added anytime under General Ledger.</p>
                  )}
                </div>

                {/* 4B: Cash & Bank Accounts */}
                <div className="rounded-md border border-[#E2E5E9] bg-white p-4">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <span className="text-xs font-bold text-[#1E3A5F]">4B. Default Cash &amp; Bank Accounts (Required)</span>
                    <StatusBadge
                      status={treasuryCount > 0 ? 'ACTIVE' : 'PENDING_APPROVAL'}
                      label={treasuryCount > 0 ? `${treasuryCount} Vault/Bank Accounts Ready` : 'Action Needed'}
                      tone={treasuryCount > 0 ? 'emerald' : 'amber'}
                    />
                  </div>
                  <p className="mt-1 text-[11px] text-[#596375]">
                    Creates four office treasury accounts ready for opening balances: <strong>Cash on Hand</strong>, <strong>Petty Cash Fund</strong>, <strong>Bank - General</strong>, and <strong>Bank - Savings</strong>.
                  </p>
                  {treasuryCount === 0 && !isLive ? (
                    <button
                      type="button"
                      disabled={seedTreasuryMutation.isPending || (coaCount === 0 && serverStepIdx <= 3)}
                      onClick={() => seedTreasuryMutation.mutate()}
                      className="mt-2.5 rounded bg-[#1E3A5F] px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                    >
                      {seedTreasuryMutation.isPending ? 'Creating Accounts...' : 'Create Default Cash & Bank Accounts'}
                    </button>
                  ) : null}
                </div>

                {/* 4C: Trading Catalog (Optional) */}
                {commercialEnabled ? (
                  <div className="rounded-md border border-[#E2E5E9] bg-white p-4">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <span className="text-xs font-bold text-[#1E3A5F]">4C. Default Trading Catalog (Optional)</span>
                      <StatusBadge
                        status={catalogCount > 0 ? 'ACTIVE' : 'DRAFT'}
                        label={catalogCount > 0 ? `${catalogCount} Items Loaded` : 'Optional'}
                        tone={catalogCount > 0 ? 'emerald' : 'slate'}
                      />
                    </div>
                    <p className="mt-1 text-[11px] text-[#596375]">
                      Pre-loads Coco Peat, Coco Coir, Bukid Rice, and Trucking Services (you can add or edit prices later in Trading &amp; Billing).
                    </p>
                    {catalogCount === 0 && !isLive ? (
                      <button
                        type="button"
                        disabled={seedCatalogMutation.isPending}
                        onClick={() => seedCatalogMutation.mutate()}
                        className="mt-2.5 rounded border border-[#1E3A5F] px-3.5 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
                      >
                        {seedCatalogMutation.isPending ? 'Loading Catalog...' : 'Load Default Trading Catalog'}
                      </button>
                    ) : null}
                  </div>
                ) : null}

                <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                  <button
                    type="button"
                    onClick={() => setSelectedStep(2)}
                    className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                  >
                    <ArrowLeft className="h-3.5 w-3.5" /> Back to Step 3
                  </button>
                  <button
                    type="button"
                    disabled={!step4Ready && !isLive}
                    onClick={() => setSelectedStep(4)}
                    className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                  >
                    Continue to Step 5: Staff &amp; Roles <ArrowRight className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>

              <StepGuideCard
                title="COA & Bank Accounts"
                summary="Every peso in DiCoPro MPC posts automatically to a balanced General Ledger."
                bullets={[
                  'Complete 4A first (CDA Standard COA is recommended for Philippine cooperatives).',
                  'Complete 4B right after so your Cash on Hand and Bank accounts exist before importing opening cash balances in Step 6.',
                  '4C is optional — load it if your cooperative sells agri goods or trucking services.',
                ]}
                tip="Once both 4A and 4B show green badges, click Continue to Step 5."
              />
            </div>
          ) : null}

          {/* STEP 5: STAFF ACCOUNTS & MAKER-CHECKER ROLES */}
          {activeStep === 4 ? (
            <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
              <div className="space-y-4 rounded-lg border border-[#E2E5E9] bg-[#FAFBF9] p-4 lg:col-span-2">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <h4 className="text-sm font-bold text-[#1E3A5F]">Staff Accounts &amp; Maker-Checker Readiness</h4>
                    <p className="text-xs text-[#596375]">Add your Bookkeeper, Cashier, Loan Officer, or Sales Clerk now (or add more later under Staff &amp; Roles).</p>
                  </div>
                  <StatusBadge
                    status={staffList.length >= 2 || office?.smallBranchOverrideEnabled ? 'ACTIVE' : 'PENDING_APPROVAL'}
                    label={
                      staffList.length >= 2
                        ? `${staffList.length} Staff Accounts Ready`
                        : office?.smallBranchOverrideEnabled
                          ? 'Solo Setup (Override Active)'
                          : 'Add Bookkeeper Recommended'
                    }
                    tone={staffList.length >= 2 || office?.smallBranchOverrideEnabled ? 'emerald' : 'amber'}
                  />
                </div>

                {/* Current Staff Table */}
                {canViewStaff ? (
                  <div className="overflow-x-auto rounded-md border border-[#E2E5E9] bg-white">
                    <table className="w-full text-left text-xs">
                      <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                        <tr>
                          <th className="px-3 py-2">Username</th>
                          <th className="px-3 py-2">Full Name</th>
                          <th className="px-3 py-2">Role</th>
                          <th className="px-3 py-2">Status</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-[#E2E5E9]">
                        {staffList.map((u) => (
                          <tr key={u.id}>
                            <td className="px-3 py-2 font-mono font-semibold text-[#1E3A5F]">{u.username}</td>
                            <td className="px-3 py-2">{u.fullName}</td>
                            <td className="px-3 py-2">{formatRoleLabel(u.role)}</td>
                            <td className="px-3 py-2"><StatusBadge status={u.isActive ? 'ACTIVE' : 'INACTIVE'} /></td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                ) : null}

                {/* Inline Add Staff Form */}
                {canManageOfficeAndLock ? (
                  <form
                    className="rounded-md border border-[#E2E5E9] bg-white p-4"
                    onSubmit={(e) => {
                      e.preventDefault();
                      createStaffMutation.mutate();
                    }}
                  >
                    <div className="flex items-center gap-1.5 text-xs font-bold text-[#1E3A5F]">
                      <UserPlus className="h-3.5 w-3.5" />
                      <span>Add a Cooperative Staff Account (Optional Now)</span>
                    </div>
                    <div className="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
                      <div>
                        <label htmlFor="st-user" className="block text-[11px] font-semibold">Username</label>
                        <input
                          id="st-user"
                          required
                          placeholder="e.g. bookkeeper"
                          className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs"
                          value={newStaffUsername}
                          onChange={(e) => setNewStaffUsername(e.target.value)}
                        />
                      </div>
                      <div>
                        <label htmlFor="st-name" className="block text-[11px] font-semibold">Full Name</label>
                        <input
                          id="st-name"
                          required
                          placeholder="e.g. Ramon Santos"
                          className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs"
                          value={newStaffFullName}
                          onChange={(e) => setNewStaffFullName(e.target.value)}
                        />
                      </div>
                      <div>
                        <label htmlFor="st-role" className="block text-[11px] font-semibold">Role</label>
                        <select
                          id="st-role"
                          className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs"
                          value={newStaffRole}
                          onChange={(e) => setNewStaffRole(e.target.value)}
                        >
                          {assignableRoles.map((r) => (
                            <option key={r} value={r}>{formatRoleLabel(r)}</option>
                          ))}
                        </select>
                      </div>
                      <div>
                        <label htmlFor="st-pwd" className="block text-[11px] font-semibold">Temporary Password (10+ chars)</label>
                        <input
                          id="st-pwd"
                          type="password"
                          required
                          placeholder="Min. 10 characters"
                          className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs"
                          value={newStaffPassword}
                          onChange={(e) => setNewStaffPassword(e.target.value)}
                        />
                      </div>
                    </div>
                    <button
                      type="submit"
                      disabled={createStaffMutation.isPending}
                      className="mt-3 rounded border border-[#1E3A5F] px-3.5 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
                    >
                      {createStaffMutation.isPending ? 'Creating Staff...' : 'Add Staff Account'}
                    </button>
                  </form>
                ) : null}

                {staffList.length < 2 && !office?.smallBranchOverrideEnabled ? (
                  <div className="rounded-md border border-amber-300 bg-amber-50 p-3 text-[11px] text-amber-900">
                    <strong>Maker-Checker Note:</strong> To lock opening balances in Step 6 without enabling Small-Branch Override, add a <strong>Bookkeeper</strong> here (Bookkeeper runs Full Cut-Off Import, Branch Head approves the Lock) — or go back to Step 1 and check <em>Small-Branch Single-Approver Override</em> for solo setup.
                  </div>
                ) : null}

                <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                  <button
                    type="button"
                    onClick={() => setSelectedStep(3)}
                    className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                  >
                    <ArrowLeft className="h-3.5 w-3.5" /> Back to Step 4
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setStep5Acknowledged(true);
                      setSelectedStep(5);
                    }}
                    className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
                  >
                    Continue to Step 6: Pilot &amp; Go-Live <ArrowRight className="h-3.5 w-3.5" />
                  </button>
                </div>
              </div>

              <StepGuideCard
                title="Roles & Controls"
                summary="Each staff role only sees the screens and buttons they are authorized to use."
                bullets={ROLE_GUIDE.slice(0, 4).map((r) => `${formatRoleLabel(r.role)}: ${r.desc}`)}
                tip="New staff accounts must change their temporary password on first login and can enable offline Google Authenticator MFA."
              />
            </div>
          ) : null}

          {/* STEP 6: PROGRESSIVE PILOT IMPORT & CUT-OFF LOCK */}
          {activeStep === 5 ? (
            isLive ? (
              <div className="flex items-start gap-3 rounded-lg border border-emerald-300 bg-emerald-50 p-4">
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
              <div className="grid grid-cols-1 gap-5 lg:grid-cols-3">
                <div className="space-y-4 rounded-lg border border-[#E2E5E9] bg-[#FAFBF9] p-4 lg:col-span-2">
                  {/* 4-Stage Mini Sub-Stepper inside Step 6 */}
                  <div className="grid grid-cols-2 gap-2 sm:grid-cols-4">
                    {[
                      { id: '6A', label: '6A. Pilot Batch (10–20)' },
                      { id: '6B', label: '6B. Verify & Sign Off' },
                      { id: '6C', label: '6C. Full Cut-Off Batch' },
                      { id: '6D', label: '6D. Lock & Go Live' },
                    ].map((sub, idx) => {
                      const subOrder = { '6A': 0, '6B': 1, '6C': 2, '6D': 3 }[step6Substage];
                      const done = idx < subOrder;
                      const curr = idx === subOrder;
                      return (
                        <div
                          key={sub.id}
                          className={`rounded-md border px-2.5 py-1.5 text-[11px] font-semibold ${
                            curr
                              ? 'border-[#1E3A5F] bg-[#EEF4FA] text-[#1E3A5F]'
                              : done
                                ? 'border-emerald-200 bg-emerald-50 text-emerald-800'
                                : 'border-[#E2E5E9] bg-white text-[#8B94A2]'
                          }`}
                        >
                          {done ? '✓ ' : ''}{sub.label}
                        </div>
                      );
                    })}
                  </div>

                  {/* STAGE 6A or 6C: CSV UPLOAD + DRY-RUN VALIDATE */}
                  {step6Substage === '6A' || step6Substage === '6C' ? (
                    <div className="space-y-4">
                      <div>
                        <h4 className="text-sm font-bold text-[#1E3A5F]">
                          {step6Substage === '6A'
                            ? 'Stage 6A · Import Mandatory Pilot Batch (10–20 Members)'
                            : 'Stage 6C · Import Remaining Full Cut-Off Balances'}
                        </h4>
                        <p className="mt-0.5 text-xs text-[#596375]">
                          {step6Substage === '6A'
                            ? 'Download the CSV templates, upload 10–20 sample members with their opening CBU, Savings, Loans, Trade AR, and Cash/Bank balances, and run Dry-Run Validate first.'
                            : 'Upload the rest of your cooperative members and opening balances (excluding members already imported in Pilot). If all members were already imported in Pilot, leave the files blank and run Dry-Run Validate to advance to Final Lock.'}
                        </p>
                      </div>

                      {step6Substage === '6A' && treasuryAccountsQuery.isSuccess && treasuryCount === 0 ? (
                        <div className="flex flex-wrap items-center justify-between gap-2 rounded-md border border-amber-300 bg-amber-50 p-3 text-xs text-amber-900">
                          <span><strong>Cash &amp; Bank accounts not created yet.</strong> Seed default Cash/Bank accounts in Step 4B before importing Cash/Bank opening balances.</span>
                          <button
                            type="button"
                            onClick={() => setSelectedStep(3)}
                            className="rounded border border-amber-700 bg-white px-2.5 py-1 text-[11px] font-semibold text-amber-900 hover:bg-amber-100"
                          >
                            Go to Step 4B
                          </button>
                        </div>
                      ) : null}

                      {/* Clear 3-Step Visual Workflow Banner */}
                      <div className="rounded-lg border border-[#C5D4E6] bg-[#EEF4FA] p-3.5 text-xs text-[#1E3A5F]">
                        <p className="font-bold">How to Prepare &amp; Upload Your Opening Balances</p>
                        <div className="mt-2 grid grid-cols-1 gap-2 sm:grid-cols-3">
                          <div className="rounded-md bg-white/85 px-2.5 py-2">
                            <p className="font-bold text-[#1E3A5F]">1. Download Templates</p>
                            <p className="mt-0.5 text-[11px] text-[#45566B]">Click <strong>Download Template</strong> on each card below.</p>
                          </div>
                          <div className="rounded-md bg-white/85 px-2.5 py-2">
                            <p className="font-bold text-[#1E3A5F]">2. Fill in Excel / Sheets</p>
                            <p className="mt-0.5 text-[11px] text-[#45566B]">Keep Row 1 headers intact, replace the sample row with your real records, and save as <strong>.csv</strong>.</p>
                          </div>
                          <div className="rounded-md bg-white/85 px-2.5 py-2">
                            <p className="font-bold text-[#1E3A5F]">3. Upload &amp; Validate</p>
                            <p className="mt-0.5 text-[11px] text-[#45566B]">Upload each completed CSV into its matching card, then click <strong>Dry-Run Validate</strong>.</p>
                          </div>
                        </div>
                      </div>

                      {/* Cut-Off Date + Raw Paste Toggle */}
                      <div className="flex flex-wrap items-end justify-between gap-3 rounded-md border border-[#E2E5E9] bg-white p-3">
                        <div className="w-full max-w-xs">
                          <label htmlFor="mig-date" className="block text-[11px] font-bold text-[#1E3A5F]">
                            Cut-Off Date (As-of Date of Your Spreadsheet Balances) *
                          </label>
                          <input
                            id="mig-date"
                            type="date"
                            className="mt-1 w-full rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs"
                            value={cutOffDate}
                            onChange={(e) => setCutOffDate(e.target.value)}
                          />
                        </div>
                        <button
                          type="button"
                          onClick={() => setShowRawPaste((p) => !p)}
                          className="text-[11px] font-semibold text-[#596375] underline hover:text-[#1E3A5F]"
                        >
                          {showRawPaste ? 'Hide manual CSV paste boxes' : 'Advanced: paste CSV text manually'}
                        </button>
                      </div>

                      {/* Paired Download -> Fill -> Upload Cards (1 Card per File) */}
                      <div className="space-y-2.5">
                        {[
                          {
                            id: 'mig-f-mem',
                            num: '1',
                            title: 'Member Masterlist',
                            required: step6Substage === '6A',
                            desc: step6Substage === '6A'
                              ? 'Names, member codes, addresses, contacts, and NCFRS/farm profile for your 10–20 pilot members.'
                              : 'Remaining cooperative members not yet imported in the pilot batch.',
                            templateHref: '/api/v1/migration/templates/members',
                            fileName: membersFileName,
                            onFile: (e: ChangeEvent<HTMLInputElement>) => handleCsvFile(e, setMembersCsv, setMembersFileName),
                          },
                          {
                            id: 'mig-f-bal',
                            num: '2',
                            title: 'Opening Member Balances & Trade AR',
                            required: step6Substage === '6A',
                            desc: 'Each member’s starting Share Capital (CBU), Savings, primary active loan balance (if any), and unpaid Trade AR.',
                            templateHref: '/api/v1/migration/templates/opening-balances',
                            fileName: balancesFileName,
                            onFile: (e: ChangeEvent<HTMLInputElement>) => handleCsvFile(e, setBalancesCsv, setBalancesFileName),
                          },
                          {
                            id: 'mig-f-cb',
                            num: '3',
                            title: 'Cash on Hand & Bank Opening Balances',
                            required: step6Substage === '6A',
                            desc: 'Starting peso balances for Cash on Hand, Petty Cash, General Bank, or Savings Bank as of the Cut-Off Date.',
                            templateHref: '/api/v1/migration/templates/cash-bank',
                            fileName: cashBankFileName,
                            onFile: (e: ChangeEvent<HTMLInputElement>) => handleCsvFile(e, setCashBankCsv, setCashBankFileName),
                          },
                          {
                            id: 'mig-f-loans',
                            num: '4',
                            title: 'Additional Active Loans',
                            required: false,
                            desc: 'Only needed if a member holds a 2nd or 3rd active loan at cut-off (first active loan goes in File #2).',
                            templateHref: '/api/v1/migration/templates/opening-loans',
                            fileName: openingLoansFileName,
                            onFile: (e: ChangeEvent<HTMLInputElement>) => handleCsvFile(e, setOpeningLoansCsv, setOpeningLoansFileName),
                          },
                        ].map((card) => (
                          <div
                            key={card.id}
                            className={`rounded-lg border p-3.5 transition-colors ${
                              card.fileName ? 'border-emerald-300 bg-emerald-50/40' : 'border-[#E2E5E9] bg-white'
                            }`}
                          >
                            <div className="flex flex-wrap items-start justify-between gap-2">
                              <div>
                                <div className="flex flex-wrap items-center gap-2">
                                  <span className="text-xs font-bold text-[#1E3A5F]">
                                    File {card.num} · {card.title}
                                  </span>
                                  <span
                                    className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ${
                                      card.required
                                        ? 'bg-[#EEF4FA] text-[#1E3A5F]'
                                        : 'bg-[#F4F5F7] text-[#596375]'
                                    }`}
                                  >
                                    {card.required ? 'Required' : 'Optional'}
                                  </span>
                                  {card.fileName ? (
                                    <span className="inline-flex items-center gap-1 rounded-full bg-emerald-100 px-2 py-0.5 text-[10px] font-semibold text-emerald-800">
                                      <CheckCircle2 className="h-3 w-3" /> Uploaded: {card.fileName}
                                    </span>
                                  ) : null}
                                </div>
                                <p className="mt-1 text-[11px] text-[#596375]">{card.desc}</p>
                              </div>
                            </div>

                            <div className="mt-2.5 flex flex-wrap items-center gap-2.5 border-t border-[#ECEFF3] pt-2.5">
                              <a
                                href={card.templateHref}
                                className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] bg-white px-3 py-1.5 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
                              >
                                <Download className="h-3.5 w-3.5" /> Step A: Download Template (.csv)
                              </a>
                              <label
                                htmlFor={card.id}
                                className="inline-flex cursor-pointer items-center gap-1.5 rounded bg-[#1E3A5F] px-3 py-1.5 text-[11px] font-semibold text-white hover:bg-[#162C49]"
                              >
                                <Upload className="h-3.5 w-3.5" />
                                {card.fileName ? 'Replace Filled CSV' : 'Step B: Upload Filled CSV'}
                                <input
                                  id={card.id}
                                  type="file"
                                  accept=".csv,text/csv"
                                  onChange={card.onFile}
                                  className="sr-only"
                                />
                              </label>
                            </div>
                          </div>
                        ))}
                      </div>

                      {showRawPaste ? (
                        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                          <textarea rows={4} placeholder="Paste Members CSV..." className="rounded border border-[#C9CFD7] bg-white p-2 font-mono text-[11px]" value={membersCsv} onChange={(e) => { setMembersCsv(e.target.value); setPreview(null); }} />
                          <textarea rows={4} placeholder="Paste Opening Balances + AR CSV..." className="rounded border border-[#C9CFD7] bg-white p-2 font-mono text-[11px]" value={balancesCsv} onChange={(e) => { setBalancesCsv(e.target.value); setPreview(null); }} />
                          <textarea rows={4} placeholder="Paste Extra Multi-Loans CSV (optional)..." className="rounded border border-[#C9CFD7] bg-white p-2 font-mono text-[11px]" value={openingLoansCsv} onChange={(e) => { setOpeningLoansCsv(e.target.value); setPreview(null); }} />
                          <textarea rows={4} placeholder="Paste Cash/Bank CSV..." className="rounded border border-[#C9CFD7] bg-white p-2 font-mono text-[11px]" value={cashBankCsv} onChange={(e) => { setCashBankCsv(e.target.value); setPreview(null); }} />
                        </div>
                      ) : null}

                      {/* Dry-Run Preview Card */}
                      {preview ? (
                        <div className={`rounded-md border p-3.5 text-xs tabular-nums ${preview.isValid ? 'border-emerald-300 bg-emerald-50 text-emerald-900' : 'border-rose-300 bg-rose-50 text-rose-900'}`}>
                          <p className="font-bold">
                            Dry-Run Result: {preview.memberRowCount} member(s) · {preview.openingLoanCount} opening loan(s) · CBU {formatPhp(preview.totalOpeningCbu)} · Savings {formatPhp(preview.totalOpeningSavings)} · Loans {formatPhp(preview.totalOpeningLoansReceivable)} · Trade AR {formatPhp(preview.totalOpeningTradeAr ?? 0)} · Cash/Bank {formatPhp(preview.totalOpeningCashBank)}
                          </p>
                          {step6Substage === '6A' && preview.isValid && (preview.memberRowCount < 10 || preview.memberRowCount > 20) ? (
                            <p className="mt-1.5 font-semibold text-amber-800">
                              Pilot batch requires between 10 and 20 members (your CSV has {preview.memberRowCount}). Adjust the pilot file and validate again.
                            </p>
                          ) : null}
                          {preview.errors.length > 0 ? (
                            <ul className="mt-2 list-disc space-y-0.5 pl-4 text-[11px]">
                              {preview.errors.slice(0, 12).map((err, i) => (
                                <li key={i}>[{err.fileKind} row {err.rowNumber}] {err.field}: {err.message}</li>
                              ))}
                            </ul>
                          ) : null}
                        </div>
                      ) : null}

                      {/* Progressive Action Bar */}
                      <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
                        <button
                          type="button"
                          onClick={() => setSelectedStep(4)}
                          className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
                        >
                          <ArrowLeft className="h-3.5 w-3.5" /> Back to Step 5
                        </button>
                        <div className="flex flex-wrap gap-2">
                          <button
                            type="button"
                            disabled={validateCsv.isPending}
                            onClick={() => validateCsv.mutate()}
                            className="rounded border border-[#1E3A5F] bg-white px-3.5 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
                          >
                            {validateCsv.isPending ? 'Validating...' : '1. Dry-Run Validate'}
                          </button>

                          {step6Substage === '6A' ? (
                            <button
                              type="button"
                              disabled={pilotImport.isPending || !pilotReady}
                              onClick={() => pilotImport.mutate()}
                              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                            >
                              {pilotImport.isPending ? 'Importing Pilot...' : '2. Import Pilot Batch (10–20)'}
                              <ArrowRight className="h-3.5 w-3.5" />
                            </button>
                          ) : (
                            <button
                              type="button"
                              disabled={fullCutOffImport.isPending || !fullBatchValidated}
                              onClick={() => fullCutOffImport.mutate()}
                              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                            >
                              {fullCutOffImport.isPending ? 'Importing Full Cut-Off...' : '2. Import Full Cut-Off Batch'}
                              <ArrowRight className="h-3.5 w-3.5" />
                            </button>
                          )}
                        </div>
                      </div>
                    </div>
                  ) : null}

                  {/* STAGE 6B: PILOT PARITY VERIFICATION & SIGN-OFF */}
                  {step6Substage === '6B' ? (
                    <div className="space-y-4">
                      <div>
                        <h4 className="text-sm font-bold text-[#1E3A5F]">Stage 6B · Verify Pilot Parity &amp; Sign Off</h4>
                        <p className="mt-0.5 text-xs text-[#596375]">
                          Confirm that every subledger matches the General Ledger at ₱0.00 variance, then sign off to unlock the Full Cut-Off Import.
                        </p>
                      </div>

                      {parityQuery.data ? (
                        <div className="overflow-x-auto rounded-md border border-[#E2E5E9] bg-white">
                          <table className="w-full text-left text-xs tabular-nums">
                            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                              <tr>
                                <th className="px-3 py-2">Subledger Control Check</th>
                                <th className="px-3 py-2 text-right">Subledger</th>
                                <th className="px-3 py-2 text-right">General Ledger</th>
                                <th className="px-3 py-2 text-right">Variance</th>
                              </tr>
                            </thead>
                            <tbody className="divide-y divide-[#E2E5E9]">
                              {parityQuery.data.checks.map((c) => (
                                <tr key={c.checkName}>
                                  <td className="px-3 py-2 font-medium text-[#1E3A5F]">{c.checkName}</td>
                                  <td className="px-3 py-2 text-right font-mono">{formatPhp(c.subledgerBalance)}</td>
                                  <td className="px-3 py-2 text-right font-mono">{formatPhp(c.glBalance)}</td>
                                  <td className={`px-3 py-2 text-right font-mono font-bold ${c.isReconciled ? 'text-emerald-700' : 'text-rose-700'}`}>
                                    {formatPhp(c.variance)}
                                  </td>
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      ) : (
                        <p className="text-xs text-[#596375]">Loading live pilot parity check...</p>
                      )}

                      {canManageOfficeAndLock ? (
                        <div className="space-y-3 rounded-md border border-[#E2E5E9] bg-white p-3.5">
                          <div>
                            <label htmlFor="mig-pilot-notes" className="block text-xs font-semibold text-[#20252B]">Pilot Verification Notes</label>
                            <input
                              id="mig-pilot-notes"
                              placeholder="e.g. Reconciled 15 pilot members against physical passbooks & Trial Balance."
                              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-xs"
                              value={pilotNotes}
                              onChange={(e) => setPilotNotes(e.target.value)}
                            />
                          </div>
                          <button
                            type="button"
                            disabled={pilotSignOff.isPending}
                            onClick={() => pilotSignOff.mutate()}
                            className="inline-flex items-center gap-1.5 rounded bg-amber-700 px-4 py-2 text-xs font-semibold text-white hover:bg-amber-800 disabled:opacity-50"
                          >
                            {pilotSignOff.isPending ? 'Signing Off...' : 'Sign Off Pilot & Unlock Full Cut-Off'}
                            <ArrowRight className="h-3.5 w-3.5" />
                          </button>
                        </div>
                      ) : (
                        <p className="text-xs text-amber-800">Waiting for Branch Head or System Admin to sign off the pilot batch.</p>
                      )}
                    </div>
                  ) : null}

                  {/* STAGE 6D: LOCK OPENING BALANCES & GO LIVE */}
                  {step6Substage === '6D' ? (
                    <div className="space-y-4">
                      <div>
                        <h4 className="text-sm font-bold text-[#1E3A5F]">Stage 6D · Final Parity Lock &amp; Launch Live Operations</h4>
                        <p className="mt-0.5 text-xs text-[#596375]">
                          Seals all opening cut-off balances under Board Resolution authority and unlocks daily lending, savings, trading, and cash operations.
                        </p>
                      </div>

                      {parityQuery.data ? (
                        <div className={`rounded-md border p-3.5 text-xs ${parityQuery.data.trialBalanceBalanced && parityQuery.data.allSubledgersReconciled ? 'border-emerald-300 bg-emerald-50 text-emerald-900' : 'border-rose-300 bg-rose-50 text-rose-900'}`}>
                          <p className="font-bold">
                            Trial Balance: {parityQuery.data.trialBalanceBalanced ? 'BALANCED (₱0.00 diff)' : `UNBALANCED (${formatPhp(parityQuery.data.trialBalanceDifference)})`} · Subledgers: {parityQuery.data.allSubledgersReconciled ? 'ALL RECONCILED' : 'VARIANCE DETECTED'}
                          </p>
                        </div>
                      ) : null}

                      {canManageOfficeAndLock ? (
                        <div className="space-y-3 rounded-md border border-[#E2E5E9] bg-white p-3.5">
                          <div>
                            <label htmlFor="mig-br-lock" className="block text-xs font-semibold text-[#20252B]">
                              Board Resolution Reference for Opening Balance Lock *
                            </label>
                            <input
                              id="mig-br-lock"
                              placeholder="e.g. BR-2026-LOCK-001"
                              className="mt-1 w-full max-w-sm rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-xs"
                              value={boardResolutionRef}
                              onChange={(e) => setBoardResolutionRef(e.target.value)}
                            />
                          </div>
                          <button
                            type="button"
                            disabled={lockOpeningBalances.isPending || !boardResolutionRef.trim()}
                            onClick={() => lockOpeningBalances.mutate()}
                            className="inline-flex items-center gap-1.5 rounded bg-emerald-700 px-4 py-2 text-xs font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                          >
                            <Lock className="h-3.5 w-3.5" />
                            {lockOpeningBalances.isPending ? 'Locking Opening Balances...' : 'Lock Opening Balances → Go Live'}
                          </button>
                        </div>
                      ) : (
                        <p className="text-xs text-amber-800">Waiting for Branch Head or System Admin to lock opening balances and activate Live Operations.</p>
                      )}
                    </div>
                  ) : null}
                </div>

                <StepGuideCard
                  title="Cut-Off & Go-Live"
                  summary="Import your existing spreadsheet balances safely in two verified stages before opening the office counter."
                  bullets={[
                    'Always click 1. Dry-Run Validate first — the system checks every row and shows exact peso totals before saving anything.',
                    'Stage 6A Pilot (10–20 members) proves your spreadsheet columns and Cash/Bank accounts reconcile to ₱0.00.',
                    'Stage 6D permanently seals opening balances and unlocks live daily operations.',
                  ]}
                  tip="Open each downloaded CSV in Excel or Google Sheets, keep the first header row untouched, replace the sample Juan Dela Cruz row with your cooperative's data, and save as CSV before uploading."
                />
              </div>
            ) : (
              <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4 text-xs text-[#596375]">
                Cut-off migration import and opening balance lock controls are restricted to Branch Head, Bookkeeper, and System Admin roles.
              </div>
            )
          ) : null}
        </div>
      </section>

      {/* Encrypted Backups & Restore Drills (Shown on /admin/system or once Live Operations is active) */}
      {showBackupsSection ? (
        <section className="rounded-xl border border-[#E2E5E9] bg-white p-5">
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
    </div>
  );
}
