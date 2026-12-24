import { useState } from 'react';
import { QueryClient, QueryClientProvider, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { BrowserRouter, NavLink, Route, Routes } from 'react-router-dom';
import { ApiClientError, apiRequest } from '../shared/apiClient';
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
  mustChangePassword?: boolean;
  mfaEnabled?: boolean;
}

interface MfaSetupResponse {
  secretBase32: string;
  otpAuthUri: string;
  recoveryCodes: string[];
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
          username,
          password,
          totpCode: mfaChallenge && !useRecoveryCode && totpCode.trim() ? totpCode.trim() : null,
          recoveryCode: mfaChallenge && useRecoveryCode && recoveryCode.trim() ? recoveryCode.trim() : null,
        }),
      }),
    onSuccess: () => {
      setError(null);
      setMfaChallenge(false);
      setUseRecoveryCode(false);
      setTotpCode('');
      setRecoveryCode('');
      onAuthenticated();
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

          {mfaChallenge ? (
            <div className="space-y-2">
              <div className="flex items-center justify-between">
                <label htmlFor={useRecoveryCode ? 'auth-recovery' : 'auth-totp'} className="block text-xs font-semibold text-[#20252B]">
                  {useRecoveryCode ? 'Single-Use Recovery Code' : 'Google Authenticator 6-Digit Code'}
                </label>
                <button
                  type="button"
                  className="text-xs font-semibold text-[#315E91] underline"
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
                  className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 font-mono text-sm uppercase tracking-wider"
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
                  className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 font-mono text-sm tracking-widest"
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

function SecurityMfaPage({
  mfaEnabled = false,
  hideMfaSection = false,
  onPasswordChanged,
  onMfaStatusChanged,
  onSignOut,
}: {
  mfaEnabled?: boolean;
  hideMfaSection?: boolean;
  onPasswordChanged?: () => void;
  onMfaStatusChanged?: () => void;
  onSignOut?: () => void;
}) {
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [mfaPassword, setMfaPassword] = useState('');
  const [setupData, setSetupData] = useState<MfaSetupResponse | null>(null);
  const [verifyCode, setVerifyCode] = useState('');
  const [disablePassword, setDisablePassword] = useState('');
  const [disableCode, setDisableCode] = useState('');
  const [disableUseRecovery, setDisableUseRecovery] = useState(false);
  const [status, setStatus] = useState<string | null>(null);

  const changePwd = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/auth/change-password', {
        method: 'POST',
        body: JSON.stringify({ currentPassword, newPassword }),
      }),
    onSuccess: () => {
      setCurrentPassword('');
      setNewPassword('');
      setStatus('Password updated successfully.');
      onPasswordChanged?.();
    },
    onError: (e: Error) => setStatus(e.message),
  });

  const beginMfa = useMutation({
    mutationFn: () => {
      if (!mfaPassword) return Promise.reject(new Error('Enter your current password to begin MFA enrollment.'));
      return apiRequest<MfaSetupResponse>('/api/v1/auth/mfa/setup', {
        method: 'POST',
        body: JSON.stringify({ currentPassword: mfaPassword }),
      });
    },
    onSuccess: (data) => {
      setMfaPassword('');
      setSetupData(data);
      setStatus('Add the Base32 secret or otpauth URI to Google Authenticator, then enter a 6-digit code below to activate.');
    },
    onError: (e: Error) => setStatus(e.message),
  });

  const confirmMfa = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/auth/mfa/verify', {
        method: 'POST',
        body: JSON.stringify({ totpCode: verifyCode }),
      }),
    onSuccess: () => {
      setVerifyCode('');
      setSetupData(null);
      setStatus('Offline Google Authenticator TOTP MFA is now ENABLED on your account.');
      onMfaStatusChanged?.();
    },
    onError: (e: Error) => setStatus(e.message),
  });

  const disableMfa = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/auth/mfa/disable', {
        method: 'POST',
        body: JSON.stringify({
          currentPassword: disablePassword,
          totpCode: !disableUseRecovery && disableCode.trim() ? disableCode.trim() : null,
          recoveryCode: disableUseRecovery && disableCode.trim() ? disableCode.trim() : null,
        }),
      }),
    onSuccess: () => {
      setDisablePassword('');
      setDisableCode('');
      setStatus('TOTP MFA has been disabled on your account.');
      onMfaStatusChanged?.();
    },
    onError: (e: Error) => setStatus(e.message),
  });

  return (
    <div className="space-y-4">
      <section className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="text-base font-bold text-[#24364B]">
            {hideMfaSection
              ? 'Password Update Required Before Continuing'
              : 'Account Security: Password & Offline Google Authenticator (TOTP)'}
          </h2>
          {onSignOut ? (
            <button
              type="button"
              onClick={onSignOut}
              className="rounded border border-[#C9CFD7] px-3 py-1 text-xs font-semibold text-[#24364B]"
            >
              Sign Out
            </button>
          ) : null}
        </div>
        {status ? <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{status}</div> : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-3">
          <input type="password" aria-label="Current password" placeholder="Current password" className="rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={currentPassword} onChange={(e) => setCurrentPassword(e.target.value)} />
          <input type="password" aria-label="New password" placeholder="New password (min 8 chars)" className="rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={newPassword} onChange={(e) => setNewPassword(e.target.value)} />
          <button type="button" disabled={changePwd.isPending} className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50" onClick={() => changePwd.mutate()}>
            Update Password
          </button>
        </div>

        {!hideMfaSection ? (
          <div className="mt-6 border-t border-[#E2E5E9] pt-4">
            <div className="flex items-center gap-2 text-xs">
              <span className="font-semibold text-[#20252B]">Offline TOTP MFA Status:</span>
              <span className="rounded border border-[#C0D4EA] bg-[#EEF4FA] px-2 py-0.5 font-mono font-semibold text-[#244A75]">
                {mfaEnabled ? 'ENABLED' : 'NOT ENABLED'}
              </span>
            </div>

            {mfaEnabled ? (
              <div className="mt-3 space-y-2 rounded border border-[#E2E5E9] bg-[#F7F7F5] p-3 text-xs">
                <div className="flex items-center justify-between">
                  <span className="font-semibold text-[#20252B]">Disable Google Authenticator MFA</span>
                  <button
                    type="button"
                    className="font-semibold text-[#315E91] underline"
                    onClick={() => {
                      setDisableUseRecovery((prev) => !prev);
                      setDisableCode('');
                    }}
                  >
                    {disableUseRecovery ? 'Use 6-digit TOTP code' : 'Use recovery code'}
                  </button>
                </div>
                <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
                  <input
                    type="password"
                    aria-label="Current password to disable MFA"
                    placeholder="Current password"
                    className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs"
                    value={disablePassword}
                    onChange={(e) => setDisablePassword(e.target.value)}
                  />
                  <input
                    aria-label={disableUseRecovery ? 'Single-use recovery code' : '6-digit TOTP code'}
                    placeholder={disableUseRecovery ? 'Recovery code (XXXXX-XXXXX)' : '6-digit TOTP code'}
                    className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 font-mono text-xs"
                    value={disableCode}
                    onChange={(e) => setDisableCode(e.target.value)}
                  />
                  <button
                    type="button"
                    disabled={disableMfa.isPending || !disablePassword || !disableCode.trim()}
                    className="rounded bg-[#B54747] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50"
                    onClick={() => disableMfa.mutate()}
                  >
                    Disable MFA
                  </button>
                </div>
              </div>
            ) : (
              <div className="mt-3 space-y-3">
                <div className="flex flex-wrap gap-2">
                  <input
                    type="password"
                    aria-label="Current password for MFA setup"
                    placeholder="Confirm current password"
                    className="rounded border border-[#C9CFD7] px-3 py-1.5 text-xs"
                    value={mfaPassword}
                    onChange={(e) => setMfaPassword(e.target.value)}
                  />
                  <button
                    type="button"
                    disabled={beginMfa.isPending || !mfaPassword}
                    className="rounded border border-[#24364B] px-3 py-1.5 text-xs font-semibold text-[#24364B] disabled:opacity-50"
                    onClick={() => beginMfa.mutate()}
                  >
                    Set Up Google Authenticator (Offline RFC 6238 TOTP)
                  </button>
                </div>

                {setupData ? (
                  <div className="space-y-2 rounded border border-[#E2E5E9] bg-[#F7F7F5] p-3 text-xs">
                    <div><span className="font-semibold">Manual Setup Key (Base32):</span> <code className="font-mono font-bold text-[#24364B]">{setupData.secretBase32}</code></div>
                    <div className="break-all"><span className="font-semibold">Authenticator URI:</span> <code className="font-mono text-[11px]">{setupData.otpAuthUri}</code></div>
                    <div>
                      <span className="font-semibold">One-Time Recovery Codes (Store Offline):</span>
                      <div className="mt-1 grid grid-cols-2 gap-1 font-mono sm:grid-cols-4">
                        {setupData.recoveryCodes.map((c) => <span key={c} className="rounded border border-[#E2E5E9] bg-white px-2 py-0.5">{c}</span>)}
                      </div>
                    </div>
                    <div className="mt-2 flex gap-2">
                      <input aria-label="6-digit verification code" maxLength={6} placeholder="6-digit TOTP code" className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1 font-mono text-xs" value={verifyCode} onChange={(e) => setVerifyCode(e.target.value)} />
                      <button type="button" disabled={confirmMfa.isPending} className="rounded bg-[#315E91] px-3 py-1 text-xs font-semibold text-white disabled:opacity-50" onClick={() => confirmMfa.mutate()}>
                        Verify &amp; Enable MFA
                      </button>
                    </div>
                  </div>
                ) : null}
              </div>
            )}
          </div>
        ) : null}
      </section>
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
    onSuccess: () => {
      // Wipe all cached PII & financial queries on shared office workstations upon sign-out
      qc.clear();
      qc.invalidateQueries({ queryKey: ['auth-me'] });
    },
  });

  if (meQuery.isLoading) {
    return <div className="p-8 text-sm text-[#596375]">Loading office session...</div>;
  }

  if (meQuery.isError || !meQuery.data) {
    return <AuthGate onAuthenticated={() => { qc.clear(); qc.invalidateQueries({ queryKey: ['auth-me'] }); }} />;
  }

  if (meQuery.data.mustChangePassword) {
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
            <NavLink to="/security" className="rounded border border-[#E2E5E9] px-3 py-1.5 font-medium">
              Security &amp; MFA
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
          <Route
            path="/security"
            element={
              <SecurityMfaPage
                mfaEnabled={Boolean(meQuery.data.mfaEnabled)}
                onMfaStatusChanged={() => qc.invalidateQueries({ queryKey: ['auth-me'] })}
              />
            }
          />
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
