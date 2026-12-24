import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Lock, ScrollText } from 'lucide-react';
import { apiRequest } from '../../shared/apiClient';
import { EmptyState, NoticeBanner, StatusBadge } from '../../shared/components';
import { formatRoleLabel, hasRole, ROLES } from '../../shared/coopLabels';

interface AuditEvent {
  id: string;
  occurredAtUtc: string;
  businessDate: string;
  moduleName: string;
  actionName: string;
  actorUsername: string;
  actorRole: string;
  referenceNo: string | null;
  boardResolutionRef: string | null;
  summary: string;
}

interface PiiAccessLog {
  id: string;
  occurredAtUtc: string;
  actorUsername: string;
  actorRole: string;
  accessScope: string;
  memberId: string | null;
  reason: string;
}

export function AuditTrailPage({ userRole }: { userRole: string }) {
  const [tab, setTab] = useState<'events' | 'pii'>('events');
  const canViewPiiLog = hasRole(userRole, [ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const activeTab = canViewPiiLog ? tab : 'events';

  const eventsQuery = useQuery({
    queryKey: ['audit-events-full'],
    queryFn: () => apiRequest<AuditEvent[]>('/api/v1/audit/events?limit=100'),
  });

  const piiQuery = useQuery({
    queryKey: ['audit-pii-logs'],
    queryFn: () => apiRequest<PiiAccessLog[]>('/api/v1/audit/pii-access?limit=100'),
    enabled: canViewPiiLog,
  });

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-lg font-bold text-[#1E3A5F]">Append-Only Audit Trail &amp; RA 10173 Privacy Log</h2>
        <p className="text-xs text-[#596375]">
          Database-enforced immutable ledger of every financial posting, policy change, staff action, and member PII reveal/export.
        </p>
      </div>

      <div className="flex gap-2 border-b border-[#E2E5E9] pb-2">
        <button
          type="button"
          onClick={() => setTab('events')}
          className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
            activeTab === 'events' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
          }`}
        >
          <ScrollText className="h-3.5 w-3.5" />
          Operational Audit Events ({(eventsQuery.data ?? []).length})
        </button>
        {canViewPiiLog ? (
          <button
            type="button"
            onClick={() => setTab('pii')}
            className={`inline-flex items-center gap-1.5 rounded px-3.5 py-2 text-xs font-semibold ${
              activeTab === 'pii' ? 'bg-[#1E3A5F] text-white' : 'text-[#596375] hover:bg-white'
            }`}
          >
            <Lock className="h-3.5 w-3.5" />
            RA 10173 PII Access Log ({(piiQuery.data ?? []).length})
          </button>
        ) : null}
      </div>

      {activeTab === 'events' ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          {eventsQuery.isError ? (
            <NoticeBanner
              tone="error"
              message={eventsQuery.error instanceof Error ? eventsQuery.error.message : 'Unable to load operational audit events.'}
            />
          ) : eventsQuery.isPending ? (
            <p className="text-xs text-[#596375]">Loading operational audit events...</p>
          ) : (eventsQuery.data ?? []).length === 0 ? (
            <EmptyState title="No audit events yet" description="System and operational events will appear here automatically." />
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2 whitespace-nowrap">Business Date</th>
                    <th className="px-3 py-2">Module</th>
                    <th className="px-3 py-2">Action</th>
                    <th className="px-3 py-2">Staff Actor</th>
                    <th className="px-3 py-2">Ref / Board Res.</th>
                    <th className="px-3 py-2">Summary</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(eventsQuery.data ?? []).map((ev) => (
                    <tr key={ev.id}>
                      <td className="px-3 py-2 font-mono whitespace-nowrap">{ev.businessDate}</td>
                      <td className="px-3 py-2 font-semibold text-[#1E3A5F] whitespace-nowrap">{ev.moduleName}</td>
                      <td className="px-3 py-2 whitespace-nowrap">{ev.actionName}</td>
                      <td className="px-3 py-2 whitespace-nowrap">
                        {ev.actorUsername}{' '}
                        <span className="text-[#596375]">({formatRoleLabel(ev.actorRole)})</span>
                      </td>
                      <td className="px-3 py-2 font-mono text-[#596375] whitespace-nowrap">
                        {ev.boardResolutionRef ?? ev.referenceNo ?? '—'}
                      </td>
                      <td className="px-3 py-2 text-[#20252B]">{ev.summary}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      ) : (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          {piiQuery.isError ? (
            <NoticeBanner
              tone="error"
              message={piiQuery.error instanceof Error ? piiQuery.error.message : 'Unable to load RA 10173 PII access log.'}
            />
          ) : piiQuery.isPending ? (
            <p className="text-xs text-[#596375]">Loading RA 10173 PII access log...</p>
          ) : (piiQuery.data ?? []).length === 0 ? (
            <EmptyState
              title="No RA 10173 PII reveals or PDF exports recorded"
              description="Whenever authorized staff reveal masked member PII or generate a Member SOA / Loan Disclosure PDF, it is logged here."
            />
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left text-xs">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-3 py-2 whitespace-nowrap">Timestamp (UTC)</th>
                    <th className="px-3 py-2">Actor</th>
                    <th className="px-3 py-2">Access Scope</th>
                    <th className="px-3 py-2">Documented Reason</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(piiQuery.data ?? []).map((log) => (
                    <tr key={log.id}>
                      <td className="px-3 py-2 font-mono whitespace-nowrap">{log.occurredAtUtc.slice(0, 19).replace('T', ' ')}</td>
                      <td className="px-3 py-2 whitespace-nowrap">
                        {log.actorUsername}{' '}
                        <span className="text-[#596375]">({formatRoleLabel(log.actorRole)})</span>
                      </td>
                      <td className="px-3 py-2"><StatusBadge status="REGULAR" label={log.accessScope} tone="navy" /></td>
                      <td className="px-3 py-2">{log.reason}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}
    </div>
  );
}
