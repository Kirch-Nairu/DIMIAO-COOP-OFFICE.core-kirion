import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Award, ChevronLeft, ChevronRight, FileText, Lock, Pencil, Search, Sprout, Unlock, UserPlus } from 'lucide-react';
import { apiRequest, apiRequestPaged, downloadPdfBlob, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, ModalDialog, NoticeBanner, SlideOverDrawer, StatusBadge } from '../../shared/components';
import { formatLoanProduct, formatRoleLabel, hasRole, ROLES } from '../../shared/coopLabels';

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
  firstName: string;
  middleName: string | null;
  lastName: string;
  fullName: string;
  membershipType: string;
  membershipStatus: string;
  dateJoined: string;
  birthdate: string | null;
  sex: string | null;
  civilStatus: string | null;
  address: string | null;
  municipality: string | null;
  province: string | null;
  contactNumber: string | null;
  email: string | null;
  ncfrsRegistered: boolean;
  ncfrsNumber: string | null;
  isCoconutFarmer: boolean;
  isRiceFarmer: boolean;
  farmAreaHectares: number | null;
  farmLocation: string | null;
  emergencyContact: string | null;
  emergencyContactNo: string | null;
  occupation: string | null;
  spouseNextOfKin: string | null;
  piiUnmasked: boolean;
  remarks: string | null;
}

interface CapitalAccount {
  id: string;
  accountType: string;
  currentBalance: number;
}

interface LoanSummary {
  id: string;
  loanNo: string;
  productCode: string;
  principalAmount: number;
  remainingPrincipal: number;
  status: string;
}

interface MemberPatronageSummary {
  commercialPurchasesTotal: number;
  openTradeArBalance: number;
  loanInterestPaidIncluded: number;
  totalPatronageBase: number;
}

interface MigsAdvisory {
  isGoodStanding: boolean;
  statusLabel: string;
  seminarsAttendedCurrentYear: number;
  evaluatedCbuBalance: number;
  evaluatedPastDueDays: number;
  findings: string[];
}

interface SeminarRecord {
  id: string;
  seminarTitle: string;
  seminarCategory: string;
  seminarDate: string;
  dateTo: string | null;
  hours: number;
  venue: string | null;
  organizer: string | null;
  certificateIssued: boolean;
  certificateRef: string | null;
  remarks: string | null;
}

interface MemberActivity {
  id: string;
  activityDate: string;
  activityType: string;
  description: string;
  roleParticipation: string | null;
  hoursQuantity: number | null;
  organizerUnit: string | null;
  evidenceRef: string | null;
  remarks: string | null;
}

