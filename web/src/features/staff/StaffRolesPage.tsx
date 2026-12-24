import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ShieldCheck, UserPlus, Users } from 'lucide-react';
import { apiRequest } from '../../shared/apiClient';
import { EmptyState, NoticeBanner, StatusBadge } from '../../shared/components';
import { ALL_ROLES, formatRoleLabel } from '../../shared/coopLabels';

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

export function StaffRolesPage() {
  const qc = useQueryClient();
  const [username, setUsername] = useState('');
  const [fullName, setFullName] = useState('');
  const [password, setPassword] = useState('');
  const [role, setRole] = useState('Cashier');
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

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-lg font-bold text-[#1E3A5F]">Staff Accounts &amp; Role Separation</h2>
        <p className="text-xs text-[#596375]">
          Manage local cooperative staff accounts, enforce maker-checker role separation, and verify offline Google Authenticator MFA enrollment.
        </p>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Create Staff Account */}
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
              {ALL_ROLES.map((r) => (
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

      {/* Live Staff Roster */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex items-center gap-2">
          <Users className="h-4 w-4 text-[#1E3A5F]" />
          <h3 className="text-sm font-bold text-[#1E3A5F]">Active Staff Roster ({(usersQuery.data ?? []).length})</h3>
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
                          <StatusBadge status="INACTIVE" />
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
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
