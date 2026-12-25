import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { KeyRound, ShieldCheck, ShieldOff, Unlock, UserCog, UserPlus, Users } from 'lucide-react';
import { apiRequest } from '../../shared/apiClient';
import { EmptyState, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';
import { ALL_ROLES, formatRoleLabel, hasRole, ROLES } from '../../shared/coopLabels';

interface StaffUser {
  id: string;
  username: string;
  fullName: string;
  role: string;
  isActive: boolean;
  mustChangePassword: boolean;
  mfaEnabled: boolean;
  failedLoginCount: number;
  lockedUntilUtc: string | null;
  createdAtUtc: string;
}

export function StaffRolesPage({ userRole, currentUsername }: { userRole: string; currentUsername?: string }) {
  const qc = useQueryClient();
  const canManage = hasRole(userRole, [ROLES.BranchHead, ROLES.SystemAdmin]);
  const isSystemAdmin = hasRole(userRole, [ROLES.SystemAdmin]);
  const assignableRoles = isSystemAdmin ? ALL_ROLES : ALL_ROLES.filter((r) => r !== ROLES.SystemAdmin);

  const [username, setUsername] = useState('');
  const [fullName, setFullName] = useState('');
  const [password, setPassword] = useState('');
  const [role, setRole] = useState('Cashier');

  // Edit staff modal
  const [editTarget, setEditTarget] = useState<StaffUser | null>(null);
  const [editFullName, setEditFullName] = useState('');
  const [editRole, setEditRole] = useState('Cashier');
  const [editActive, setEditActive] = useState(true);

  // Reset password modal
  const [resetPwdTarget, setResetPwdTarget] = useState<StaffUser | null>(null);
  const [tempPassword, setTempPassword] = useState('');

  // Admin MFA reset modal
  const [resetMfaTarget, setResetMfaTarget] = useState<StaffUser | null>(null);
  const [mfaResetReason, setMfaResetReason] = useState('');

  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const usersQuery = useQuery({
    queryKey: ['platform-users'],
    queryFn: () => apiRequest<StaffUser[]>('/api/v1/platform/users'),
  });

  const createStaffMutation = useMutation({
    mutationFn: () =>
      apiRequest<StaffUser>('/api/v1/platform/users', {
        method: 'POST',
        body: JSON.stringify({
          username: username.trim().toLowerCase(),
          fullName: fullName.trim(),
          password,
          role,
        }),
      }),
    onSuccess: (created) => {
      setUsername('');
      setFullName('');
      setPassword('');
      qc.invalidateQueries({ queryKey: ['platform-users'] });
      setNotice({
        tone: 'success',
        text: `Created staff account '${created.username}' (${formatRoleLabel(created.role)}). Staff will be required to rotate their temporary password on first sign-in.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const updateStaffMutation = useMutation({
    mutationFn: () => {
      if (!editTarget) return Promise.reject(new Error('No staff member selected.'));
      return apiRequest<StaffUser>(`/api/v1/platform/users/${editTarget.id}`, {
        method: 'PUT',
        body: JSON.stringify({
          fullName: editFullName.trim(),
          role: editRole,
          isActive: editActive,
        }),
      });
    },
    onSuccess: (updated) => {
      setEditTarget(null);
      qc.invalidateQueries({ queryKey: ['platform-users'] });
      setNotice({
        tone: 'success',
        text: `Updated '${updated.username}' (${formatRoleLabel(updated.role)} · ${updated.isActive ? 'Active' : 'Deactivated — sessions revoked'}).`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const unlockMutation = useMutation({
    mutationFn: (id: string) => apiRequest<StaffUser>(`/api/v1/platform/users/${id}/unlock`, { method: 'POST' }),
    onSuccess: (u) => {
      qc.invalidateQueries({ queryKey: ['platform-users'] });
      setNotice({ tone: 'success', text: `Unlocked account '${u.username}' and cleared failed login attempts.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const resetPasswordMutation = useMutation({
    mutationFn: () => {
      if (!resetPwdTarget) return Promise.reject(new Error('No staff member selected.'));
      return apiRequest<StaffUser>(`/api/v1/platform/users/${resetPwdTarget.id}/reset-password`, {
        method: 'POST',
        body: JSON.stringify({ temporaryPassword: tempPassword }),
      });
    },
    onSuccess: (u) => {
      setResetPwdTarget(null);
      setTempPassword('');
      qc.invalidateQueries({ queryKey: ['platform-users'] });
      setNotice({
        tone: 'success',
        text: `Password reset for '${u.username}'. Active sessions revoked; mandatory password rotation enforced on next sign-in.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const resetMfaMutation = useMutation({
    mutationFn: () => {
      if (!resetMfaTarget) return Promise.reject(new Error('No staff member selected.'));
      return apiRequest<StaffUser>(`/api/v1/platform/users/${resetMfaTarget.id}/reset-mfa`, {
        method: 'POST',
        body: JSON.stringify({ reason: mfaResetReason.trim() }),
      });
    },
    onSuccess: (u) => {
      setResetMfaTarget(null);
      setMfaResetReason('');
      qc.invalidateQueries({ queryKey: ['platform-users'] });
      setNotice({
        tone: 'success',
        text: `Administrative MFA reset completed for '${u.username}' (audit logged, all active sessions revoked).`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-lg font-bold text-[#1E3A5F]">Staff Accounts &amp; Role Separation</h2>
        <p className="text-xs text-[#596375]">
          Manage local cooperative staff accounts, enforce maker-checker role separation, and handle account recovery (unlock, password reset, MFA reset).
        </p>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Create Staff Account */}
      {canManage ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex items-center gap-2">
            <UserPlus className="h-4 w-4 text-[#1E3A5F]" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">Provision New Staff Account</h3>
          </div>
          <p className="mt-0.5 text-xs text-[#596375]">
            New accounts automatically enforce mandatory password rotation on first login.
          </p>
          <div className="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
            <div>
              <label htmlFor="st-user" className="block text-xs font-semibold">Username *</label>
              <input id="st-user" placeholder="e.g. cashier_ana" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={username} onChange={(e) => setUsername(e.target.value)} />
            </div>
            <div>
              <label htmlFor="st-name" className="block text-xs font-semibold">Full Name *</label>
              <input id="st-name" placeholder="e.g. Ana Maria Reyes" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={fullName} onChange={(e) => setFullName(e.target.value)} />
            </div>
            <div>
              <label htmlFor="st-role" className="block text-xs font-semibold">Cooperative Role *</label>
              <select id="st-role" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={role} onChange={(e) => setRole(e.target.value)}>
                {assignableRoles.map((r) => (
                  <option key={r} value={r}>{formatRoleLabel(r)}</option>
                ))}
              </select>
            </div>
            <div>
              <label htmlFor="st-pwd" className="block text-xs font-semibold">Temporary Password (min 8 chars) *</label>
              <input id="st-pwd" type="password" placeholder="Set temporary password" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={password} onChange={(e) => setPassword(e.target.value)} />
            </div>
          </div>
          <button
            type="button"
            disabled={createStaffMutation.isPending || !username.trim() || !fullName.trim() || password.length < 8}
            onClick={() => createStaffMutation.mutate()}
            className="mt-4 rounded bg-[#1E3A5F] px-4 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
          >
            {createStaffMutation.isPending ? 'Creating Account...' : 'Create Staff Account'}
          </button>
        </section>
      ) : null}

      {/* Live Staff Roster */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex items-center gap-2">
          <Users className="h-4 w-4 text-[#1E3A5F]" />
          <h3 className="text-sm font-bold text-[#1E3A5F]">Staff Roster ({(usersQuery.data ?? []).length})</h3>
        </div>
        {(usersQuery.data ?? []).length === 0 ? (
          <div className="mt-3">
            <EmptyState title="No staff users found" description="Provision staff accounts above to enable dual-control operations." />
          </div>
        ) : (
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Staff Member</th>
                  <th className="px-3 py-2">Username</th>
                  <th className="px-3 py-2">Role</th>
                  <th className="px-3 py-2">Account Status</th>
                  <th className="px-3 py-2">Password State</th>
                  <th className="px-3 py-2">Offline TOTP MFA</th>
                  {canManage ? <th className="px-3 py-2 text-right">Recovery &amp; Actions</th> : null}
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(usersQuery.data ?? []).map((u) => {
                  const isLocked = Boolean(u.lockedUntilUtc && new Date(u.lockedUntilUtc) > new Date());
                  return (
                    <tr key={u.id}>
                      <td className="px-3 py-2.5 font-semibold text-[#20252B]">{u.fullName}</td>
                      <td className="px-3 py-2.5 font-mono text-[#1E3A5F]">{u.username}</td>
                      <td className="px-3 py-2.5">
                        <StatusBadge status="REGULAR" label={formatRoleLabel(u.role)} tone="navy" />
                      </td>
                      <td className="px-3 py-2.5">
                        {isLocked ? (
                          <StatusBadge status="LOCKED" label="Temporarily Locked" tone="rose" />
                        ) : u.isActive ? (
                          <StatusBadge status="ACTIVE" />
                        ) : (
                          <StatusBadge status="INACTIVE" label="Deactivated" />
                        )}
                      </td>
                      <td className="px-3 py-2.5">
                        {u.mustChangePassword ? (
                          <StatusBadge status="PENDING_APPROVAL" label="Must Rotate on Login" tone="amber" />
                        ) : (
                          <span className="text-[#596375]">Rotated</span>
                        )}
                      </td>
                      <td className="px-3 py-2.5">
                        {u.mfaEnabled ? (
                          <span className="inline-flex items-center gap-1 font-semibold text-emerald-700">
                            <ShieldCheck className="h-3.5 w-3.5" /> Enabled
                          </span>
                        ) : (
                          <span className="text-[#596375]">Not Enrolled</span>
                        )}
                      </td>
                      {canManage ? (
                        <td className="px-3 py-2.5 text-right whitespace-nowrap">
                          {u.role === ROLES.SystemAdmin && !isSystemAdmin ? (
                            <span className="text-[11px] text-[#596375]">System Admin Protected</span>
                          ) : (
                          <div className="inline-flex flex-wrap justify-end gap-1.5">
                            <button
                              type="button"
                              onClick={() => {
                                setEditTarget(u);
                                setEditFullName(u.fullName);
                                setEditRole(u.role);
                                setEditActive(u.isActive);
                              }}
                              className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
                            >
                              <UserCog className="h-3 w-3" /> Edit
                            </button>
                            {isLocked || u.failedLoginCount > 0 ? (
                              <button
                                type="button"
                                disabled={unlockMutation.isPending}
                                onClick={() => unlockMutation.mutate(u.id)}
                                className="inline-flex items-center gap-1 rounded bg-emerald-700 px-2 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
                              >
                                <Unlock className="h-3 w-3" /> Unlock
                              </button>
                            ) : null}
                            {u.username !== currentUsername ? (
                              <button
                                type="button"
                                onClick={() => {
                                  setResetPwdTarget(u);
                                  setTempPassword('');
                                }}
                                className="inline-flex items-center gap-1 rounded border border-amber-700 px-2 py-1 text-[11px] font-semibold text-amber-800 hover:bg-amber-50"
                              >
                                <KeyRound className="h-3 w-3" /> Reset Pwd
                              </button>
                            ) : null}
                            {u.mfaEnabled && u.username !== currentUsername ? (
                              <button
                                type="button"
                                onClick={() => {
                                  setResetMfaTarget(u);
                                  setMfaResetReason('');
                                }}
                                className="inline-flex items-center gap-1 rounded border border-rose-700 px-2 py-1 text-[11px] font-semibold text-rose-800 hover:bg-rose-50"
                              >
                                <ShieldOff className="h-3 w-3" /> Reset MFA
                              </button>
                            ) : null}
                          </div>
                          )}
                        </td>
                      ) : null}
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {/* Edit Staff Modal */}
      <ModalDialog
        open={Boolean(editTarget)}
        title={editTarget ? `Edit Staff Account — ${editTarget.username}` : 'Edit Staff'}
        subtitle="Changing role or deactivating immediately revokes all active sessions for this user."
        onClose={() => setEditTarget(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="ed-st-name" className="block font-semibold">Full Name *</label>
            <input id="ed-st-name" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={editFullName} onChange={(e) => setEditFullName(e.target.value)} />
          </div>
          <div>
            <label htmlFor="ed-st-role" className="block font-semibold">Role *</label>
            <select
              id="ed-st-role"
              disabled={editTarget?.username === currentUsername}
              className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 disabled:bg-[#F4F5F7]"
              value={editRole}
              onChange={(e) => setEditRole(e.target.value)}
            >
              {assignableRoles.map((r) => (
                <option key={r} value={r}>{formatRoleLabel(r)}</option>
              ))}
            </select>
          </div>
          <label className="flex items-center gap-2 font-medium">
            <input
              type="checkbox"
              disabled={editTarget?.username === currentUsername}
              checked={editActive}
              onChange={(e) => setEditActive(e.target.checked)}
            />
            Account Active (uncheck to deactivate &amp; revoke sessions immediately)
          </label>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setEditTarget(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button
              type="button"
              disabled={updateStaffMutation.isPending || !editFullName.trim()}
              onClick={() => updateStaffMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {updateStaffMutation.isPending ? 'Saving...' : 'Save Changes'}
            </button>
          </div>
        </div>
      </ModalDialog>

      {/* Reset Password Modal */}
      <ModalDialog
        open={Boolean(resetPwdTarget)}
        title={resetPwdTarget ? `Reset Password — ${resetPwdTarget.username}` : 'Reset Password'}
        subtitle="Sets a temporary password, enforces password rotation on next login, and revokes active sessions."
        onClose={() => setResetPwdTarget(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="rp-pwd" className="block font-semibold">Temporary Password (min 8 characters) *</label>
            <input id="rp-pwd" type="password" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={tempPassword} onChange={(e) => setTempPassword(e.target.value)} />
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setResetPwdTarget(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button
              type="button"
              disabled={resetPasswordMutation.isPending || tempPassword.length < 8}
              onClick={() => resetPasswordMutation.mutate()}
              className="rounded bg-amber-700 px-4 py-1.5 font-semibold text-white hover:bg-amber-800 disabled:opacity-50"
            >
              {resetPasswordMutation.isPending ? 'Resetting...' : 'Set Temporary Password'}
            </button>
          </div>
        </div>
      </ModalDialog>

      {/* Admin MFA Reset Modal */}
      <ModalDialog
        open={Boolean(resetMfaTarget)}
        title={resetMfaTarget ? `Admin MFA Reset — ${resetMfaTarget.username}` : 'Reset MFA'}
        subtitle="Use only when staff lost both authenticator phone and recovery codes. Audited and revokes all active sessions."
        onClose={() => setResetMfaTarget(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="rmfa-reason" className="block font-semibold">Documented Reason (min 4 characters) *</label>
            <input
              id="rmfa-reason"
              placeholder="e.g. Lost office phone and printed recovery codes; verified in person"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5"
              value={mfaResetReason}
              onChange={(e) => setMfaResetReason(e.target.value)}
            />
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setResetMfaTarget(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button
              type="button"
              disabled={resetMfaMutation.isPending || mfaResetReason.trim().length < 4}
              onClick={() => resetMfaMutation.mutate()}
              className="rounded bg-rose-700 px-4 py-1.5 font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
            >
              {resetMfaMutation.isPending ? 'Resetting MFA...' : 'Confirm Admin MFA Reset'}
            </button>
          </div>
        </div>
      </ModalDialog>
    </div>
  );
}
