import { useEffect, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Search, X } from 'lucide-react';
import { apiRequest } from './apiClient';
import { formatStatusLabel } from './coopLabels';

export type BadgeTone = 'emerald' | 'amber' | 'rose' | 'navy' | 'slate';

function resolveStatusTone(status: string): BadgeTone {
  switch (status) {
    case 'LIVE_OPERATIONS':
    case 'ACTIVE':
    case 'APPROVED':
    case 'PAID':
    case 'PAID_OFF':
    case 'POSTED':
    case 'VERIFIED':
    case 'COMPLETED':
    case 'RECEIPT':
    case 'TRANSFER_IN':
    case 'RECONCILED':
      return 'emerald';
    case 'PENDING_APPROVAL':
    case 'APPLIED':
    case 'PARTIALLY_PAID':
    case 'SUGGESTED':
    case 'DRAFT':
    case 'TIER_2_FINANCIAL':
    case 'OPENING':
      return 'amber';
    case 'PAST_DUE':
    case 'UNDER_COLLECTION':
    case 'WRITTEN_OFF':
    case 'VOIDED':
    case 'REVERSED':
    case 'UNPAID':
    case 'REJECTED':
    case 'FAILED':
    case 'SUSPENDED':
    case 'DISBURSEMENT':
    case 'TRANSFER_OUT':
    case 'VARIANCE':
    case 'LOCKED':
      return 'rose';
    case 'RESTRUCTURED':
    case 'REGULAR':
    case 'CBU':
    case 'SAVINGS':
      return 'navy';
    default:
      return 'slate';
  }
}

const TONE_CLASSES: Record<BadgeTone, string> = {
  emerald: 'border-emerald-200 bg-emerald-50 text-emerald-800',
  amber: 'border-amber-200 bg-amber-50 text-amber-800',
  rose: 'border-rose-200 bg-rose-50 text-rose-800',
  navy: 'border-[#C5D4E6] bg-[#EEF4FA] text-[#1E3A5F]',
  slate: 'border-[#DCE0E6] bg-[#F4F5F7] text-[#475467]',
};

export function StatusBadge({
  status,
  label,
  tone,
}: {
  status: string;
  label?: string;
  tone?: BadgeTone;
}) {
  const resolved = tone ?? resolveStatusTone(status);
  return (
    <span
      className={`inline-flex items-center rounded-full border px-2.5 py-0.5 text-[11px] font-semibold whitespace-nowrap ${TONE_CLASSES[resolved]}`}
    >
      {label ?? formatStatusLabel(status)}
    </span>
  );
}

export function NoticeBanner({
  tone = 'info',
  message,
  onDismiss,
}: {
  tone?: 'info' | 'success' | 'warning' | 'error';
  message: string;
  onDismiss?: () => void;
}) {
  const styles = {
    info: 'border-[#C5D4E6] bg-[#EEF4FA] text-[#1E3A5F]',
    success: 'border-emerald-200 bg-emerald-50 text-emerald-800',
    warning: 'border-amber-200 bg-amber-50 text-amber-900',
    error: 'border-rose-200 bg-rose-50 text-rose-800',
  }[tone];

  return (
    <div
      role={tone === 'error' ? 'alert' : 'status'}
      className={`flex items-start justify-between gap-3 rounded-md border px-3.5 py-2.5 text-xs font-medium ${styles}`}
    >
      <span>{message}</span>
      {onDismiss ? (
        <button
          type="button"
          onClick={onDismiss}
          aria-label="Dismiss message"
          className="rounded p-0.5 opacity-70 hover:opacity-100"
        >
          <X className="h-3.5 w-3.5" />
        </button>
      ) : null}
    </div>
  );
}

export function EmptyState({
  title,
  description,
  action,
}: {
  title: string;
  description: string;
  action?: ReactNode;
}) {
  return (
    <div className="rounded-md border border-dashed border-[#D5DAE0] bg-[#FAFBF9] px-5 py-8 text-center">
      <p className="text-sm font-semibold text-[#1E3A5F]">{title}</p>
      <p className="mx-auto mt-1 max-w-md text-xs text-[#596375]">{description}</p>
      {action ? <div className="mt-3 flex justify-center">{action}</div> : null}
    </div>
  );
}

export function SlideOverDrawer({
  open,
  title,
  subtitle,
  onClose,
  headerActions,
  children,
}: {
  open: boolean;
  title: string;
  subtitle?: string;
  onClose: () => void;
  headerActions?: ReactNode;
  children: ReactNode;
}) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 flex justify-end bg-slate-950/40" role="dialog" aria-modal="true" aria-label={title}>
      <div className="fixed inset-0" onClick={onClose} aria-hidden="true" />
      <div className="relative z-10 flex h-full w-full max-w-2xl flex-col bg-white shadow-xl">
        <div className="flex items-start justify-between gap-3 border-b border-[#E2E5E9] bg-[#FAFBF9] px-5 py-4">
          <div className="min-w-0">
            <h3 className="truncate text-base font-bold text-[#1E3A5F]">{title}</h3>
            {subtitle ? <p className="mt-0.5 text-xs text-[#596375]">{subtitle}</p> : null}
          </div>
          <div className="flex shrink-0 items-center gap-2">
            {headerActions}
            <button
              type="button"
              onClick={onClose}
              aria-label="Close drawer"
              className="rounded border border-[#D5DAE0] bg-white p-1.5 text-[#596375] hover:bg-[#F4F5F7] hover:text-[#20252B]"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>
        <div className="flex-1 overflow-y-auto p-5">{children}</div>
      </div>
    </div>
  );
}