export function MembershipPage({
  userRole,
  currentUserFullName,
  currentUsername,
}: {
  userRole: string;
  currentUserFullName?: string;
  currentUsername?: string;
}) {
  const qc = useQueryClient();
  const [search, setSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [page, setPage] = useState(1);
  const pageSize = 25;
  const [showRegister, setShowRegister] = useState(false);

  // Registration form fields (clean placeholders, zero pre-filled fake defaults)
  const [firstName, setFirstName] = useState('');
  const [middleName, setMiddleName] = useState('');
  const [lastName, setLastName] = useState('');
  const [membershipType, setMembershipType] = useState('REGULAR');
  const [dateJoined, setDateJoined] = useState(getManilaBusinessDate());
  const [birthdate, setBirthdate] = useState('');
  const [sex, setSex] = useState('');
  const [civilStatus, setCivilStatus] = useState('');
  const [address, setAddress] = useState('');
  const [municipality, setMunicipality] = useState('');
  const [province, setProvince] = useState('');
  const [contactNumber, setContactNumber] = useState('');
  const [email, setEmail] = useState('');
  const [ncfrsRegistered, setNcfrsRegistered] = useState(false);
  const [ncfrsNumber, setNcfrsNumber] = useState('');
  const [isCoconutFarmer, setIsCoconutFarmer] = useState(false);
  const [isRiceFarmer, setIsRiceFarmer] = useState(false);
  const [farmAreaHectares, setFarmAreaHectares] = useState('');
  const [farmLocation, setFarmLocation] = useState('');
  const [emergencyContact, setEmergencyContact] = useState('');
  const [emergencyContactNo, setEmergencyContactNo] = useState('');
  const [spouseNextOfKin, setSpouseNextOfKin] = useState('');

  // Member 360° drawer state
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [piiReason, setPiiReason] = useState('');
  const [piiPassword, setPiiPassword] = useState('');
  const [piiModalError, setPiiModalError] = useState<string | null>(null);
  const [showPiiConfirmModal, setShowPiiConfirmModal] = useState(false);
  const [downloadingSoa, setDownloadingSoa] = useState(false);
  const [revealedProfile, setRevealedProfile] = useState<MemberProfile | null>(null);
  const [seminarTitle, setSeminarTitle] = useState('');
  const [seminarCategory, setSeminarCategory] = useState('Cooperative Governance');
  const [seminarDate, setSeminarDate] = useState(getManilaBusinessDate());
  const [seminarDateTo, setSeminarDateTo] = useState('');
  const [seminarHours, setSeminarHours] = useState('4');
  const [seminarVenue, setSeminarVenue] = useState('');
  const [seminarOrganizer, setSeminarOrganizer] = useState('');
  const [seminarCertIssued, setSeminarCertIssued] = useState(false);
  const [seminarCertRef, setSeminarCertRef] = useState('');
  const [seminarRemarks, setSeminarRemarks] = useState('');

  const [activityType, setActivityType] = useState('General Assembly');
  const [activityDate, setActivityDate] = useState(getManilaBusinessDate());
  const [activityDesc, setActivityDesc] = useState('');
  const [activityRole, setActivityRole] = useState('');
  const [activityHoursQty, setActivityHoursQty] = useState('');
  const [activityOrgUnit, setActivityOrgUnit] = useState('');
  const [activityEvidenceRef, setActivityEvidenceRef] = useState('');
  const [activityRemarks, setActivityRemarks] = useState('');

  // Edit Member modal state
  const [showEditModal, setShowEditModal] = useState(false);
  const [edFirstName, setEdFirstName] = useState('');
  const [edMiddleName, setEdMiddleName] = useState('');
  const [edLastName, setEdLastName] = useState('');
  const [edType, setEdType] = useState('REGULAR');
  const [edStatus, setEdStatus] = useState('ACTIVE');
  const [edDateJoined, setEdDateJoined] = useState('');
  const [edBirthdate, setEdBirthdate] = useState('');
  const [edSex, setEdSex] = useState('');
  const [edCivilStatus, setEdCivilStatus] = useState('');
  const [edAddress, setEdAddress] = useState('');
  const [edMunicipality, setEdMunicipality] = useState('');
  const [edProvince, setEdProvince] = useState('');
  const [edContact, setEdContact] = useState('');
  const [edEmail, setEdEmail] = useState('');
  const [edNcfrs, setEdNcfrs] = useState(false);
  const [edNcfrsNo, setEdNcfrsNo] = useState('');
  const [edCoco, setEdCoco] = useState(false);
  const [edRice, setEdRice] = useState(false);
  const [edFarmArea, setEdFarmArea] = useState('');
  const [edFarmLocation, setEdFarmLocation] = useState('');
  const [edEmergencyContact, setEdEmergencyContact] = useState('');
  const [edEmergencyContactNo, setEdEmergencyContactNo] = useState('');
  const [edOccupation, setEdOccupation] = useState('');
  const [edSpouse, setEdSpouse] = useState('');
  const [edRemarks, setEdRemarks] = useState('');

  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const canEditMember = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.LoanOfficer, ROLES.SystemAdmin]);
  const canViewFinancials = hasRole(userRole, [ROLES.Cashier, ROLES.LoanOfficer, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canDownloadSoa = hasRole(userRole, [ROLES.LoanOfficer, ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);

  const membersQuery = useQuery({
    queryKey: ['members', search, statusFilter, page],
    queryFn: () => {
      const qs = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (search.trim()) qs.set('search', search.trim());
      if (statusFilter) qs.set('status', statusFilter);
      return apiRequestPaged<MemberSummary>(`/api/v1/members?${qs.toString()}`);
    },
  });

  const profileQuery = useQuery({
    queryKey: ['member-profile', selectedId],
    queryFn: () => apiRequest<MemberProfile>(`/api/v1/members/${selectedId}`),
    enabled: Boolean(selectedId),
  });

  const capitalQuery = useQuery({
    queryKey: ['member-360-capital', selectedId],
    queryFn: () => apiRequest<CapitalAccount[]>(`/api/v1/capital/members/${selectedId}/accounts`),
    enabled: Boolean(selectedId) && canViewFinancials,
  });

  const loansQuery = useQuery({
    queryKey: ['member-360-loans', selectedId],
    queryFn: () => apiRequest<LoanSummary[]>(`/api/v1/loans?memberId=${selectedId}`),
    enabled: Boolean(selectedId) && canViewFinancials,
  });

  const patronageQuery = useQuery({
    queryKey: ['member-360-patronage', selectedId],
    queryFn: () => apiRequest<MemberPatronageSummary>(`/api/v1/commercial/members/${selectedId}/patronage`),
    enabled: Boolean(selectedId),
  });

  const migsQuery = useQuery({
    queryKey: ['member-360-migs', selectedId],
    queryFn: () => apiRequest<MigsAdvisory>(`/api/v1/members/${selectedId}/migs-advisory`),
    enabled: Boolean(selectedId),
  });

  const seminarsQuery = useQuery({
    queryKey: ['member-360-seminars', selectedId],
    queryFn: () => apiRequest<SeminarRecord[]>(`/api/v1/members/${selectedId}/seminars`),
    enabled: Boolean(selectedId),
  });

  const activitiesQuery = useQuery({
    queryKey: ['member-360-activities', selectedId],
    queryFn: () => apiRequest<MemberActivity[]>(`/api/v1/members/${selectedId}/activities`),
    enabled: Boolean(selectedId),
  });

  const registerMutation = useMutation({
    mutationFn: () =>
      apiRequest<MemberSummary>('/api/v1/members', {
        method: 'POST',
        body: JSON.stringify({
          memberCode: null,
          firstName: firstName.trim(),
          middleName: middleName.trim() || null,
          lastName: lastName.trim(),
          membershipType,
          membershipStatus: 'ACTIVE',
          dateJoined,
          birthdate: birthdate || null,
          sex: sex || null,
          civilStatus: civilStatus || null,
          address: address.trim() || null,
          municipality: municipality.trim() || null,
          province: province.trim() || null,
          contactNumber: contactNumber.trim() || null,
          email: email.trim() || null,
          ncfrsRegistered,
          ncfrsNumber: ncfrsRegistered && ncfrsNumber.trim() ? ncfrsNumber.trim() : null,
          isCoconutFarmer,
          isRiceFarmer,
          farmAreaHectares: farmAreaHectares ? Number(farmAreaHectares) : null,
          farmLocation: farmLocation.trim() || null,
          emergencyContact: emergencyContact.trim() || null,
          emergencyContactNo: emergencyContactNo.trim() || null,
          spouseNextOfKin: spouseNextOfKin.trim() || null,
        }),
      }),
    onSuccess: (created) => {
      qc.invalidateQueries({ queryKey: ['members'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setFirstName('');
      setMiddleName('');
      setLastName('');
      setBirthdate('');
      setAddress('');
      setContactNumber('');
      setEmail('');
      setNcfrsRegistered(false);
      setNcfrsNumber('');
      setIsCoconutFarmer(false);
      setIsRiceFarmer(false);
      setFarmAreaHectares('');
      setFarmLocation('');
      setEmergencyContact('');
      setEmergencyContactNo('');
      setSpouseNextOfKin('');
      setShowRegister(false);
      setSelectedId(created.id);
      setRevealedProfile(null);
      setNotice({ tone: 'success', text: `Registered ${created.memberCode} — ${created.fullName}.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const revealPiiMutation = useMutation({
    mutationFn: () => {
      if (!selectedId || piiReason.trim().length < 4) {
        return Promise.reject(new Error('Provide a brief business reason (at least 4 characters) before viewing full member details.'));
      }
      if (!piiPassword) {
        return Promise.reject(new Error('Enter your login password to confirm access to masked member details.'));
      }
      return apiRequest<MemberProfile>(`/api/v1/members/${selectedId}/reveal-pii`, {
        method: 'POST',
        body: JSON.stringify({ reason: piiReason.trim(), password: piiPassword }),
      });
    },
    onSuccess: (unmasked) => {
      setRevealedProfile(unmasked);
      setPiiReason('');
      setPiiPassword('');
      setPiiModalError(null);
      setShowPiiConfirmModal(false);
      setNotice({ tone: 'info', text: `Full member details unlocked for ${currentUserFullName || currentUsername || formatRoleLabel(userRole)} and recorded in the RA 10173 PII Access Log.` });
    },
    onError: (e: Error) => {
      setPiiPassword('');
      setPiiModalError(e.message);
    },
  });

  const handleDownloadSoaPdf = async () => {
    if (!selectedId) return;
    setDownloadingSoa(true);
    try {
      const savedName = await downloadPdfBlob(
        `/api/v1/documents/members/${selectedId}/soa.pdf`,
        `${activeProfile?.memberCode ?? 'member'}-soa.pdf`,
      );
      setNotice({ tone: 'success', text: `Downloaded ${savedName}.` });
    } catch (e) {
      setNotice({ tone: 'error', text: e instanceof Error ? e.message : 'Unable to generate Member SOA PDF.' });
    } finally {
      setDownloadingSoa(false);
    }
  };

  const updateMemberMutation = useMutation({
    mutationFn: () => {
      if (!selectedId) return Promise.reject(new Error('No member selected.'));
      const preserveMasked = !(revealedProfile?.id === selectedId && revealedProfile.piiUnmasked);
      return apiRequest<MemberProfile>(`/api/v1/members/${selectedId}`, {
        method: 'PUT',
        body: JSON.stringify({
          firstName: edFirstName.trim(),
          middleName: edMiddleName.trim() || null,
          lastName: edLastName.trim(),
          suffix: null,
          membershipType: edType,
          membershipStatus: edStatus,
          dateJoined: edDateJoined,
          birthdate: edBirthdate || null,
          sex: edSex || null,
          civilStatus: edCivilStatus || null,
          address: preserveMasked && !edAddress.trim() ? null : (edAddress.trim() || null),
          municipality: edMunicipality.trim() || null,
          province: edProvince.trim() || null,
          contactNumber: preserveMasked && !edContact.trim() ? null : (edContact.trim() || null),
          email: preserveMasked && !edEmail.trim() ? null : (edEmail.trim() || null),
          ncfrsRegistered: edNcfrs,
          ncfrsNumber: edNcfrs ? (preserveMasked && !edNcfrsNo.trim() ? null : (edNcfrsNo.trim() || null)) : null,
          isCoconutFarmer: edCoco,
          isRiceFarmer: edRice,
          farmAreaHectares: edFarmArea ? Number(edFarmArea) : null,
          farmLocation: preserveMasked && !edFarmLocation.trim() ? null : (edFarmLocation.trim() || null),
          emergencyContact: preserveMasked && !edEmergencyContact.trim() ? null : (edEmergencyContact.trim() || null),
          emergencyContactNo: preserveMasked && !edEmergencyContactNo.trim() ? null : (edEmergencyContactNo.trim() || null),
          occupation: edOccupation.trim() || null,
          spouseNextOfKin: preserveMasked && !edSpouse.trim() ? null : (edSpouse.trim() || null),
          remarks: edRemarks.trim() || null,
          preserveMaskedPii: preserveMasked,
        }),
      });
    },
    onSuccess: (updated) => {
      setShowEditModal(false);
      setRevealedProfile(null);
      qc.invalidateQueries({ queryKey: ['members'] });
      qc.invalidateQueries({ queryKey: ['member-profile', selectedId] });
      qc.invalidateQueries({ queryKey: ['member-360-migs', selectedId] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: `Updated member ${updated.memberCode} (${updated.membershipType} · ${updated.membershipStatus}).` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const addSeminarMutation = useMutation({
    mutationFn: () =>
      apiRequest(`/api/v1/members/${selectedId}/seminars`, {
        method: 'POST',
        body: JSON.stringify({
          seminarTitle: seminarTitle.trim(),
          seminarCategory,
          seminarDate,
          dateTo: seminarDateTo || null,
          hours: Number(seminarHours) || 1,
          venue: seminarVenue.trim() || null,
          organizer: seminarOrganizer.trim() || null,
          certificateIssued: seminarCertIssued,
          certificateRef: seminarCertIssued && seminarCertRef.trim() ? seminarCertRef.trim() : null,
          remarks: seminarRemarks.trim() || null,
        }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['member-360-seminars', selectedId] });
      qc.invalidateQueries({ queryKey: ['member-360-migs', selectedId] });
      setSeminarTitle('');
      setSeminarDateTo('');
      setSeminarVenue('');
      setSeminarOrganizer('');
      setSeminarCertIssued(false);
      setSeminarCertRef('');
      setSeminarRemarks('');
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const addActivityMutation = useMutation({
    mutationFn: () =>
      apiRequest(`/api/v1/members/${selectedId}/activities`, {
        method: 'POST',
        body: JSON.stringify({
          activityDate,
          activityType,
          description: activityDesc.trim(),
          roleParticipation: activityRole.trim() || null,
          hoursQuantity: activityHoursQty ? Number(activityHoursQty) : null,
          organizerUnit: activityOrgUnit.trim() || null,
          evidenceRef: activityEvidenceRef.trim() || null,
          remarks: activityRemarks.trim() || null,
        }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['member-360-activities', selectedId] });
      qc.invalidateQueries({ queryKey: ['member-360-migs', selectedId] });
      setActivityDesc('');
      setActivityRole('');
      setActivityHoursQty('');
      setActivityOrgUnit('');
      setActivityEvidenceRef('');
      setActivityRemarks('');
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const activeProfile = revealedProfile?.id === selectedId ? revealedProfile : profileQuery.data;
  const memberItems = membersQuery.data?.items ?? [];
  const totalMembers = membersQuery.data?.totalCount ?? 0;
  const totalPages = Math.max(1, Math.ceil(totalMembers / pageSize));
  const cbuBal = (capitalQuery.data ?? []).find((a) => a.accountType === 'CBU')?.currentBalance ?? 0;
  const savBal = (capitalQuery.data ?? []).find((a) => a.accountType === 'SAVINGS')?.currentBalance ?? 0;

  const openEditForActiveProfile = () => {
    if (!activeProfile) return;
    const isUnmasked = activeProfile.piiUnmasked;
    setEdFirstName(activeProfile.firstName);
    setEdMiddleName(activeProfile.middleName ?? '');
    setEdLastName(activeProfile.lastName);
    setEdType(activeProfile.membershipType);
    setEdStatus(activeProfile.membershipStatus);
    setEdDateJoined(activeProfile.dateJoined);
    setEdBirthdate(isUnmasked ? (activeProfile.birthdate ?? '') : '');
    setEdSex(activeProfile.sex ?? '');
    setEdCivilStatus(activeProfile.civilStatus ?? '');
    setEdAddress(isUnmasked ? (activeProfile.address ?? '') : '');
    setEdMunicipality(activeProfile.municipality ?? '');
    setEdProvince(activeProfile.province ?? '');
    setEdContact(isUnmasked ? (activeProfile.contactNumber ?? '') : '');
    setEdEmail(isUnmasked ? (activeProfile.email ?? '') : '');
    setEdNcfrs(activeProfile.ncfrsRegistered);
    setEdNcfrsNo(isUnmasked ? (activeProfile.ncfrsNumber ?? '') : '');
    setEdCoco(activeProfile.isCoconutFarmer);
    setEdRice(activeProfile.isRiceFarmer);
    setEdFarmArea(activeProfile.farmAreaHectares != null ? String(activeProfile.farmAreaHectares) : '');
    setEdFarmLocation(isUnmasked ? (activeProfile.farmLocation ?? '') : '');
    setEdEmergencyContact(isUnmasked ? (activeProfile.emergencyContact ?? '') : '');
    setEdEmergencyContactNo(isUnmasked ? (activeProfile.emergencyContactNo ?? '') : '');
    setEdOccupation(activeProfile.occupation ?? '');
    setEdSpouse(isUnmasked ? (activeProfile.spouseNextOfKin ?? '') : '');
    setEdRemarks(activeProfile.remarks ?? '');
    setShowEditModal(true);
  };

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Members Registry &amp; Member 360°</h2>
          <p className="text-xs text-[#596375]">
            Search cooperative members, inspect unified 360° balances, MIGS standing, seminars, and RA 10173 protected records.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          {hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.AuditOversight, ROLES.SystemAdmin]) ? (
            <a
              href="/api/v1/exports/members.csv"
              download
              className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
            >
              Export Members CSV (CAPR)
            </a>
          ) : null}
          {hasRole(userRole, [ROLES.BranchHead, ROLES.LoanOfficer, ROLES.Bookkeeper, ROLES.Cashier, ROLES.SystemAdmin]) ? (
            <button
              type="button"
              onClick={() => setShowRegister((prev) => !prev)}
              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
            >
              <UserPlus className="h-3.5 w-3.5" />
              {showRegister ? 'Close Registration Form' : 'Register New Member'}
            </button>
          ) : null}
        </div>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {showRegister ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <h3 className="text-sm font-bold text-[#1E3A5F]">New Cooperative Member Registration</h3>
          <p className="mt-0.5 text-xs text-[#596375]">
            Member code is auto-assigned sequentially using the cooperative prefix. Sensitive fields are masked by default under RA 10173.
          </p>

          <form
            className="mt-4 space-y-4"
            onSubmit={(e) => {
              e.preventDefault();
              registerMutation.mutate();
            }}
          >
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
              <div>
                <label htmlFor="m-first" className="block text-xs font-semibold">First Name *</label>
                <input id="m-first" required placeholder="e.g. Juan" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={firstName} onChange={(e) => setFirstName(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-mid" className="block text-xs font-semibold">Middle Name</label>
                <input id="m-mid" placeholder="e.g. Santos" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={middleName} onChange={(e) => setMiddleName(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-last" className="block text-xs font-semibold">Last Name *</label>
                <input id="m-last" required placeholder="e.g. Dela Cruz" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={lastName} onChange={(e) => setLastName(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-type" className="block text-xs font-semibold">Membership Type *</label>
                <select id="m-type" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={membershipType} onChange={(e) => setMembershipType(e.target.value)}>
                  <option value="REGULAR">Regular Member</option>
                  <option value="ASSOCIATE">Associate Member</option>
                </select>
              </div>
              <div>
                <label htmlFor="m-joined" className="block text-xs font-semibold">Date Joined *</label>
                <input id="m-joined" type="date" required className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={dateJoined} onChange={(e) => setDateJoined(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-birth" className="block text-xs font-semibold">Birthdate</label>
                <input id="m-birth" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={birthdate} onChange={(e) => setBirthdate(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-sex" className="block text-xs font-semibold">Sex</label>
                <select id="m-sex" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={sex} onChange={(e) => setSex(e.target.value)}>
                  <option value="">Select...</option>
                  <option value="Female">Female</option>
                  <option value="Male">Male</option>
                </select>
              </div>
              <div>
                <label htmlFor="m-civil" className="block text-xs font-semibold">Civil Status</label>
                <select id="m-civil" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={civilStatus} onChange={(e) => setCivilStatus(e.target.value)}>
                  <option value="">Select...</option>
                  <option value="Single">Single</option>
                  <option value="Married">Married</option>
                  <option value="Widowed">Widowed</option>
                </select>
              </div>
              <div className="sm:col-span-2">
                <label htmlFor="m-addr" className="block text-xs font-semibold">Barangay / Street Address</label>
                <input id="m-addr" placeholder="e.g. Purok 2, Poblacion" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={address} onChange={(e) => setAddress(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-mun" className="block text-xs font-semibold">Municipality / City</label>
                <input id="m-mun" placeholder="e.g. Dimiao" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={municipality} onChange={(e) => setMunicipality(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-prov" className="block text-xs font-semibold">Province</label>
                <input id="m-prov" placeholder="e.g. Bohol" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={province} onChange={(e) => setProvince(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-contact" className="block text-xs font-semibold">Contact Number</label>
                <input id="m-contact" placeholder="09XX-XXX-XXXX" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={contactNumber} onChange={(e) => setContactNumber(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-email" className="block text-xs font-semibold">Email</label>
                <input id="m-email" type="email" placeholder="member@example.ph" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={email} onChange={(e) => setEmail(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-emerg" className="block text-xs font-semibold">Emergency Contact</label>
                <input id="m-emerg" placeholder="Contact person" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={emergencyContact} onChange={(e) => setEmergencyContact(e.target.value)} />
              </div>
              <div>
                <label htmlFor="m-emerg-no" className="block text-xs font-semibold">Emergency Contact No.</label>
                <input id="m-emerg-no" placeholder="09XX-XXX-XXXX" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={emergencyContactNo} onChange={(e) => setEmergencyContactNo(e.target.value)} />
              </div>
            </div>

            <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-3.5">
              <p className="text-xs font-bold text-[#1E3A5F]">Agricultural Profile &amp; NCFRS</p>
              <div className="mt-2.5 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
                <label className="flex items-center gap-2 text-xs font-medium">
                  <input type="checkbox" checked={ncfrsRegistered} onChange={(e) => setNcfrsRegistered(e.target.checked)} />
                  NCFRS Registered
                </label>
                <label className="flex items-center gap-2 text-xs font-medium">
                  <input type="checkbox" checked={isCoconutFarmer} onChange={(e) => setIsCoconutFarmer(e.target.checked)} />
                  Coconut Farmer
                </label>
                <label className="flex items-center gap-2 text-xs font-medium">
                  <input type="checkbox" checked={isRiceFarmer} onChange={(e) => setIsRiceFarmer(e.target.checked)} />
                  Rice Farmer
                </label>
                <input placeholder="Spouse / Next of Kin" className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={spouseNextOfKin} onChange={(e) => setSpouseNextOfKin(e.target.value)} />
                {ncfrsRegistered ? (
                  <input placeholder="NCFRS Registration No." className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={ncfrsNumber} onChange={(e) => setNcfrsNumber(e.target.value)} />
                ) : null}
                <input type="number" step="0.01" min="0" placeholder="Farm Area (hectares)" className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs" value={farmAreaHectares} onChange={(e) => setFarmAreaHectares(e.target.value)} />
                <input placeholder="Farm Location / Barangay" className="rounded border border-[#C9CFD7] bg-white px-2.5 py-1.5 text-xs sm:col-span-2" value={farmLocation} onChange={(e) => setFarmLocation(e.target.value)} />
              </div>
            </div>

            <div className="flex justify-end gap-2">
              <button type="button" onClick={() => setShowRegister(false)} className="rounded border border-[#C9CFD7] px-4 py-2 text-xs font-semibold text-[#596375]">
                Cancel
              </button>
              <button type="submit" disabled={registerMutation.isPending} className="rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50">
                {registerMutation.isPending ? 'Saving...' : 'Save Member Record'}
              </button>
            </div>
          </form>
        </section>
      ) : null}

      {/* Directory Search & Table */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="relative flex-1 min-w-[220px] max-w-md">
            <Search className="pointer-events-none absolute left-3 top-2.5 h-3.5 w-3.5 text-[#596375]" />
            <input
              placeholder="Search member code or name..."
              className="w-full rounded border border-[#C9CFD7] py-1.5 pl-8 pr-3 text-xs"
              value={search}
              onChange={(e) => {
                setSearch(e.target.value);
                setPage(1);
              }}
            />
          </div>
          <div className="flex items-center gap-2">
            <select
              aria-label="Filter by membership status"
              className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs"
              value={statusFilter}
              onChange={(e) => {
                setStatusFilter(e.target.value);
                setPage(1);
              }}
            >
              <option value="">All Statuses</option>
              <option value="ACTIVE">Active</option>
              <option value="INACTIVE">Inactive</option>
              <option value="SUSPENDED">Suspended</option>
              <option value="WITHDRAWN">Withdrawn</option>
              <option value="DECEASED">Deceased</option>
            </select>
            <span className="text-xs font-medium text-[#596375] tabular-nums">
              {totalMembers.toLocaleString()} member(s)
            </span>
          </div>
        </div>

        {memberItems.length === 0 ? (
          <div className="mt-4">
            <EmptyState
              title="No cooperative members match this filter"
              description="Clear your search criteria or click Register New Member above to onboard a member."
            />
          </div>
        ) : (
          <>
          <div className="mt-4 overflow-x-auto">
            <table className="w-full text-left text-xs">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Member Code</th>
                  <th className="px-3 py-2">Full Name</th>
                  <th className="px-3 py-2">Type</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2">Location</th>
                  <th className="px-3 py-2">Contact (Masked)</th>
                  <th className="px-3 py-2">Agri / NCFRS</th>
                  <th className="px-3 py-2 text-right">Member 360°</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {memberItems.map((m) => (
                  <tr
                    key={m.id}
                    onClick={() => {
                      setSelectedId(m.id);
                      setRevealedProfile(null);
                    }}
                    className="cursor-pointer transition hover:bg-[#F4F7FB]"
                  >
                    <td className="px-3 py-2.5 font-mono font-semibold text-[#1E3A5F] whitespace-nowrap">{m.memberCode}</td>
                    <td className="px-3 py-2.5 font-semibold text-[#20252B]">{m.fullName}</td>
                    <td className="px-3 py-2.5"><StatusBadge status={m.membershipType} /></td>
                    <td className="px-3 py-2.5"><StatusBadge status={m.membershipStatus} /></td>
                    <td className="px-3 py-2.5 text-[#596375]">{[m.municipality, m.province].filter(Boolean).join(', ') || '—'}</td>
                    <td className="px-3 py-2.5 font-mono text-[#596375]">{m.maskedContactNumber ?? '—'}</td>
                    <td className="px-3 py-2.5">
                      <div className="flex flex-wrap gap-1">
                        {m.ncfrsRegistered ? <StatusBadge status="ACTIVE" label="NCFRS" tone="emerald" /> : null}
                        {m.isCoconutFarmer ? <StatusBadge status="REGULAR" label="Coconut" tone="navy" /> : null}
                        {m.isRiceFarmer ? <StatusBadge status="DRAFT" label="Rice" tone="amber" /> : null}
                        {!m.ncfrsRegistered && !m.isCoconutFarmer && !m.isRiceFarmer ? <span className="text-[#596375]">—</span> : null}
                      </div>
                    </td>
                    <td className="px-3 py-2.5 text-right">
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          setSelectedId(m.id);
                          setRevealedProfile(null);
                        }}
                        className="rounded border border-[#1E3A5F] px-2.5 py-1 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#1E3A5F] hover:text-white"
                      >
                        Open 360°
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {totalPages > 1 ? (
            <div className="mt-3 flex items-center justify-between border-t border-[#E2E5E9] pt-3 text-xs text-[#596375]">
              <span className="tabular-nums">Page {page} of {totalPages} ({totalMembers.toLocaleString()} total)</span>
              <div className="flex items-center gap-1.5">
                <button
                  type="button"
                  disabled={page <= 1}
                  onClick={() => setPage((p) => Math.max(1, p - 1))}
                  className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] disabled:opacity-40"
                >
                  <ChevronLeft className="h-3.5 w-3.5" /> Prev
                </button>
                <button
                  type="button"
                  disabled={page >= totalPages}
                  onClick={() => setPage((p) => Math.min(totalPages, p + 1))}
                  className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] disabled:opacity-40"
                >
                  Next <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          ) : null}
          </>
        )}
      </section>

      {/* Member 360° Slide-Over Drawer */}
      <SlideOverDrawer
        open={Boolean(selectedId)}
        title={activeProfile ? `${activeProfile.memberCode} — ${activeProfile.fullName}` : 'Loading Member 360°...'}
        subtitle={activeProfile ? `${activeProfile.membershipType} Member · Joined ${activeProfile.dateJoined}` : undefined}
        onClose={() => {
          setSelectedId(null);
          setRevealedProfile(null);
        }}
        headerActions={
          <div className="flex items-center gap-2">
            {activeProfile && canEditMember ? (
              <button
                type="button"
                onClick={openEditForActiveProfile}
                className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2.5 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
              >
                <Pencil className="h-3.5 w-3.5" /> Edit Profile
              </button>
            ) : null}
            {selectedId && canDownloadSoa ? (
              <button
                type="button"
                disabled={downloadingSoa}
                onClick={() => void handleDownloadSoaPdf()}
                className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
              >
                <FileText className="h-3.5 w-3.5" />
                {downloadingSoa ? 'Generating PDF...' : 'Member SOA PDF'}
              </button>
            ) : null}
          </div>
        }
      >
        {activeProfile ? (
          <div className="space-y-5">
            {/* RA 10173 PII Protection Panel at TOP of Drawer */}
            <div className={`rounded-md border p-3.5 ${activeProfile.piiUnmasked ? 'border-amber-300 bg-amber-50' : 'border-[#C5D4E6] bg-[#EEF4FA]'}`}>
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  {activeProfile.piiUnmasked ? (
                    <Unlock className="h-4 w-4 text-amber-700" />
                  ) : (
                    <Lock className="h-4 w-4 text-[#1E3A5F]" />
                  )}
                  <span className="text-xs font-bold text-[#1E3A5F]">
                    RA 10173 Data Privacy — {activeProfile.piiUnmasked ? 'Full Details Unlocked (Audit Logged)' : 'Sensitive Personal Details Masked'}
                  </span>
                </div>
                <StatusBadge status={activeProfile.membershipStatus} />
              </div>

              {activeProfile.piiUnmasked ? (
                <div className="mt-2 flex flex-wrap items-center justify-between gap-2 text-[11px] text-amber-900">
                  <span>
                    Viewing full details as <strong>{currentUserFullName || currentUsername || formatRoleLabel(userRole)}</strong> ({formatRoleLabel(userRole)}). Access recorded in the Audit Trail.
                  </span>
                  <button
                    type="button"
                    onClick={() => setRevealedProfile(null)}
                    className="rounded border border-amber-700 bg-white px-2.5 py-1 text-[11px] font-semibold text-amber-900 hover:bg-amber-100"
                  >
                    Re-Mask Details
                  </button>
                </div>
              ) : (
                <div className="mt-2 flex flex-wrap items-center justify-between gap-2">
                  <p className="text-[11px] text-[#2B4360]">
                    Common view masks birthdate, contact, email, street address, NCFRS #, farm location, and emergency contact. Confirm with your password as <strong>{currentUserFullName || currentUsername || formatRoleLabel(userRole)}</strong> to uncover.
                  </p>
                  <button
                    type="button"
                    onClick={() => {
                      setPiiReason('Member verification');
                      setPiiPassword('');
                      setPiiModalError(null);
                      setShowPiiConfirmModal(true);
                    }}
                    className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-white hover:bg-[#162C49]"
                  >
                    <Unlock className="h-3.5 w-3.5" />
                    View Full Member Details
                  </button>
                </div>
              )}
            </div>

            {/* Financial & MIGS 360° Strip */}
            <div className="grid grid-cols-2 gap-3 sm:grid-cols-4">
              <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-3">
                <p className="text-[11px] font-semibold text-[#596375]">Share Capital (CBU)</p>
                <p className={`mt-1 text-sm font-bold ${canViewFinancials ? 'font-mono text-[#1E3A5F] tabular-nums' : 'text-[#596375]'}`}>
                  {canViewFinancials ? formatPhp(cbuBal) : 'Restricted'}
                </p>
              </div>
              <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-3">
                <p className="text-[11px] font-semibold text-[#596375]">Savings Deposit</p>
                <p className={`mt-1 text-sm font-bold ${canViewFinancials ? 'font-mono text-[#1E3A5F] tabular-nums' : 'text-[#596375]'}`}>
                  {canViewFinancials ? formatPhp(savBal) : 'Restricted'}
                </p>
              </div>
              <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-3">
                <p className="text-[11px] font-semibold text-[#596375]">Active Loans</p>
                <p className={`mt-1 text-sm font-bold ${canViewFinancials ? 'font-mono text-[#1E3A5F] tabular-nums' : 'text-[#596375]'}`}>
                  {canViewFinancials
                    ? (loansQuery.data ?? []).filter((l) => l.status === 'ACTIVE' || l.status === 'PAST_DUE' || l.status === 'RESTRUCTURED').length
                    : 'Restricted'}
                </p>
              </div>
              <div className="rounded-md border border-[#E2E5E9] bg-[#FAFBF9] p-3">
                <p className="text-[11px] font-semibold text-[#596375]">Commercial Patronage</p>
                <p className="mt-1 font-mono text-sm font-bold text-[#1E3A5F] tabular-nums">
                  {formatPhp(patronageQuery.data?.commercialPurchasesTotal ?? 0)}
                </p>
              </div>
            </div>

            {/* Server-Computed MIGS Advisory */}
            {migsQuery.data ? (
              <div className="rounded-md border border-[#E2E5E9] bg-white p-3.5">
                <div className="flex items-center justify-between gap-2">
                  <div className="flex items-center gap-2">
                    <Award className="h-4 w-4 text-[#1E3A5F]" />
                    <span className="text-xs font-bold text-[#1E3A5F]">MIGS Good-Standing Advisory</span>
                  </div>
                  <StatusBadge
                    status={migsQuery.data.isGoodStanding ? 'ACTIVE' : 'PENDING_APPROVAL'}
                    label={migsQuery.data.isGoodStanding ? 'Good Standing (MIGS)' : migsQuery.data.statusLabel}
                    tone={migsQuery.data.isGoodStanding ? 'emerald' : 'amber'}
                  />
                </div>
                <p className="mt-1.5 text-[11px] text-[#596375]">
                  CBU Evaluated: <strong className="tabular-nums">{formatPhp(migsQuery.data.evaluatedCbuBalance)}</strong> ·
                  Seminars This Year: <strong>{migsQuery.data.seminarsAttendedCurrentYear}</strong> ·
                  Max Past-Due Days: <strong>{migsQuery.data.evaluatedPastDueDays}</strong>
                </p>
                {migsQuery.data.findings.length > 0 ? (
                  <ul className="mt-2 list-disc space-y-0.5 pl-4 text-[11px] text-amber-800">
                    {migsQuery.data.findings.map((f) => <li key={f}>{f}</li>)}
                  </ul>
                ) : null}
              </div>
            ) : null}

            {/* Demographics & Agri */}
            <div className="rounded-md border border-[#E2E5E9] bg-white p-3.5">
              <div className="flex items-center gap-2">
                <Sprout className="h-4 w-4 text-[#1E3A5F]" />
                <h4 className="text-xs font-bold text-[#1E3A5F]">Demographics &amp; Agricultural Profile</h4>
              </div>
              <dl className="mt-2.5 grid grid-cols-2 gap-x-4 gap-y-2 text-xs">
                <div><dt className="text-[#596375]">Birthdate</dt><dd className="font-medium">{activeProfile.birthdate ?? (activeProfile.piiUnmasked ? '—' : 'Masked (RA 10173)')}</dd></div>
                <div><dt className="text-[#596375]">Contact</dt><dd className="font-mono font-medium">{activeProfile.contactNumber ?? '—'}</dd></div>
                <div><dt className="text-[#596375]">Email</dt><dd className="font-medium">{activeProfile.email ?? '—'}</dd></div>
                <div><dt className="text-[#596375]">Address</dt><dd className="font-medium">{activeProfile.address ?? '—'}</dd></div>
                <div><dt className="text-[#596375]">Municipality / Province</dt><dd className="font-medium">{[activeProfile.municipality, activeProfile.province].filter(Boolean).join(', ') || '—'}</dd></div>
                <div><dt className="text-[#596375]">NCFRS Number</dt><dd className="font-mono font-medium">{activeProfile.ncfrsRegistered ? (activeProfile.ncfrsNumber ?? 'Registered') : 'Not Registered'}</dd></div>
                <div><dt className="text-[#596375]">Farm Area / Location</dt><dd className="font-medium">{activeProfile.farmAreaHectares ? `${activeProfile.farmAreaHectares} ha` : '—'} {activeProfile.farmLocation ? `· ${activeProfile.farmLocation}` : ''}</dd></div>
                <div><dt className="text-[#596375]">Emergency / Next of Kin</dt><dd className="font-medium">{activeProfile.emergencyContact ?? activeProfile.spouseNextOfKin ?? '—'}</dd></div>
                {activeProfile.remarks ? <div className="col-span-2"><dt className="text-[#596375]">Remarks</dt><dd className="font-medium">{activeProfile.remarks}</dd></div> : null}
              </dl>
            </div>

            {/* Active Loans Summary */}
            {(loansQuery.data ?? []).length > 0 ? (
              <div className="rounded-md border border-[#E2E5E9] bg-white p-3.5">
                <h4 className="text-xs font-bold text-[#1E3A5F]">Member Loans</h4>
                <div className="mt-2 space-y-1.5">
                  {(loansQuery.data ?? []).map((ln) => (
                    <div key={ln.id} className="flex items-center justify-between rounded border border-[#E2E5E9] bg-[#FAFBF9] px-3 py-2 text-xs">
                      <div>
                        <span className="font-mono font-semibold text-[#1E3A5F]">{ln.loanNo}</span>
                        <span className="ml-2 text-[#596375]">{formatLoanProduct(ln.productCode)}</span>
                      </div>
                      <div className="flex items-center gap-2">
                        <span className="font-mono font-semibold tabular-nums">{formatPhp(ln.remainingPrincipal)}</span>
                        <StatusBadge status={ln.status} />
                      </div>
                    </div>
                  ))}
                </div>
              </div>
            ) : null}

            {/* Seminars & Trainings */}
            <div className="rounded-md border border-[#E2E5E9] bg-white p-3.5">
              <h4 className="text-xs font-bold text-[#1E3A5F]">Seminars &amp; Trainings ({(seminarsQuery.data ?? []).length})</h4>
              <div className="mt-2 space-y-1.5">
                {(seminarsQuery.data ?? []).map((s) => (
                  <div key={s.id} className="flex items-center justify-between rounded border border-[#E2E5E9] px-2.5 py-1.5 text-xs">
                    <div>
                      <p className="font-semibold text-[#20252B]">{s.seminarTitle}</p>
                      <p className="text-[11px] text-[#596375]">
                        {s.seminarCategory} · {s.hours} hrs {s.venue ? `· ${s.venue}` : ''}{s.organizer ? ` · ${s.organizer}` : ''}
                        {s.certificateIssued ? ` · Cert${s.certificateRef ? ` #${s.certificateRef}` : ''}` : ''}
                      </p>
                    </div>
                    <span className="font-mono text-[11px] text-[#596375] whitespace-nowrap">
                      {s.seminarDate}{s.dateTo && s.dateTo !== s.seminarDate ? ` to ${s.dateTo}` : ''}
                    </span>
                  </div>
                ))}
              </div>
              <div className="mt-3 grid grid-cols-1 gap-2 sm:grid-cols-2">
                <input placeholder="Seminar title (e.g. Pre-Membership Education)" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarTitle} onChange={(e) => setSeminarTitle(e.target.value)} />
                <select className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarCategory} onChange={(e) => setSeminarCategory(e.target.value)}>
                  <option value="Cooperative Governance">Cooperative Governance</option>
                  <option value="Financial Literacy">Financial Literacy</option>
                  <option value="Agriculture">Agriculture</option>
                  <option value="Coconut Processing">Coconut Processing</option>
                  <option value="Entrepreneurship">Entrepreneurship</option>
                </select>
                <input type="date" aria-label="Seminar start date" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarDate} onChange={(e) => setSeminarDate(e.target.value)} />
                <input type="date" aria-label="Seminar end date (optional)" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarDateTo} onChange={(e) => setSeminarDateTo(e.target.value)} />
                <div className="flex gap-2">
                  <input type="number" min="1" step="0.5" placeholder="Hours" className="w-20 rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={seminarHours} onChange={(e) => setSeminarHours(e.target.value)} />
                  <input placeholder="Venue" className="flex-1 rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarVenue} onChange={(e) => setSeminarVenue(e.target.value)} />
                </div>
                <input placeholder="Organizer (e.g. CDA / PCA / DiCoPro)" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarOrganizer} onChange={(e) => setSeminarOrganizer(e.target.value)} />
                <label className="flex items-center gap-2 text-xs">
                  <input type="checkbox" checked={seminarCertIssued} onChange={(e) => setSeminarCertIssued(e.target.checked)} />
                  Certificate Issued
                </label>
                {seminarCertIssued ? (
                  <input placeholder="Certificate Ref No." className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarCertRef} onChange={(e) => setSeminarCertRef(e.target.value)} />
                ) : (
                  <input placeholder="Seminar remarks (optional)" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={seminarRemarks} onChange={(e) => setSeminarRemarks(e.target.value)} />
                )}
              </div>
              <button
                type="button"
                disabled={addSeminarMutation.isPending || !seminarTitle.trim()}
                onClick={() => addSeminarMutation.mutate()}
                className="mt-2 rounded bg-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50"
              >
                {addSeminarMutation.isPending ? 'Recording...' : 'Record Seminar'}
              </button>
            </div>

            {/* Governance Activities */}
            <div className="rounded-md border border-[#E2E5E9] bg-white p-3.5">
              <h4 className="text-xs font-bold text-[#1E3A5F]">Cooperative Activities ({(activitiesQuery.data ?? []).length})</h4>
              <div className="mt-2 space-y-1.5">
                {(activitiesQuery.data ?? []).map((a) => (
                  <div key={a.id} className="flex items-center justify-between rounded border border-[#E2E5E9] px-2.5 py-1.5 text-xs">
                    <div>
                      <span className="font-semibold text-[#1E3A5F]">{a.activityType}:</span>{' '}
                      <span>{a.description}</span>
                      {(a.roleParticipation || a.organizerUnit || a.evidenceRef) ? (
                        <p className="text-[11px] text-[#596375]">
                          {[a.roleParticipation, a.hoursQuantity != null ? `${a.hoursQuantity} hrs/qty` : null, a.organizerUnit, a.evidenceRef ? `Ref: ${a.evidenceRef}` : null].filter(Boolean).join(' · ')}
                        </p>
                      ) : null}
                    </div>
                    <span className="font-mono text-[11px] text-[#596375]">{a.activityDate}</span>
                  </div>
                ))}
              </div>
              <div className="mt-3 grid grid-cols-1 gap-2 sm:grid-cols-3">
                <input type="date" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityDate} onChange={(e) => setActivityDate(e.target.value)} />
                <input placeholder="Activity type (e.g. General Assembly)" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityType} onChange={(e) => setActivityType(e.target.value)} />
                <input placeholder="Description / attendance notes" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityDesc} onChange={(e) => setActivityDesc(e.target.value)} />
                <input placeholder="Role / Participation" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityRole} onChange={(e) => setActivityRole(e.target.value)} />
                <input type="number" step="0.5" min="0" placeholder="Hours / Qty" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityHoursQty} onChange={(e) => setActivityHoursQty(e.target.value)} />
                <input placeholder="Organizer / Unit" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityOrgUnit} onChange={(e) => setActivityOrgUnit(e.target.value)} />
                <input placeholder="Evidence Ref (Attendance Sheet #)" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs sm:col-span-2" value={activityEvidenceRef} onChange={(e) => setActivityEvidenceRef(e.target.value)} />
                <input placeholder="Remarks" className="rounded border border-[#C9CFD7] px-2.5 py-1.5 text-xs" value={activityRemarks} onChange={(e) => setActivityRemarks(e.target.value)} />
              </div>
              <button
                type="button"
                disabled={addActivityMutation.isPending || !activityDesc.trim()}
                onClick={() => addActivityMutation.mutate()}
                className="mt-2 rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
              >
                {addActivityMutation.isPending ? 'Recording...' : 'Record Activity'}
              </button>
            </div>
          </div>
        ) : (
          <p className="text-xs text-[#596375]">Loading member details...</p>
        )}
      </SlideOverDrawer>

      {/* Edit Member Profile Modal */}
      <ModalDialog
        open={showEditModal}
        title={activeProfile ? `Edit Member — ${activeProfile.memberCode}` : 'Edit Member'}
        subtitle={
          activeProfile?.piiUnmasked
            ? 'Full RA 10173 fields editable. Changes are audit logged.'
            : 'Leave masked PII inputs blank to preserve existing encrypted/masked values, or reveal PII first to edit them.'
        }
        onClose={() => setShowEditModal(false)}
      >
        <div className="max-h-[70vh] space-y-3 overflow-y-auto pr-1 text-xs">
          <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
            <div>
              <label className="block font-semibold">First Name *</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edFirstName} onChange={(e) => setEdFirstName(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Middle Name</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edMiddleName} onChange={(e) => setEdMiddleName(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Last Name *</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edLastName} onChange={(e) => setEdLastName(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Date Joined *</label>
              <input type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edDateJoined} onChange={(e) => setEdDateJoined(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Membership Type *</label>
              <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edType} onChange={(e) => setEdType(e.target.value)}>
                <option value="REGULAR">Regular Member</option>
                <option value="ASSOCIATE">Associate Member</option>
              </select>
            </div>
            <div>
              <label className="block font-semibold">Membership Status *</label>
              <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edStatus} onChange={(e) => setEdStatus(e.target.value)}>
                <option value="ACTIVE">Active</option>
                <option value="INACTIVE">Inactive</option>
                <option value="SUSPENDED">Suspended</option>
                <option value="WITHDRAWN">Withdrawn</option>
                <option value="DECEASED">Deceased</option>
              </select>
            </div>
            <div>
              <label className="block font-semibold">Municipality</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edMunicipality} onChange={(e) => setEdMunicipality(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Province</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edProvince} onChange={(e) => setEdProvince(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Sex</label>
              <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edSex} onChange={(e) => setEdSex(e.target.value)}>
                <option value="">Select...</option>
                <option value="Female">Female</option>
                <option value="Male">Male</option>
              </select>
            </div>
            <div>
              <label className="block font-semibold">Civil Status</label>
              <select className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edCivilStatus} onChange={(e) => setEdCivilStatus(e.target.value)}>
                <option value="">Select...</option>
                <option value="Single">Single</option>
                <option value="Married">Married</option>
                <option value="Widowed">Widowed</option>
              </select>
            </div>
            <div>
              <label className="block font-semibold">Birthdate</label>
              <input type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edBirthdate} onChange={(e) => setEdBirthdate(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Occupation</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edOccupation} onChange={(e) => setEdOccupation(e.target.value)} />
            </div>
            <div className="sm:col-span-2">
              <label className="block font-semibold">Barangay / Street Address</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edAddress} onChange={(e) => setEdAddress(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Contact Number</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edContact} onChange={(e) => setEdContact(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Email</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edEmail} onChange={(e) => setEdEmail(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Emergency Contact</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edEmergencyContact} onChange={(e) => setEdEmergencyContact(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Emergency Contact No.</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edEmergencyContactNo} onChange={(e) => setEdEmergencyContactNo(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Spouse / Next of Kin</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edSpouse} onChange={(e) => setEdSpouse(e.target.value)} />
            </div>
            <div>
              <label className="block font-semibold">Farm Area (ha)</label>
              <input type="number" step="0.01" min="0" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edFarmArea} onChange={(e) => setEdFarmArea(e.target.value)} />
            </div>
            <div className="sm:col-span-2 flex flex-wrap gap-4 py-1">
              <label className="flex items-center gap-1.5"><input type="checkbox" checked={edNcfrs} onChange={(e) => setEdNcfrs(e.target.checked)} /> NCFRS Registered</label>
              <label className="flex items-center gap-1.5"><input type="checkbox" checked={edCoco} onChange={(e) => setEdCoco(e.target.checked)} /> Coconut Farmer</label>
              <label className="flex items-center gap-1.5"><input type="checkbox" checked={edRice} onChange={(e) => setEdRice(e.target.checked)} /> Rice Farmer</label>
            </div>
            {edNcfrs ? (
              <div>
                <label className="block font-semibold">NCFRS Number</label>
                <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edNcfrsNo} onChange={(e) => setEdNcfrsNo(e.target.value)} />
              </div>
            ) : null}
            <div>
              <label className="block font-semibold">Farm Location</label>
              <input placeholder={activeProfile?.piiUnmasked ? '' : 'Leave blank to keep existing'} className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edFarmLocation} onChange={(e) => setEdFarmLocation(e.target.value)} />
            </div>
            <div className="sm:col-span-2">
              <label className="block font-semibold">Remarks</label>
              <input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edRemarks} onChange={(e) => setEdRemarks(e.target.value)} />
            </div>
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setShowEditModal(false)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button
              type="button"
              disabled={updateMemberMutation.isPending || !edFirstName.trim() || !edLastName.trim()}
              onClick={() => updateMemberMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {updateMemberMutation.isPending ? 'Saving...' : 'Save Member Profile'}
            </button>
          </div>
        </div>
      </ModalDialog>

      {/* RA 10173 Member Details Confirmation Modal */}
      <ModalDialog
        open={showPiiConfirmModal && Boolean(activeProfile)}
        title={`Confirm Access to Full Member Details — ${activeProfile?.memberCode ?? ''}`}
        onClose={() => {
          setShowPiiConfirmModal(false);
          setPiiPassword('');
          setPiiModalError(null);
        }}
      >
        <form
          className="space-y-4 text-xs"
          onSubmit={(e) => {
            e.preventDefault();
            revealPiiMutation.mutate();
          }}
        >
          <div className="rounded-md border border-[#C5D4E6] bg-[#EEF4FA] p-3 text-[#1E3A5F]">
            <p className="font-bold">
              Confirming as: {currentUserFullName || currentUsername || formatRoleLabel(userRole)} ({formatRoleLabel(userRole)})
            </p>
            <p className="mt-1 text-[11px] text-[#2B4360]">
              Enter your login password to uncover the masked demographic &amp; agricultural profile for <strong>{activeProfile?.fullName}</strong>. Under RA 10173, this access is logged in the immutable Audit Trail.
            </p>
          </div>

          {piiModalError ? (
            <div role="alert" className="rounded border border-rose-200 bg-rose-50 px-3 py-2 text-xs font-medium text-rose-800">
              {piiModalError}
            </div>
          ) : null}

          <div>
            <p className="font-semibold text-[#20252B]">Quick Reason</p>
            <div className="mt-1.5 flex flex-wrap gap-1.5">
              {['Member verification', 'Loan evaluation', 'Profile update', 'CDA / Audit review'].map((preset) => (
                <button
                  key={preset}
                  type="button"
                  onClick={() => setPiiReason(preset)}
                  className={`rounded-full border px-2.5 py-1 text-[11px] font-semibold transition-colors ${
                    piiReason === preset
                      ? 'border-[#1E3A5F] bg-[#1E3A5F] text-white'
                      : 'border-[#C9CFD7] bg-white text-[#1E3A5F] hover:bg-[#EEF4FA]'
                  }`}
                >
                  {preset}
                </button>
              ))}
            </div>
          </div>

          <div>
            <label htmlFor="pii-reason-modal" className="block font-semibold text-[#20252B]">
              Documented Business Reason *
            </label>
            <input
              id="pii-reason-modal"
              placeholder="e.g. Member verification at office counter"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-xs"
              value={piiReason}
              onChange={(e) => setPiiReason(e.target.value)}
              required
            />
          </div>

          <div>
            <label htmlFor="pii-password-modal" className="block font-semibold text-[#20252B]">
              Your Account Password ({currentUsername || formatRoleLabel(userRole)}) *
            </label>
            <input
              id="pii-password-modal"
              type="password"
              autoComplete="current-password"
              placeholder="Re-enter your login password to uncover"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-2 text-xs"
              value={piiPassword}
              onChange={(e) => setPiiPassword(e.target.value)}
              required
            />
          </div>

          <div className="flex justify-end gap-2 pt-1">
            <button
              type="button"
              onClick={() => {
                setShowPiiConfirmModal(false);
                setPiiPassword('');
                setPiiModalError(null);
              }}
              className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]"
            >
              Cancel
            </button>
            <button
              type="submit"
              disabled={revealPiiMutation.isPending || piiReason.trim().length < 4 || !piiPassword}
              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              <Unlock className="h-3.5 w-3.5" />
              {revealPiiMutation.isPending
                ? 'Verifying...'
                : `Confirm & Reveal as ${currentUsername || formatRoleLabel(userRole)}`}
            </button>
          </div>
        </form>
      </ModalDialog>
    </div>
  );
}
