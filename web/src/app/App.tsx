import { useState } from 'react';
import { QueryClient, QueryClientProvider, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { BrowserRouter, NavLink, Route, Routes } from 'react-router-dom';
import { apiRequest } from '../shared/apiClient';
import { PolicyDashboardPage } from '../features/policy/PolicyDashboardPage';
import { AccountingTreasuryPage } from '../features/accounting/AccountingTreasuryPage';
import { MembershipPage } from '../features/membership/MembershipPage';
import { CapitalDepositsPage } from '../features/capital/CapitalDepositsPage';
import { LendingPage } from '../features/lending/LendingPage';
import { CommercialDocumentsPage } from '../features/commercial/CommercialDocumentsPage';
import { MigrationAndBackupsPage } from '../features/migration/MigrationAndBackupsPage';

interface AuthStatus {
  initialized: boolean;
}

interface AuthUser {
  userId: string;
  username: string;
  fullName: string;
  role: string;
}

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
  enabledModules: string[];
}

interface AuditEvent {
  id: string;
  occurredAtUtc: string;
  businessDate: string;
  moduleName: string;
  actionName: string;
  actorUsername: string;
  actorRole: string;
  summary: string;
}

const queryClient = new QueryClient({
  defaultOptions: { queries: { retry: 0, refetchOnWindowFocus: false } },
});

function AuthGate({ onAuthenticated }: { onAuthenticated: () => void }) {
  const statusQuery = useQuery({
    queryKey: ['auth-status'],
    queryFn: () => apiRequest<AuthStatus>('/api/v1/auth/status'),
  });

  const [username, setUsername] = useState('branchhead');
  const [fullName, setFullName] = useState('Branch Head');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);

  const loginMutation = useMutation({
    mutationFn: () =>
      apiRequest<AuthUser>('/api/v1/auth/login', {
        method: 'POST',
        body: JSON.stringify({ username, password }),
      }),
    onSuccess: () => {
      setError(null);
      onAuthenticated();
    },
    onError: (err: Error) => setError(err.message),
  });

  const bootstrapMutation = useMutation({
    mutationFn: async () => {
      await apiRequest('/api/v1/auth/bootstrap-admin', {
        method: 'POST',
        body: JSON.stringify({ username, fullName, password, role: 'BranchHead' }),
      });
      return apiRequest<AuthUser>('/api/v1/auth/login', {
        method: 'POST',
        body: JSON.stringify({ username, password }),
      });
    },
    onSuccess: () => {
      setError(null);
      onAuthenticated();
    },
    onError: (err: Error) => setError(err.message),
  });

  const isInitialized = statusQuery.data?.initialized ?? true;

  return (
    <div className="flex min-h-screen items-center justify-center bg-[#F7F7F5] p-4">
      <div className="w-full max-w-md rounded-md border border-[#E2E5E9] bg-white p-6">
        <p className="text-xs font-semibold uppercase tracking-wide text-[#596375]">DiCoPro MPC Local Office LAN</p>
        <h1 className="mt-1 text-xl font-bold text-[#24364B]">
          {isInitialized ? 'Staff Sign In' : 'Initial Branch Administrator Setup'}
        </h1>
        <p className="mt-1 text-xs text-[#596375]">
          {isInitialized
            ? 'Authenticate with your local cooperative staff credentials.'
            : 'First-time office installation: create the initial Branch Head administrator account.'}
        </p>

        {error ? (
          <div role="alert" className="mt-3 rounded border border-[#E8C0C0] bg-[#FCF2F2] px-3 py-2 text-xs font-medium text-[#992F2F]">
            {error}
          </div>
        ) : null}

        <form
          className="mt-4 space-y-3"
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
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
                value={fullName}
                onChange={(e) => setFullName(e.target.value)}
                required
              />
            </div>
          ) : null}

          <div>
            <label htmlFor="auth-password" className="block text-xs font-semibold text-[#20252B]">
              Password (min 8 chars)
            </label>
            <input
              id="auth-password"
              type="password"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              required
            />
          </div>

          <button
            type="submit"
            disabled={loginMutation.isPending || bootstrapMutation.isPending}
            className="w-full rounded bg-[#24364B] px-4 py-2 text-sm font-semibold text-white hover:bg-[#1B2A3B] disabled:opacity-60"
          >
            {isInitialized ? 'Sign In' : 'Create Admin & Start Onboarding'}
          </button>
        </form>
      </div>
    </div>
  );
}

