import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest, getManilaBusinessDate } from '../../shared/apiClient';

interface MemberSummary {
  id: string;
  memberCode: string;
  fullName: string;
  membershipType: string;
  membershipStatus: string;
  dateJoined: string;
  municipality: string | null;
  province: string | null;
  maskedContactNumber: string | null;
  ncfrsRegistered: boolean;
  maskedNcfrsNumber: string | null;
  isCoconutFarmer: boolean;
  isRiceFarmer: boolean;
  farmAreaHectares: number | null;
}

interface MemberProfile {
  id: string;
  memberCode: string;
  fullName: string;
  address: string | null;
  contactNumber: string | null;
  ncfrsNumber: string | null;
  piiUnmasked: boolean;
}

export function MembershipPage() {
  const qc = useQueryClient();
  const [search, setSearch] = useState('');
  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [contactNumber, setContactNumber] = useState('09171234567');
  const [ncfrsNumber, setNcfrsNumber] = useState('RSBSA-07-001234');
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [piiReason, setPiiReason] = useState('');
  const [unmaskedProfile, setUnmaskedProfile] = useState<MemberProfile | null>(null);
  const [statusMessage, setStatusMessage] = useState<string | null>(null);

  const membersQuery = useQuery({
    queryKey: ['members', search],
    queryFn: () =>
      apiRequest<MemberSummary[]>(`/api/v1/members?limit=200${search ? `&search=${encodeURIComponent(search)}` : ''}`),
  });

  const registerMutation = useMutation({
    mutationFn: () =>
      apiRequest<MemberSummary>('/api/v1/members', {
        method: 'POST',
        body: JSON.stringify({
          firstName,
          lastName,
          membershipType: 'REGULAR',
          membershipStatus: 'ACTIVE',
          dateJoined: getManilaBusinessDate(),
          municipality: 'Dimiao',
          province: 'Bohol',
          contactNumber,
          ncfrsRegistered: Boolean(ncfrsNumber),
          ncfrsNumber: ncfrsNumber || null,
          isCoconutFarmer: true,
          isRiceFarmer: false,
          farmAreaHectares: 2.5,
        }),
      }),
    onSuccess: (created) => {
      qc.invalidateQueries({ queryKey: ['members'] });
      setFirstName('');
      setLastName('');
      setStatusMessage(`Registered member ${created.memberCode} (${created.fullName}).`);
    },
    onError: (err: Error) => setStatusMessage(err.message),
  });

  const revealPiiMutation = useMutation({
    mutationFn: () =>
      apiRequest<MemberProfile>(`/api/v1/members/${selectedId}/reveal-pii`, {
        method: 'POST',
        body: JSON.stringify({ reason: piiReason }),
      }),
    onSuccess: (profile) => {
      setUnmaskedProfile(profile);
      setStatusMessage(`RA 10173 PII access logged for ${profile.memberCode}.`);
    },
    onError: (err: Error) => setStatusMessage(err.message),
  });

  return (
    <div className="space-y-4">
      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <h2 className="text-base font-bold text-[#24364B]">Member Registry &amp; RA 10173 Privacy Controls</h2>
        <p className="mt-1 text-xs text-[#596375]">
          Contact numbers and NCFRS/RSBSA identifiers are masked by default. Viewing unmasked PII requires authorized roles and writes an append-only audit log entry.
        </p>

        {statusMessage ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{statusMessage}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-5">
          <input
            aria-label="First name"
            placeholder="First name"
            className="rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
            value={firstName}
            onChange={(e) => setFirstName(e.target.value)}
          />
          <input
            aria-label="Last name"
            placeholder="Last name"
            className="rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
            value={lastName}
            onChange={(e) => setLastName(e.target.value)}
          />
          <input
            aria-label="Contact number"
            placeholder="Contact no."
            className="rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
            value={contactNumber}
            onChange={(e) => setContactNumber(e.target.value)}
          />
          <input
            aria-label="NCFRS number"
            placeholder="NCFRS / RSBSA No."
            className="rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
            value={ncfrsNumber}
            onChange={(e) => setNcfrsNumber(e.target.value)}
          />
          <button
            type="button"
            className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white"
            onClick={() => registerMutation.mutate()}
          >
            Register Member
          </button>
        </div>

        <div className="mt-4 flex items-center justify-between gap-2">
          <input
            aria-label="Search members"
            placeholder="Search by Member ID or Name..."
            className="w-full max-w-sm rounded border border-[#C9CFD7] px-3 py-1.5 text-xs"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
          <span className="text-xs text-[#596375]">{(membersQuery.data ?? []).length} members shown</span>
        </div>

        <div className="mt-3 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-3 py-2">Member ID</th>
                <th className="px-3 py-2">Full Name</th>
                <th className="px-3 py-2">Type / Status</th>
                <th className="px-3 py-2">Contact (Masked)</th>
                <th className="px-3 py-2">NCFRS (Masked)</th>
                <th className="px-3 py-2">Profile</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9]">
              {(membersQuery.data ?? []).map((m) => (
                <tr key={m.id}>
                  <td className="px-3 py-2 font-mono font-semibold text-[#24364B]">{m.memberCode}</td>
                  <td className="px-3 py-2">{m.fullName}</td>
                  <td className="px-3 py-2">{m.membershipType} / {m.membershipStatus}</td>
                  <td className="px-3 py-2 font-mono">{m.maskedContactNumber ?? '—'}</td>
                  <td className="px-3 py-2 font-mono">{m.maskedNcfrsNumber ?? '—'}</td>
                  <td className="px-3 py-2">
                    <button
                      type="button"
                      className="rounded border border-[#C9CFD7] px-2 py-0.5 text-[11px] font-semibold"
                      onClick={() => {
                        setSelectedId(m.id);
                        setUnmaskedProfile(null);
                      }}
                    >
                      Inspect PII
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        {selectedId ? (
          <div className="mt-4 rounded border border-[#E2E5E9] bg-[#F7F7F5] p-4">
            <h3 className="text-xs font-bold uppercase text-[#24364B]">Audited PII Reveal (RA 10173)</h3>
            <div className="mt-2 flex flex-wrap gap-2">
              <input
                aria-label="PII access reason"
                placeholder="Business reason (e.g., Loan credit verification)"
                className="min-w-[260px] flex-1 rounded border border-[#C9CFD7] bg-white px-3 py-1.5 text-xs"
                value={piiReason}
                onChange={(e) => setPiiReason(e.target.value)}
              />
              <button
                type="button"
                className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white"
                onClick={() => revealPiiMutation.mutate()}
              >
                Reveal Unmasked PII
              </button>
            </div>
            {unmaskedProfile ? (
              <div className="mt-3 grid grid-cols-1 gap-2 rounded border border-[#E2E5E9] bg-white p-3 text-xs sm:grid-cols-3">
                <div><span className="font-semibold">Member:</span> {unmaskedProfile.memberCode} — {unmaskedProfile.fullName}</div>
                <div><span className="font-semibold">Contact:</span> {unmaskedProfile.contactNumber ?? '—'}</div>
                <div><span className="font-semibold">NCFRS:</span> {unmaskedProfile.ncfrsNumber ?? '—'}</div>
              </div>
            ) : null}
          </div>
        ) : null}
      </div>
    </div>
  );
}
