import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest, formatPhp } from '../../shared/apiClient';

interface DryRunPreview {
  isValid: boolean;
  memberRowCount: number;
  openingLoanCount: number;
  totalOpeningCbu: number;
  totalOpeningSavings: number;
  totalOpeningLoansReceivable: number;
  totalOpeningCashBank: number;
  errors: { fileKind: string; rowNumber: number; field: string; message: string }[];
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

export function MigrationAndBackupsPage() {
  const qc = useQueryClient();
  const [cutOffDate, setCutOffDate] = useState('2026-07-01');
  const [membersCsv, setMembersCsv] = useState('');
  const [balancesCsv, setBalancesCsv] = useState('');
  const [cashBankCsv, setCashBankCsv] = useState('account_code,opening_balance\nCASH_ON_HAND,25000.00\nBANK_GENERAL,100000.00');
  const [boardRes, setBoardRes] = useState('BR-2026-LOCK-01');
  const [pilotNotes, setPilotNotes] = useState('Verified all pilot member balances against physical passbooks.');
  const [preview, setPreview] = useState<DryRunPreview | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  const backupsQuery = useQuery({
    queryKey: ['audit-backups'],
    queryFn: () => apiRequest<BackupRun[]>('/api/v1/audit/backups?limit=20'),
  });

  const validateMutation = useMutation({
    mutationFn: () =>
      apiRequest<DryRunPreview>('/api/v1/migration/validate', {
        method: 'POST',
        body: JSON.stringify({ cutOffDate, membersCsv, openingBalancesCsv: balancesCsv, cashBankCsv }),
      }),
    onSuccess: (res) => {
      setPreview(res);
      setMessage(res.isValid ? `Validation passed (${res.memberRowCount} members ready).` : `Validation blocked: ${res.errors.length} error(s).`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const pilotImport = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/pilot-import', {
        method: 'POST',
        body: JSON.stringify({ cutOffDate, membersCsv, openingBalancesCsv: balancesCsv, cashBankCsv }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setMessage('Pilot import completed (10-20 members). Review balances and click Sign-Off Pilot before full cut-off.');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const pilotSignOff = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/pilot-signoff', {
        method: 'POST',
        body: JSON.stringify({ notes: pilotNotes }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setMessage('Pilot signed off. System is ready for Full Cut-Off Import (prepared by Bookkeeper or second user).');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const fullCutOffImport = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/cutoff-import', {
        method: 'POST',
        body: JSON.stringify({ cutOffDate, membersCsv, openingBalancesCsv: balancesCsv, cashBankCsv }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setMessage('Full cut-off import completed. Proceed to dual-controlled Opening Balance Lock.');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const lockOpeningBalances = useMutation({
    mutationFn: () =>
      apiRequest('/api/v1/migration/lock-opening-balances', {
        method: 'POST',
        body: JSON.stringify({ boardResolutionRef: boardRes, remarks: 'Verified 5-way subledger parity and Trial Balance == 0.00.' }),
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['office-profile'] });
      setMessage('Opening Balance Lock APPROVED. System transitioned to LIVE_OPERATIONS.');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const runBackup = useMutation({
    mutationFn: () => apiRequest('/api/v1/ops/backups/run', { method: 'POST' }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['audit-backups'] });
      setMessage('AES-256-GCM encrypted PostgreSQL backup completed.');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const verifyBackup = useMutation({
    mutationFn: (backupFileName: string) =>
      apiRequest<{ summary: string }>('/api/v1/ops/backups/verify', {
        method: 'POST',
        body: JSON.stringify({ backupFileName }),
      }),
    onSuccess: (res) => {
      qc.invalidateQueries({ queryKey: ['audit-backups'] });
      setMessage(res.summary);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  return (
    <div className="space-y-4">
      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="text-base font-bold text-[#24364B]">Hybrid Cut-Off Migration Wizard &amp; Opening Balance Lock</h2>
            <p className="mt-1 text-xs text-[#596375]">
              Download standardized CSV templates, validate for column shifts &amp; duplicates, execute mandatory 10–20 member pilot sign-off, import full cut-off, and lock Opening Balances at 0.00 variance.
            </p>
          </div>
          <div className="flex flex-wrap gap-2 text-xs">
            <a href="/api/v1/migration/templates/members" className="rounded border border-[#24364B] px-2.5 py-1 font-semibold text-[#24364B]">Members CSV</a>
            <a href="/api/v1/migration/templates/opening-balances" className="rounded border border-[#24364B] px-2.5 py-1 font-semibold text-[#24364B]">Balances CSV</a>
            <a href="/api/v1/migration/templates/cash-bank" className="rounded border border-[#24364B] px-2.5 py-1 font-semibold text-[#24364B]">Cash/Bank CSV</a>
          </div>
        </div>

        {message ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{message}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 md:grid-cols-3">
          <div>
            <label htmlFor="mig-date" className="block text-xs font-semibold">Cut-Off Date</label>
            <input id="mig-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={cutOffDate} onChange={(e) => setCutOffDate(e.target.value)} />
          </div>
          <div>
            <label htmlFor="mig-br" className="block text-xs font-semibold">Lock Board Resolution Ref</label>
            <input id="mig-br" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={boardRes} onChange={(e) => setBoardRes(e.target.value)} />
          </div>
          <div>
            <label htmlFor="mig-pilot-notes" className="block text-xs font-semibold">Pilot Sign-Off Notes</label>
            <input id="mig-pilot-notes" className="mt-1 w-full rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={pilotNotes} onChange={(e) => setPilotNotes(e.target.value)} />
          </div>
        </div>

        <div className="mt-3 flex flex-wrap gap-2">
          <button type="button" disabled={validateMutation.isPending} className="rounded border border-[#24364B] px-3 py-1.5 text-xs font-semibold text-[#24364B] disabled:opacity-50" onClick={() => validateMutation.mutate()}>1. Dry-Run Validate</button>
          <button type="button" disabled={pilotImport.isPending} className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50" onClick={() => pilotImport.mutate()}>2. Pilot Import (10–20)</button>
          <button type="button" disabled={pilotSignOff.isPending} className="rounded border border-[#315E91] px-3 py-1.5 text-xs font-semibold text-[#315E91] disabled:opacity-50" onClick={() => pilotSignOff.mutate()}>3. Sign-Off Pilot</button>
          <button type="button" disabled={fullCutOffImport.isPending} className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50" onClick={() => fullCutOffImport.mutate()}>4. Full Cut-Off Import</button>
          <button type="button" disabled={lockOpeningBalances.isPending} className="rounded bg-[#315E91] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50" onClick={() => lockOpeningBalances.mutate()}>5. Lock Opening Balances</button>
        </div>

        <div className="mt-3 grid grid-cols-1 gap-3 md:grid-cols-3">
          <textarea aria-label="Members CSV" rows={4} placeholder="Paste Members CSV..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={membersCsv} onChange={(e) => setMembersCsv(e.target.value)} />
          <textarea aria-label="Opening Balances CSV" rows={4} placeholder="Paste Opening Balances CSV..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={balancesCsv} onChange={(e) => setBalancesCsv(e.target.value)} />
          <textarea aria-label="Cash Bank CSV" rows={4} placeholder="Paste Cash/Bank CSV..." className="rounded border border-[#C9CFD7] p-2 font-mono text-[11px]" value={cashBankCsv} onChange={(e) => setCashBankCsv(e.target.value)} />
        </div>

        {preview ? (
          <div className="mt-3 rounded border border-[#E2E5E9] bg-[#F7F7F5] p-3 text-xs">
            <p className="font-semibold">
              Dry-Run: {preview.memberRowCount} members | {preview.openingLoanCount} loans | CBU {formatPhp(preview.totalOpeningCbu)} | Savings {formatPhp(preview.totalOpeningSavings)} | Loans {formatPhp(preview.totalOpeningLoansReceivable)} | Cash/Bank {formatPhp(preview.totalOpeningCashBank)}
            </p>
            {preview.errors.length > 0 ? (
              <ul className="mt-2 list-disc pl-4 text-[#992F2F]">
                {preview.errors.slice(0, 10).map((e, idx) => (
                  <li key={idx}>[{e.fileKind} row {e.rowNumber} {e.field}] {e.message}</li>
                ))}
              </ul>
            ) : null}
          </div>
        ) : null}
      </div>

      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex items-center justify-between gap-2">
          <div>
            <h3 className="text-sm font-bold text-[#24364B]">AES-256-GCM Encrypted PostgreSQL Backups &amp; Restore Drills</h3>
            <p className="text-xs text-[#596375]">Automated compressed pg_dump encrypted with AES-256-GCM + SHA-256 verification sidecar.</p>
          </div>
          <button type="button" className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white" onClick={() => runBackup.mutate()}>
            Run Encrypted Backup Now
          </button>
        </div>

        <div className="mt-3 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-2 py-1.5">Type</th>
                <th className="px-2 py-1.5">Status</th>
                <th className="px-2 py-1.5">Verified</th>
                <th className="px-2 py-1.5">SHA-256</th>
                <th className="px-2 py-1.5">Notes</th>
                <th className="px-2 py-1.5">Drill</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9]">
              {(backupsQuery.data ?? []).map((b) => (
                <tr key={b.id}>
                  <td className="px-2 py-1.5 font-semibold">{b.backupType}</td>
                  <td className="px-2 py-1.5">{b.status}</td>
                  <td className="px-2 py-1.5">{b.verified ? 'YES' : 'NO'}</td>
                  <td className="px-2 py-1.5 font-mono">{b.sha256Hash ? b.sha256Hash.slice(0, 16) + '...' : '—'}</td>
                  <td className="px-2 py-1.5">{b.notes ?? '—'}</td>
                  <td className="px-2 py-1.5">
                    {b.filePath.endsWith('.dcbackup') ? (
                      <button
                        type="button"
                        disabled={verifyBackup.isPending}
                        className="rounded border border-[#24364B] px-2 py-0.5 text-[11px] font-semibold text-[#24364B] disabled:opacity-50"
                        onClick={() => verifyBackup.mutate(b.filePath)}
                      >
                        Verify Restore
                      </button>
                    ) : '—'}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