export function ModalDialog({
  open,
  title,
  subtitle,
  onClose,
  children,
}: {
  open: boolean;
  title: string;
  subtitle?: string;
  onClose: () => void;
  children: ReactNode;
}) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/45 p-4" role="dialog" aria-modal="true" aria-label={title}>
      <div className="fixed inset-0" onClick={onClose} aria-hidden="true" />
      <div className="relative z-10 w-full max-w-lg rounded-lg border border-[#E2E5E9] bg-white shadow-xl">
        <div className="flex items-start justify-between gap-3 border-b border-[#E2E5E9] px-5 py-4">
          <div>
            <h3 className="text-base font-bold text-[#1E3A5F]">{title}</h3>
            {subtitle ? <p className="mt-0.5 text-xs text-[#596375]">{subtitle}</p> : null}
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close modal"
            className="rounded border border-[#D5DAE0] p-1 text-[#596375] hover:bg-[#F4F5F7]"
          >
            <X className="h-4 w-4" />
          </button>
        </div>
        <div className="p-5">{children}</div>
      </div>
    </div>
  );
}

export interface MemberLookupItem {
  id: string;
  memberCode: string;
  fullName: string;
  membershipType: string;
  membershipStatus: string;
}

export function MemberAutocomplete({
  id,
  value,
  selectedLabel,
  onSelect,
  placeholder = 'Type member code or name...',
  disabled = false,
}: {
  id?: string;
  value: string;
  selectedLabel?: string;
  onSelect: (member: MemberLookupItem | null) => void;
  placeholder?: string;
  disabled?: boolean;
}) {
  const [queryText, setQueryText] = useState('');
  const [debouncedQuery, setDebouncedQuery] = useState('');
  const [open, setOpen] = useState(false);

  useEffect(() => {
    const t = window.setTimeout(() => setDebouncedQuery(queryText.trim()), 200);
    return () => window.clearTimeout(t);
  }, [queryText]);

  const searchQuery = useQuery({
    queryKey: ['member-autocomplete', debouncedQuery],
    queryFn: () => {
      const qs = new URLSearchParams({ limit: '25' });
      if (debouncedQuery) qs.set('search', debouncedQuery);
      return apiRequest<MemberLookupItem[]>(`/api/v1/members?${qs.toString()}`);
    },
    enabled: open && !disabled,
  });

  if (value && selectedLabel) {
    return (
      <div className="mt-1 flex items-center justify-between gap-2 rounded border border-[#1E3A5F] bg-[#EEF4FA] px-3 py-1.5 text-sm">
        <span className="truncate font-medium text-[#1E3A5F]">{selectedLabel}</span>
        {!disabled ? (
          <button
            type="button"
            aria-label="Clear selected member"
            onClick={() => {
              onSelect(null);
              setQueryText('');
              setOpen(true);
            }}
            className="rounded p-0.5 text-[#1E3A5F] hover:bg-white/70"
          >
            <X className="h-3.5 w-3.5" />
          </button>
        ) : null}
      </div>
    );
  }

  return (
    <div className="relative mt-1">
      <Search className="pointer-events-none absolute left-2.5 top-2.5 h-3.5 w-3.5 text-[#596375]" />
      <input
        id={id}
        type="text"
        disabled={disabled}
        placeholder={placeholder}
        className="w-full rounded border border-[#C9CFD7] bg-white py-1.5 pl-8 pr-3 text-sm disabled:bg-[#F4F5F7]"
        value={queryText}
        onFocus={() => setOpen(true)}
        onBlur={() => window.setTimeout(() => setOpen(false), 180)}
        onChange={(e) => {
          setQueryText(e.target.value);
          setOpen(true);
        }}
      />
      {open && !disabled ? (
        <div className="absolute z-40 mt-1 max-h-60 w-full overflow-y-auto rounded-md border border-[#C9CFD7] bg-white shadow-lg">
          {searchQuery.isPending ? (
            <p className="px-3 py-2 text-xs text-[#596375]">Searching members...</p>
          ) : (searchQuery.data ?? []).length === 0 ? (
            <p className="px-3 py-2 text-xs text-[#596375]">No matching members found.</p>
          ) : (
            (searchQuery.data ?? []).map((m) => (
              <button
                key={m.id}
                type="button"
                onMouseDown={(e) => {
                  e.preventDefault();
                  onSelect(m);
                  setQueryText('');
                  setOpen(false);
                }}
                className="flex w-full items-center justify-between gap-2 border-b border-[#F0F2F5] px-3 py-2 text-left text-xs hover:bg-[#EEF4FA] last:border-b-0"
              >
                <span className="truncate">
                  <strong className="font-mono text-[#1E3A5F]">{m.memberCode}</strong> — {m.fullName}
                </span>
                <StatusBadge status={m.membershipStatus} />
              </button>
            ))
          )}
        </div>
      ) : null}
    </div>
  );
}
