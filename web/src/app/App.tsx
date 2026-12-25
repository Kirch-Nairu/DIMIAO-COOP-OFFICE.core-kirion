import { useState, type ComponentType } from 'react';
import { QueryClient, QueryClientProvider, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { BrowserRouter, NavLink, Navigate, Route, Routes, useNavigate } from 'react-router-dom';
import {
  BookOpen,
  Briefcase,
  DatabaseBackup,
  Landmark,
  LayoutDashboard,
  LogOut,
  Menu,
  PiggyBank,
  ScrollText,
  ShieldCheck,
  ShoppingBag,
  SlidersHorizontal,
  UserCog,
  Users,
  X,
} from 'lucide-react';
import { ApiClientError, apiRequest, getManilaBusinessDate } from '../shared/apiClient';
import { StatusBadge } from '../shared/components';
import { ALL_ROLES, formatOnboardingLabel, formatRoleLabel, hasRole, ROLES } from '../shared/coopLabels';
import { DashboardPage } from '../features/dashboard/DashboardPage';
import { MembershipPage } from '../features/membership/MembershipPage';
import { CapitalDepositsPage } from '../features/capital/CapitalDepositsPage';
import { LendingPage } from '../features/lending/LendingPage';
import { CommercialDocumentsPage } from '../features/commercial/CommercialDocumentsPage';
import { TreasuryPage } from '../features/treasury/TreasuryPage';
import { AccountingPage } from '../features/accounting/AccountingPage';
import { PolicyDashboardPage } from '../features/policy/PolicyDashboardPage';
import { StaffRolesPage } from '../features/staff/StaffRolesPage';
import { AuditTrailPage } from '../features/audit/AuditTrailPage';
import { SystemAdminPage } from '../features/admin/SystemAdminPage';
import { SecurityMfaPage } from '../features/security/SecurityMfaPage';

interface AuthStatus {
  initialized: boolean;
}

interface AuthUser {
  userId: string;
  username: string;
  fullName: string;
  role: string;
  mustChangePassword?: boolean;
  mfaEnabled?: boolean;
}

interface OfficeProfile {
  id: string;
  cooperativeName: string;
  branchName: string;
  memberCapacity: number;
  onboardingState: string;
  enabledModules?: string[];
}

interface HealthResponse {
  status: string;
  businessDate: string;
  database: string;
}

interface NavItem {
  to: string;
  label: string;
  icon: ComponentType<{ className?: string }>;
  roles: string[];
  end?: boolean;
  moduleKey?: string;
}

interface NavGroup {
  heading: string;
  items: NavItem[];
}

const NAV_GROUPS: NavGroup[] = [
  {
    heading: 'Overview',
    items: [
      { to: '/', label: 'Dashboard', icon: LayoutDashboard, roles: ALL_ROLES, end: true },
    ],
  },
  {
    heading: 'Daily Operations',
    items: [
      { to: '/members', label: 'Members & 360°', icon: Users, roles: ALL_ROLES },
      {
        to: '/capital',
        label: 'CBU & Savings',
        icon: PiggyBank,
        roles: [ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
      {
        to: '/lending',
        label: 'Loans & Collections',
        icon: Briefcase,
        roles: [ROLES.LoanOfficer, ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin],
        moduleKey: 'Lending',
      },
      {
        to: '/commercial',
        label: 'Trading & Billing',
        icon: ShoppingBag,
        roles: [ROLES.SalesClerk, ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin],
        moduleKey: 'CommercialPatronage',
      },
    ],
  },
  {
    heading: 'Treasury & Accounting',
    items: [
      {
        to: '/treasury',
        label: 'Cash & Treasury',
        icon: Landmark,
        roles: [ROLES.Cashier, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
      {
        to: '/accounting',
        label: 'General Ledger & Reports',
        icon: BookOpen,
        roles: [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
    ],
  },
  {
    heading: 'Governance & Admin',
    items: [
      {
        to: '/policies',
        label: 'Policy Rules',
        icon: SlidersHorizontal,
        roles: [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
      {
        to: '/staff',
        label: 'Staff & Roles',
        icon: UserCog,
        roles: [ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
      {
        to: '/audit',
        label: 'Audit Trail',
        icon: ScrollText,
        roles: [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
      {
        to: '/admin/system',
        label: 'Backups & Setup',
        icon: DatabaseBackup,
        roles: [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin],
      },
    ],
  },
];

const queryClient = new QueryClient({
  defaultOptions: { queries: { retry: 0, refetchOnWindowFocus: false } },
});

function AuthGate({ onAuthenticated }: { onAuthenticated: (user: AuthUser) => void }) {
  const statusQuery = useQuery({
    queryKey: ['auth-status'],
    queryFn: () => apiRequest<AuthStatus>('/api/v1/auth/status'),
  });

  const [username, setUsername] = useState('');
  const [fullName, setFullName] = useState('');
  const [password, setPassword] = useState('');
  const [totpCode, setTotpCode] = useState('');
  const [recoveryCode, setRecoveryCode] = useState('');
  const [useRecoveryCode, setUseRecoveryCode] = useState(false);
  const [mfaChallenge, setMfaChallenge] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const loginMutation = useMutation({
    mutationFn: () =>
      apiRequest<AuthUser>('/api/v1/auth/login', {
        method: 'POST',
        body: JSON.stringify({
          username: username.trim(),
          password,
          totpCode: mfaChallenge && !useRecoveryCode && totpCode.trim() ? totpCode.trim() : null,
          recoveryCode: mfaChallenge && useRecoveryCode && recoveryCode.trim() ? recoveryCode.trim() : null,
        }),
      }),
    onSuccess: (user) => {
      setError(null);
      setMfaChallenge(false);
      setUseRecoveryCode(false);
      setTotpCode('');
      setRecoveryCode('');
      onAuthenticated(user);
    },
    onError: (err: Error) => {
      if (err instanceof ApiClientError && err.code === 'MFA_REQUIRED') {
        setMfaChallenge(true);
        setError('Enter the 6-digit code from your Google Authenticator app or switch to a single-use recovery code.');
        return;
      }
      setError(err.message);
    },
  });

  const bootstrapMutation = useMutation({
    mutationFn: async () => {
      await apiRequest('/api/v1/auth/bootstrap-admin', {
        method: 'POST',
        body: JSON.stringify({ username: username.trim(), fullName: fullName.trim(), password, role: 'BranchHead' }),
      });
      return apiRequest<AuthUser>('/api/v1/auth/login', {
        method: 'POST',
        body: JSON.stringify({ username: username.trim(), password }),
      });
    },
    onSuccess: (user) => {
      setError(null);
      onAuthenticated(user);
    },
    onError: (err: Error) => setError(err.message),
  });

  const isInitialized = statusQuery.data?.initialized ?? true;

  return (
    <div className="flex min-h-screen items-center justify-center bg-[#F7F7F5] p-4">
      <div className="w-full max-w-lg overflow-hidden rounded-xl border border-[#E2E5E9] bg-white shadow-sm">
        <div className="bg-[#1E3A5F] px-6 py-5 text-white">
          <div className="flex items-center justify-between gap-2">
            <p className="text-[11px] font-semibold uppercase tracking-wider text-slate-300">DiCoPro MPC · Local Office LAN</p>
            {!isInitialized ? (
              <span className="rounded-full bg-white/15 px-2.5 py-0.5 text-[10px] font-semibold text-white">
                First-Time Setup
              </span>
            ) : null}
          </div>
          <h1 className="mt-1.5 text-lg font-bold">
            {isInitialized ? 'Cooperative Staff Sign In' : 'Create Initial Branch Head Account'}
          </h1>
          <p className="mt-1 text-xs text-slate-200">
            {isInitialized
              ? 'Sign in with your cooperative staff credentials.'
              : 'Welcome! Start by creating the primary Branch Head administrator for this office server.'}
          </p>
        </div>

        <div className="p-6">
          {!isInitialized ? (
            <div className="mb-5 rounded-lg border border-[#C5D4E6] bg-[#EEF4FA] p-3.5 text-xs text-[#1E3A5F]">
              <p className="font-bold">How First-Time Setup Works (5 Minutes)</p>
              <ol className="mt-1.5 list-decimal space-y-1 pl-4 text-[11px] text-[#2B4360]">
                <li><strong>Create this admin account</strong> — becomes your Branch Head login.</li>
                <li><strong>Follow the 6-Step Guided Setup</strong> — Office Profile, Modules, Policy Rules, Chart of Accounts &amp; Banks, Staff, and Cut-Off Import.</li>
                <li><strong>Lock Opening Balances</strong> — once reconciled at ₱0.00 variance, daily cooperative operations unlock automatically.</li>
              </ol>
            </div>
          ) : null}

          {error ? (
            <div role="alert" className="mb-4 rounded border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-medium text-rose-800">
              {error}
            </div>
          ) : null}

          <form
            className="space-y-3.5"
            onSubmit={(e) => {
              e.preventDefault();
              if (isInitialized) loginMutation.mutate();
              else bootstrapMutation.mutate();
            }}
          >
            <div>
              <label htmlFor="auth-username" className="block text-xs font-semibold text-[#20252B]">
                Username
              </label>
              <input
                id="auth-username"
                placeholder="e.g. branchhead"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
                value={username}
                onChange={(e) => setUsername(e.target.value)}
                required
              />
            </div>

            {!isInitialized ? (
              <div>
                <label htmlFor="auth-fullname" className="block text-xs font-semibold text-[#20252B]">
                  Full Name
                </label>
                <input
                  id="auth-fullname"
                  placeholder="e.g. Elena Villanueva"
                  className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
                  value={fullName}
                  onChange={(e) => setFullName(e.target.value)}
                  required
                />
              </div>
            ) : null}

            <div>
              <label htmlFor="auth-password" className="block text-xs font-semibold text-[#20252B]">
                Password
              </label>
              <input
                id="auth-password"
                type="password"
                placeholder={!isInitialized ? 'At least 10 characters (e.g. mixed letters & numbers)' : 'Enter password'}
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
                required
              />
              {!isInitialized ? (
                <p className="mt-1 text-[11px] text-[#596375]">
                  Minimum 10 characters. You can add offline Google Authenticator MFA anytime after setup.
                </p>
              ) : null}
            </div>

            {mfaChallenge ? (
              <div className="space-y-2 rounded-md border border-[#C5D4E6] bg-[#EEF4FA] p-3">
                <div className="flex items-center justify-between">
                  <label htmlFor={useRecoveryCode ? 'auth-recovery' : 'auth-totp'} className="block text-xs font-semibold text-[#1E3A5F]">
                    {useRecoveryCode ? 'Single-Use Recovery Code' : 'Google Authenticator 6-Digit Code'}
                  </label>
                  <button
                    type="button"
                    className="text-xs font-semibold text-[#1E3A5F] underline"
                    onClick={() => {
                      setUseRecoveryCode((prev) => !prev);
                      setTotpCode('');
                      setRecoveryCode('');
                    }}
                  >
                    {useRecoveryCode ? 'Use 6-digit TOTP code' : 'Use recovery code'}
                  </button>
                </div>
                {useRecoveryCode ? (
                  <input
                    id="auth-recovery"
                    placeholder="XXXXX-XXXXX"
                    className="w-full rounded border border-[#C9CFD7] bg-white px-3 py-2 font-mono text-sm uppercase tracking-wider"
                    value={recoveryCode}
                    onChange={(e) => setRecoveryCode(e.target.value)}
                    required
                  />
                ) : (
                  <input
                    id="auth-totp"
                    inputMode="numeric"
                    maxLength={6}
                    placeholder="123456"
                    className="w-full rounded border border-[#C9CFD7] bg-white px-3 py-2 font-mono text-sm tracking-widest"
                    value={totpCode}
                    onChange={(e) => setTotpCode(e.target.value)}
                    required
                  />
                )}
              </div>
            ) : null}

            <button
              type="submit"
              disabled={loginMutation.isPending || bootstrapMutation.isPending}
              className="w-full rounded bg-[#1E3A5F] px-4 py-2.5 text-sm font-semibold text-white hover:bg-[#162C49] disabled:opacity-60"
            >
              {loginMutation.isPending || bootstrapMutation.isPending
                ? 'Signing In...'
                : isInitialized
                  ? 'Sign In to Office Workspace'
                  : 'Create Admin & Start Setup'}
            </button>
          </form>
        </div>
      </div>
    </div>
  );
}

function AuthenticatedWorkspace() {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [mobileMenuOpen, setMobileMenuOpen] = useState(false);

  const meQuery = useQuery<AuthUser | null>({
    queryKey: ['auth-me'],
    queryFn: async () => {
      try {
        return await apiRequest<AuthUser>('/api/v1/auth/me');
      } catch (err) {
        if (err instanceof ApiClientError && err.status === 401) {
          return null;
        }
        throw err;
      }
    },
  });

  const user = meQuery.data;

  const officeQuery = useQuery({
    queryKey: ['office-profile'],
    queryFn: () => apiRequest<OfficeProfile>('/api/v1/platform/office'),
    enabled: Boolean(user && !user.mustChangePassword),
  });

  const healthQuery = useQuery({
    queryKey: ['lan-health'],
    queryFn: () => apiRequest<HealthResponse>('/api/v1/health'),
    enabled: Boolean(user && !user.mustChangePassword),
    refetchInterval: 60_000,
  });

  const logoutMutation = useMutation({
    mutationFn: () => apiRequest('/api/v1/auth/logout', { method: 'POST' }),
    onSettled: () => {
      // Wipe all cached PII & financial queries on shared office workstations even if session already expired (401)
      qc.removeQueries({ predicate: (q) => q.queryKey[0] !== 'auth-me' });
      qc.setQueryData(['auth-me'], null);
      navigate('/', { replace: true });
    },
  });

  if (meQuery.isLoading) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-[#F7F7F5] text-sm font-medium text-[#596375]">
        Loading cooperative office session...
      </div>
    );
  }

  if (!user) {
    return (
      <AuthGate
        onAuthenticated={(loggedInUser) => {
          // Wipe prior workstation queries while keeping the auth-me observer mounted for instant sign-in navigation
          qc.removeQueries({ predicate: (q) => q.queryKey[0] !== 'auth-me' });
          qc.setQueryData(['auth-me'], loggedInUser);
          navigate('/', { replace: true });
        }}
      />
    );
  }

  if (user.mustChangePassword) {
    return (
      <div className="min-h-screen bg-[#F7F7F5] p-6">
        <div className="mx-auto max-w-2xl">
          <SecurityMfaPage
            hideMfaSection
            onPasswordChanged={() => qc.invalidateQueries({ queryKey: ['auth-me'] })}
            onSignOut={() => logoutMutation.mutate()}
          />
        </div>
      </div>
    );
  }

  const office = officeQuery.data;
  const isLive = office?.onboardingState === 'LIVE_OPERATIONS';
  const healthUp = healthQuery.data?.status === 'UP' && healthQuery.data?.database === 'UP';

  const enabledModulesSet = new Set((office?.enabledModules ?? []).map((m) => m.toLowerCase()));
  const visibleGroups = NAV_GROUPS.map((g) => ({
    ...g,
    items: g.items.filter(
      (item) =>
        hasRole(user.role, item.roles) &&
        (!item.moduleKey || enabledModulesSet.size === 0 || enabledModulesSet.has(item.moduleKey.toLowerCase())),
    ),
  })).filter((g) => g.items.length > 0);

  const renderSidebarLinks = (closeOnNav: boolean) => (
    <nav className="min-h-0 flex-1 space-y-3.5 overflow-y-auto px-3 py-3" aria-label="Cooperative modules">
      {visibleGroups.map((group) => (
        <div key={group.heading}>
          <p className="px-2.5 text-[10px] font-bold uppercase tracking-wider text-slate-400">
            {group.heading}
          </p>
          <div className="mt-1 space-y-0.5">
            {group.items.map((item) => {
              const Icon = item.icon;
              return (
                <NavLink
                  key={item.to}
                  to={item.to}
                  end={item.end}
                  onClick={() => {
                    if (closeOnNav) setMobileMenuOpen(false);
                  }}
                  className={({ isActive }) =>
                    `flex items-center gap-2.5 rounded-md px-2.5 py-1.5 text-xs font-medium transition ${
                      isActive
                        ? 'bg-white/15 font-semibold text-white'
                        : 'text-slate-200 hover:bg-white/10 hover:text-white'
                    }`
                  }
                >
                  <Icon className="h-4 w-4 shrink-0" />
                  <span className="truncate">{item.label}</span>
                </NavLink>
              );
            })}
          </div>
        </div>
      ))}
    </nav>
  );

  return (
    <div className="flex min-h-screen bg-[#F7F7F5] text-[#20252B]">
      {/* Desktop Deep Navy Sidebar */}
      <aside className="hidden w-60 shrink-0 flex-col bg-[#1E3A5F] text-white lg:sticky lg:top-0 lg:flex lg:h-screen">
        <div className="shrink-0 border-b border-white/10 px-4 py-3">
          <p className="text-[10px] font-bold uppercase tracking-widest text-slate-300">Cooperative Core</p>
          <p className="mt-0.5 truncate text-sm font-bold">{office?.cooperativeName ?? 'DiCoPro MPC'}</p>
          <p className="truncate text-[11px] text-slate-300">{office?.branchName ?? 'Main Office'}</p>
        </div>
        {renderSidebarLinks(false)}
        <div className="shrink-0 border-t border-white/10 p-2.5">
          <NavLink
            to="/security"
            className={({ isActive }) =>
              `flex items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium ${
                isActive ? 'bg-white/15 font-semibold text-white' : 'text-slate-200 hover:bg-white/10'
              }`
            }
          >
            <ShieldCheck className="h-4 w-4 shrink-0" />
            <span>Security &amp; MFA</span>
          </NavLink>
        </div>
      </aside>

      {/* Mobile Collapsible Sidebar Drawer */}
      {mobileMenuOpen ? (
        <div className="fixed inset-0 z-50 flex lg:hidden" role="dialog" aria-modal="true" aria-label="Navigation menu">
          <div className="fixed inset-0 bg-slate-950/50" onClick={() => setMobileMenuOpen(false)} aria-hidden="true" />
          <aside className="relative z-10 flex h-full w-60 flex-col bg-[#1E3A5F] text-white shadow-xl">
            <div className="flex shrink-0 items-center justify-between border-b border-white/10 px-4 py-3">
              <div>
                <p className="text-sm font-bold">{office?.cooperativeName ?? 'DiCoPro MPC'}</p>
                <p className="text-[11px] text-slate-300">{office?.branchName ?? 'Main Office'}</p>
              </div>
              <button
                type="button"
                aria-label="Close navigation"
                onClick={() => setMobileMenuOpen(false)}
                className="rounded p-1 text-slate-200 hover:bg-white/10"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
            {renderSidebarLinks(true)}
            <div className="shrink-0 border-t border-white/10 p-2.5">
              <NavLink
                to="/security"
                onClick={() => setMobileMenuOpen(false)}
                className={({ isActive }) =>
                  `flex items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium ${
                    isActive ? 'bg-white/15 font-semibold text-white' : 'text-slate-200 hover:bg-white/10'
                  }`
                }
              >
                <ShieldCheck className="h-4 w-4 shrink-0" />
                <span>Security &amp; MFA</span>
              </NavLink>
            </div>
          </aside>
        </div>
      ) : null}

      {/* Main Column */}
      <div className="flex min-w-0 flex-1 flex-col">
        {/* Top Context Bar */}
        <header className="sticky top-0 z-30 border-b border-[#E2E5E9] bg-white px-4 py-2.5 sm:px-6">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-3">
              <button
                type="button"
                aria-label="Open navigation menu"
                onClick={() => setMobileMenuOpen(true)}
                className="rounded border border-[#D5DAE0] p-1.5 text-[#1E3A5F] lg:hidden"
              >
                <Menu className="h-4 w-4" />
              </button>
              <div className="flex flex-wrap items-center gap-2">
                <span className="text-sm font-bold text-[#1E3A5F]">
                  {office?.cooperativeName ?? 'DiCoPro MPC'}
                </span>
                <span className="hidden text-xs text-[#596375] sm:inline">· {office?.branchName ?? 'Main Office'}</span>
                <StatusBadge
                  status={isLive ? 'LIVE_OPERATIONS' : 'PENDING_APPROVAL'}
                  label={formatOnboardingLabel(office?.onboardingState)}
                  tone={isLive ? 'emerald' : 'amber'}
                />
              </div>
            </div>

            <div className="flex flex-wrap items-center gap-2.5 text-xs">
              <span className="hidden items-center gap-1.5 rounded border border-[#E2E5E9] bg-[#FAFBF9] px-2.5 py-1 font-mono text-[11px] text-[#596375] md:inline-flex">
                <span className={`h-2 w-2 rounded-full ${healthUp ? 'bg-emerald-500' : 'bg-amber-500'}`} />
                LAN {healthUp ? 'Online' : 'Checking'} · {healthQuery.data?.businessDate ?? getManilaBusinessDate()}
              </span>

              <NavLink
                to="/security"
                className="inline-flex items-center gap-1.5 rounded border border-[#E2E5E9] bg-[#FAFBF9] px-2.5 py-1 font-medium text-[#1E3A5F] hover:bg-[#EEF4FA]"
              >
                <ShieldCheck className="h-3.5 w-3.5 text-[#1E3A5F]" />
                <span>{user.fullName}</span>
                <span className="text-[#596375]">· {formatRoleLabel(user.role)}</span>
              </NavLink>

              <button
                type="button"
                disabled={logoutMutation.isPending}
                onClick={() => logoutMutation.mutate()}
                className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7] disabled:opacity-50"
              >
                <LogOut className="h-3.5 w-3.5" />
                Sign Out
              </button>
            </div>
          </div>
        </header>

        {/* Active Route Workspace */}
        <main className="mx-auto w-full max-w-7xl flex-1 p-4 sm:p-6">
          <Routes>
            <Route
              path="/"
              element={
                office && !isLive && hasRole(user.role, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]) ? (
                  <SystemAdminPage userRole={user.role} focusSetup />
                ) : (
                  <DashboardPage userRole={user.role} office={office} />
                )
              }
            />
            <Route path="/members" element={<MembershipPage userRole={user.role} currentUserFullName={user.fullName} currentUsername={user.username} />} />
            <Route path="/capital" element={<CapitalDepositsPage userRole={user.role} />} />
            <Route path="/lending" element={<LendingPage userRole={user.role} />} />
            <Route path="/commercial" element={<CommercialDocumentsPage userRole={user.role} />} />
            <Route path="/treasury" element={<TreasuryPage userRole={user.role} />} />
            <Route path="/accounting" element={<AccountingPage onboardingState={office?.onboardingState} userRole={user.role} />} />
            <Route path="/policies" element={<PolicyDashboardPage onboardingState={office?.onboardingState} userRole={user.role} />} />
            <Route path="/staff" element={<StaffRolesPage userRole={user.role} currentUsername={user.username} />} />
            <Route path="/audit" element={<AuditTrailPage userRole={user.role} />} />
            <Route path="/admin/system" element={<SystemAdminPage userRole={user.role} />} />
            <Route
              path="/security"
              element={
                <SecurityMfaPage
                  mfaEnabled={Boolean(user.mfaEnabled)}
                  onMfaStatusChanged={() => qc.invalidateQueries({ queryKey: ['auth-me'] })}
                />
              }
            />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
        </main>
      </div>
    </div>
  );
}

export function App() {
  return (
    <QueryClientProvider client={queryClient}>
      <BrowserRouter>
        <AuthenticatedWorkspace />
      </BrowserRouter>
    </QueryClientProvider>
  );
}
