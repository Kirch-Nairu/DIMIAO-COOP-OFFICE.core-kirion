import { useEffect, useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { KeyRound, ShieldCheck, ShieldOff } from 'lucide-react';
import QRCode from 'qrcode';
import { apiRequest } from '../../shared/apiClient';
import { NoticeBanner, StatusBadge } from '../../shared/components';

interface MfaSetupResponse {
  secretBase32: string;
  otpAuthUri: string;
  recoveryCodes: string[];
}

export function SecurityMfaPage({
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
  const [qrDataUrl, setQrDataUrl] = useState<string | null>(null);
  const [verifyCode, setVerifyCode] = useState('');
  const [disablePassword, setDisablePassword] = useState('');
  const [disableCode, setDisableCode] = useState('');
  const [disableUseRecovery, setDisableUseRecovery] = useState(false);
  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  useEffect(() => {
    let active = true;
    if (!setupData?.otpAuthUri) {
      setQrDataUrl(null);
      return;
    }

    QRCode.toDataURL(setupData.otpAuthUri, {
      width: 220,
      margin: 2,
      color: { dark: '#1E3A5F', light: '#FFFFFF' },
    })
      .then((dataUrl) => {
        if (active) setQrDataUrl(dataUrl);
      })
      .catch(() => {
        if (active) setQrDataUrl(null);
      });

    return () => {
      active = false;
    };
  }, [setupData?.otpAuthUri]);

  const changePwd = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/auth/change-password', {
        method: 'POST',
        body: JSON.stringify({ currentPassword, newPassword }),
      }),
    onSuccess: () => {
      setCurrentPassword('');
      setNewPassword('');
      setNotice({ tone: 'success', text: 'Your staff password has been updated.' });
      onPasswordChanged?.();
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const beginMfa = useMutation({
    mutationFn: () => {
      if (!mfaPassword) {
        return Promise.reject(new Error('Enter your current password to begin offline authenticator setup.'));
      }
      return apiRequest<MfaSetupResponse>('/api/v1/auth/mfa/setup', {
        method: 'POST',
        body: JSON.stringify({ currentPassword: mfaPassword }),
      });
    },
    onSuccess: (data) => {
      setMfaPassword('');
      setSetupData(data);
      setNotice({
        tone: 'info',
        text: 'Scan the offline QR code with Google Authenticator (or type the Base32 key), save your 8 recovery codes offline, then enter the 6-digit code below.',
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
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
      setQrDataUrl(null);
      setNotice({ tone: 'success', text: 'Offline Google Authenticator (TOTP MFA) is now enabled on your account.' });
      onMfaStatusChanged?.();
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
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
      setNotice({ tone: 'success', text: 'Google Authenticator MFA has been disabled on your account.' });
      onMfaStatusChanged?.();
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">
            {hideMfaSection ? 'Password Change Required' : 'Account Security & Offline MFA'}
          </h2>
          <p className="text-xs text-[#596375]">
            {hideMfaSection
              ? 'Update your temporary initial password before accessing cooperative office operations.'
              : 'Manage your staff login password and offline RFC 6238 Google Authenticator two-factor protection.'}
          </p>
        </div>
        {onSignOut ? (
          <button
            type="button"
            onClick={onSignOut}
            className="rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#F4F5F7]"
          >
            Sign Out
          </button>
        ) : null}
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex items-center gap-2">
          <KeyRound className="h-4 w-4 text-[#1E3A5F]" />
          <h3 className="text-sm font-bold text-[#1E3A5F]">Update Staff Password</h3>
        </div>
        <div className="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-3">
          <div>
            <label htmlFor="sec-cur-pwd" className="block text-xs font-semibold text-[#20252B]">Current Password</label>
            <input
              id="sec-cur-pwd"
              type="password"
              placeholder="Enter current password"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
              value={currentPassword}
              onChange={(e) => setCurrentPassword(e.target.value)}
            />
          </div>
          <div>
            <label htmlFor="sec-new-pwd" className="block text-xs font-semibold text-[#20252B]">New Password (min 8 chars)</label>
            <input
              id="sec-new-pwd"
              type="password"
              placeholder="Choose a strong password"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-sm"
              value={newPassword}
              onChange={(e) => setNewPassword(e.target.value)}
            />
          </div>
          <div className="flex items-end">
            <button
              type="button"
              disabled={changePwd.isPending || !currentPassword || newPassword.length < 8}
              className="w-full rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
              onClick={() => changePwd.mutate()}
            >
              {changePwd.isPending ? 'Updating...' : 'Update Password'}
            </button>
          </div>
        </div>
      </section>

      {!hideMfaSection ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2">
              {mfaEnabled ? (
                <ShieldCheck className="h-4 w-4 text-emerald-700" />
              ) : (
                <ShieldOff className="h-4 w-4 text-amber-700" />
              )}
              <h3 className="text-sm font-bold text-[#1E3A5F]">Offline Google Authenticator (RFC 6238 TOTP)</h3>
            </div>
            <StatusBadge
              status={mfaEnabled ? 'ACTIVE' : 'DRAFT'}
              label={mfaEnabled ? 'MFA Enabled' : 'Not Enabled'}
              tone={mfaEnabled ? 'emerald' : 'amber'}
            />
          </div>
          <p className="mt-1 text-xs text-[#596375]">
            Works 100% offline on the local office LAN with Google Authenticator or any standard 6-digit TOTP app. Zero internet access required.
          </p>

          {mfaEnabled ? (
            <div className="mt-4 space-y-3 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className="text-xs font-bold text-[#1E3A5F]">Disable Two-Factor Authentication</span>
                <button
                  type="button"
                  className="text-xs font-semibold text-[#1E3A5F] underline"
                  onClick={() => {
                    setDisableUseRecovery((prev) => !prev);
                    setDisableCode('');
                  }}
                >
                  {disableUseRecovery ? 'Use 6-digit Authenticator code' : 'Use single-use recovery code'}
                </button>
              </div>
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                <input
                  type="password"
                  aria-label="Current password to disable MFA"
                  placeholder="Current password"
                  className="rounded border border-[#C9CFD7] bg-white px-3 py-2 text-xs"
                  value={disablePassword}
                  onChange={(e) => setDisablePassword(e.target.value)}
                />
                <input
                  aria-label={disableUseRecovery ? 'Single-use recovery code' : '6-digit TOTP code'}
                  placeholder={disableUseRecovery ? 'Recovery code (XXXXX-XXXXX)' : '6-digit code'}
                  className="rounded border border-[#C9CFD7] bg-white px-3 py-2 font-mono text-xs"
                  value={disableCode}
                  onChange={(e) => setDisableCode(e.target.value)}
                />
                <button
                  type="button"
                  disabled={disableMfa.isPending || !disablePassword || !disableCode.trim()}
                  className="rounded bg-rose-700 px-3 py-2 text-xs font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
                  onClick={() => disableMfa.mutate()}
                >
                  {disableMfa.isPending ? 'Disabling...' : 'Disable MFA'}
                </button>
              </div>
            </div>
          ) : (
            <div className="mt-4 space-y-4">
              <div className="flex flex-wrap items-center gap-2">
                <input
                  type="password"
                  aria-label="Confirm current password to start MFA setup"
                  placeholder="Confirm current password"
                  className="w-64 rounded border border-[#C9CFD7] px-3 py-2 text-xs"
                  value={mfaPassword}
                  onChange={(e) => setMfaPassword(e.target.value)}
                />
                <button
                  type="button"
                  disabled={beginMfa.isPending || !mfaPassword}
                  className="rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
                  onClick={() => beginMfa.mutate()}
                >
                  {beginMfa.isPending ? 'Generating Secret...' : 'Set Up Google Authenticator'}
                </button>
              </div>

              {setupData ? (
                <div className="grid grid-cols-1 gap-5 rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-4 md:grid-cols-[240px_1fr]">
                  <div className="flex flex-col items-center justify-center rounded-md border border-[#E2E5E9] bg-white p-3">
                    {qrDataUrl ? (
                      <img
                        src={qrDataUrl}
                        alt="Offline Google Authenticator QR Code"
                        className="h-[208px] w-[208px]"
                      />
                    ) : (
                      <div className="flex h-[208px] w-[208px] items-center justify-center text-xs text-[#596375]">
                        Generating QR code...
                      </div>
                    )}
                    <span className="mt-2 text-[11px] font-medium text-[#596375]">
                      Scan with Google Authenticator (Offline)
                    </span>
                  </div>

                  <div className="space-y-3 text-xs">
                    <div>
                      <p className="font-semibold text-[#20252B]">Manual Setup Key (Base32)</p>
                      <code className="mt-1 inline-block rounded border border-[#E2E5E9] bg-white px-2.5 py-1 font-mono text-sm font-bold tracking-wider text-[#1E3A5F]">
                        {setupData.secretBase32}
                      </code>
                    </div>

                    <div>
                      <p className="font-semibold text-[#20252B]">
                        8 Single-Use Recovery Codes (Print or Write Down Offline)
                      </p>
                      <div className="mt-1.5 grid grid-cols-2 gap-1.5 font-mono sm:grid-cols-4">
                        {setupData.recoveryCodes.map((c) => (
                          <span key={c} className="rounded border border-[#E2E5E9] bg-white px-2 py-1 text-center font-semibold text-[#20252B]">
                            {c}
                          </span>
                        ))}
                      </div>
                    </div>

                    <div className="border-t border-[#E2E5E9] pt-3">
                      <label htmlFor="mfa-verify-input" className="block font-semibold text-[#20252B]">
                        Confirm Enrollment: Enter 6-Digit Code from App
                      </label>
                      <div className="mt-1.5 flex flex-wrap gap-2">
                        <input
                          id="mfa-verify-input"
                          inputMode="numeric"
                          maxLength={6}
                          placeholder="123456"
                          className="w-40 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 font-mono text-sm tracking-widest"
                          value={verifyCode}
                          onChange={(e) => setVerifyCode(e.target.value)}
                        />
                        <button
                          type="button"
                          disabled={confirmMfa.isPending || verifyCode.trim().length < 6}
                          className="rounded bg-emerald-700 px-4 py-1.5 text-xs font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                          onClick={() => confirmMfa.mutate()}
                        >
                          {confirmMfa.isPending ? 'Verifying...' : 'Verify & Enable MFA'}
                        </button>
                      </div>
                    </div>
                  </div>
                </div>
              ) : null}
            </div>
          )}
        </section>
      ) : null}
    </div>
  );
}