function OnboardingSetupPage() {
  const qc = useQueryClient();
  const officeQuery = useQuery({
    queryKey: ['office-profile'],
    queryFn: () => apiRequest<OfficeProfile>('/api/v1/platform/office'),
  });

  const [coopName, setCoopName] = useState('DiCoPro MPC');
  const [branchName, setBranchName] = useState('Dimiao Main Office');
  const [cdaNo, setCdaNo] = useState('9520-07001942');
  const [message, setMessage] = useState<string | null>(null);

  const saveOffice = useMutation({
    mutationFn: () =>
      apiRequest<OfficeProfile>('/api/v1/platform/onboarding/office-profile', {
        method: 'PUT',
        body: JSON.stringify({
          cooperativeName: coopName,
          branchName,
          cdaRegistrationNo: cdaNo,
          municipality: 'Dimiao',
          province: 'Bohol',
          fiscalYearStartMonth: 1,
          memberIdPrefix: 'DCP-',
          memberIdPadLength: 4,
          memberCapacity: 1200,
          smallBranchOverrideEnabled: false,
        }),
      }),
    onSuccess: (updated) => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setMessage(`Saved Step 1. Onboarding State: ${updated.onboardingState}`);
    },
  });

  return (
    <div className="space-y-4">
      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <h2 className="text-base font-bold text-[#24364B]">Guided Cooperative Onboarding</h2>
        <p className="mt-1 text-xs text-[#596375]">
          Current State:{' '}
          <span className="rounded border border-[#C0D4EA] bg-[#EEF4FA] px-2 py-0.5 font-mono font-semibold text-[#244A75]">
            {officeQuery.data?.onboardingState ?? 'Loading...'}
          </span>
        </p>

        {message ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{message}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-3">
          <div>
            <label htmlFor="ob-coop" className="block text-xs font-semibold">Cooperative Name</label>
            <input id="ob-coop" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={coopName} onChange={(e) => setCoopName(e.target.value)} />
          </div>
          <div>
            <label htmlFor="ob-branch" className="block text-xs font-semibold">Branch / Office Name</label>
            <input id="ob-branch" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={branchName} onChange={(e) => setBranchName(e.target.value)} />
          </div>
          <div>
            <label htmlFor="ob-cda" className="block text-xs font-semibold">CDA Registration No.</label>
            <input id="ob-cda" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={cdaNo} onChange={(e) => setCdaNo(e.target.value)} />
          </div>
        </div>
        <button
          type="button"
          className="mt-4 rounded bg-[#24364B] px-4 py-2 text-xs font-semibold text-white"
          onClick={() => saveOffice.mutate()}
        >
          Save Step 1: Office Profile
        </button>
      </div>
    </div>
  );
}

function AuditTrailPage() {
  const eventsQuery = useQuery({
    queryKey: ['audit-events'],
    queryFn: () => apiRequest<AuditEvent[]>('/api/v1/audit/events?limit=50'),
  });

  return (
    <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
      <h2 className="text-base font-bold text-[#24364B]">Append-Only Audit Trail</h2>
      <div className="mt-3 overflow-x-auto">
        <table className="w-full text-left text-xs">
          <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
            <tr>
              <th className="px-3 py-2">Date</th>
              <th className="px-3 py-2">Module</th>
              <th className="px-3 py-2">Action</th>
              <th className="px-3 py-2">Actor</th>
              <th className="px-3 py-2">Summary</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-[#E2E5E9]">
            {(eventsQuery.data ?? []).map((ev) => (
              <tr key={ev.id}>
                <td className="px-3 py-2 font-mono">{ev.businessDate}</td>
                <td className="px-3 py-2 font-semibold">{ev.moduleName}</td>
                <td className="px-3 py-2">{ev.actionName}</td>
                <td className="px-3 py-2">{ev.actorUsername} ({ev.actorRole})</td>
                <td className="px-3 py-2">{ev.summary}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function AuthenticatedWorkspace() {
  const qc = useQueryClient();
  const meQuery = useQuery({
    queryKey: ['auth-me'],
    queryFn: () => apiRequest<AuthUser>('/api/v1/auth/me'),
  });

  const logoutMutation = useMutation({
    mutationFn: () => apiRequest('/api/v1/auth/logout', { method: 'POST' }),
    onSuccess: () => qc.invalidateQueries({ queryKey: ['auth-me'] }),
  });

  if (meQuery.isLoading) {
    return <div className="p-8 text-sm text-[#596375]">Loading office session...</div>;
  }

  if (meQuery.isError || !meQuery.data) {
    return <AuthGate onAuthenticated={() => qc.invalidateQueries({ queryKey: ['auth-me'] })} />;
  }

  return (
    <div className="min-h-screen bg-[#F7F7F5] text-[#20252B]">
      <header className="border-b border-[#E2E5E9] bg-white px-4 py-3 sm:px-6">
        <div className="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-2">
          <div>
            <h1 className="text-base font-bold text-[#24364B]">DiCoPro MPC — Local Cooperative Server</h1>
            <p className="text-xs text-[#596375]">
              Signed in: {meQuery.data.fullName} ({meQuery.data.role})
            </p>
          </div>
          <nav className="flex flex-wrap items-center gap-2 text-xs">
            <NavLink to="/" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Onboarding
            </NavLink>
            <NavLink to="/policies" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Policies
            </NavLink>
            <NavLink to="/accounting" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Accounting &amp; Treasury
            </NavLink>
            <NavLink to="/members" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Members
            </NavLink>
            <NavLink to="/capital" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              CBU &amp; Savings
            </NavLink>
            <NavLink to="/lending" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Lending
            </NavLink>
            <NavLink to="/commercial" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Commercial &amp; PDFs
            </NavLink>
            <NavLink to="/migration" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Migration &amp; Backups
            </NavLink>
            <NavLink to="/audit" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Audit Trail
            </NavLink>
            <button
              type="button"
              onClick={() => logoutMutation.mutate()}
              className="rounded border border-[#C9CFD7] px-3 py-1.5 font-semibold text-[#24364B]"
            >
              Sign Out
            </button>
          </nav>
        </div>
      </header>
      <main className="mx-auto max-w-7xl p-4 sm:p-6">
        <Routes>
          <Route path="/policies" element={<PolicyDashboardPage />} />
          <Route path="/accounting" element={<AccountingTreasuryPage />} />
          <Route path="/members" element={<MembershipPage />} />
          <Route path="/capital" element={<CapitalDepositsPage />} />
          <Route path="/lending" element={<LendingPage />} />
          <Route path="/commercial" element={<CommercialDocumentsPage />} />
          <Route path="/migration" element={<MigrationAndBackupsPage />} />
          <Route path="/audit" element={<AuditTrailPage />} />
          <Route path="*" element={<OnboardingSetupPage />} />
        </Routes>
      </main>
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
