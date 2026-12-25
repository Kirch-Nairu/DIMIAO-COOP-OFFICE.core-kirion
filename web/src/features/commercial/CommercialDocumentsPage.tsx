import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Banknote, ChevronLeft, ChevronRight, PackagePlus, Pencil, RotateCcw, Search, ShoppingBag } from 'lucide-react';
import { apiRequest, apiRequestPaged, createIdempotencyKey, formatPhp, getManilaBusinessDate } from '../../shared/apiClient';
import { EmptyState, MemberAutocomplete, ModalDialog, NoticeBanner, StatusBadge } from '../../shared/components';
import { hasRole, ROLES } from '../../shared/coopLabels';

interface CatalogItem {
  id: string;
  itemCode: string;
  itemName: string;
  itemCategory: string;
  unitOfMeasure: string;
  defaultUnitPrice: number;
  isActive: boolean;
  allowPriceOverride: boolean;
}

interface InvoiceVoidRequest {
  id: string;
  invoiceId: string;
  businessDate: string;
  reason: string;
  status: string;
}

interface MemberAnnualPatronageRow {
  memberId: string;
  memberCode: string;
  fullName: string;
  fiscalYear: number;
  commercialPurchasesTotal: number;
  openTradeArBalance: number;
  loanInterestPaidIncluded: number;
  totalPatronageBase: number;
}

interface Invoice {
  id: string;
  invoiceNo: string;
  memberId: string | null;
  buyerName: string;
  itemName: string;
  businessDate: string;
  quantity: number;
  unitPrice: number;
  totalAmount: number;
  amountPaid: number;
  balanceDue: number;
  paymentStatus: string;
  orSiRef: string | null;
}

interface CashBankAccount {
  id: string;
  accountCode: string;
  accountName: string;
}

export function CommercialDocumentsPage({ userRole }: { userRole?: string }) {
  const qc = useQueryClient();
  const canManageCatalog = hasRole(userRole, [ROLES.BranchHead, ROLES.Bookkeeper, ROLES.SystemAdmin]);
  const canViewPatronageSummary = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.AuditOversight, ROLES.SystemAdmin]);
  const canApproveVoid = hasRole(userRole, [ROLES.Bookkeeper, ROLES.BranchHead, ROLES.SystemAdmin]);

  // Sale Invoice form
  const [isWalkIn, setIsWalkIn] = useState(false);
  const [memberId, setMemberId] = useState('');
  const [selectedMemberLabel, setSelectedMemberLabel] = useState('');
  const [buyerName, setBuyerName] = useState('');
  const [itemId, setItemId] = useState('');
  const [quantity, setQuantity] = useState('1');
  const [unitPriceOverride, setUnitPriceOverride] = useState('');
  const [amountPaid, setAmountPaid] = useState('');
  const [cashBankAccountId, setCashBankAccountId] = useState('');
  const [orSiRef, setOrSiRef] = useState('');
  const [businessDate, setBusinessDate] = useState(getManilaBusinessDate());
  const [saleIdemKey, setSaleIdemKey] = useState(() => createIdempotencyKey());
  const [invoiceSearch, setInvoiceSearch] = useState('');
  const [invoicePage, setInvoicePage] = useState(1);
  const invoicePageSize = 25;

  // Edit catalog item modal
  const [editCatItem, setEditCatItem] = useState<CatalogItem | null>(null);
  const [edCatName, setEdCatName] = useState('');
  const [edCatUom, setEdCatUom] = useState('');
  const [edCatPrice, setEdCatPrice] = useState('');
  const [edCatActive, setEdCatActive] = useState(true);
  const [edCatOverride, setEdCatOverride] = useState(false);

  // Void invoice modal & annual patronage toggle
  const [voidTarget, setVoidTarget] = useState<Invoice | null>(null);
  const [voidReason, setVoidReason] = useState('');
  const [showPatronageYear, setShowPatronageYear] = useState(false);
  const [patronageYear, setPatronageYear] = useState(String(new Date().getFullYear()));

  // Add Catalog Item modal
  const [showAddCatalog, setShowAddCatalog] = useState(false);
  const [catCode, setCatCode] = useState('');
  const [catName, setCatName] = useState('');
  const [catCategory, setCatCategory] = useState<'PRODUCT' | 'SERVICE'>('PRODUCT');
  const [catUom, setCatUom] = useState('sack');
  const [catPrice, setCatPrice] = useState('');

  // Collect AR Balance modal
  const [settlingInvoice, setSettlingInvoice] = useState<Invoice | null>(null);
  const [settleAmount, setSettleAmount] = useState('');
  const [settleOrRef, setSettleOrRef] = useState('');
  const [settleIdemKey, setSettleIdemKey] = useState(() => createIdempotencyKey());

  const [notice, setNotice] = useState<{ tone: 'info' | 'success' | 'error'; text: string } | null>(null);

  const catalogQuery = useQuery({
    queryKey: ['comm-catalog'],
    queryFn: () => apiRequest<CatalogItem[]>('/api/v1/commercial/catalog'),
  });

  const invoicesQuery = useQuery({
    queryKey: ['comm-invoices', invoiceSearch, invoicePage],
    queryFn: () => {
      const qs = new URLSearchParams({ page: String(invoicePage), pageSize: String(invoicePageSize) });
      if (invoiceSearch.trim()) qs.set('search', invoiceSearch.trim());
      return apiRequestPaged<Invoice>(`/api/v1/commercial/invoices?${qs.toString()}`);
    },
  });

  const treasuryQuery = useQuery({
    queryKey: ['comm-treasury'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const voidsQuery = useQuery({
    queryKey: ['comm-voids'],
    queryFn: () => apiRequest<InvoiceVoidRequest[]>('/api/v1/commercial/voids?status=PENDING_APPROVAL'),
  });

  const patronageSummaryQuery = useQuery({
    queryKey: ['comm-patronage-summary', patronageYear],
    queryFn: () => apiRequest<MemberAnnualPatronageRow[]>(`/api/v1/commercial/patronage/summary?fiscalYear=${patronageYear}`),
    enabled: showPatronageYear && canViewPatronageSummary,
  });

  const catalog = catalogQuery.data ?? [];
  const activeCatalog = catalog.filter((c) => c.isActive);
  const effectiveItemId = itemId || (activeCatalog[0]?.id ?? '');
  const selectedItem = activeCatalog.find((c) => c.id === effectiveItemId) ?? catalog.find((c) => c.id === effectiveItemId);
  const effectiveCashId = cashBankAccountId || (treasuryQuery.data?.[0]?.id ?? '');

  const parsedQty = Math.max(0, Number(quantity) || 0);
  const effectiveUnitPrice =
    selectedItem?.allowPriceOverride && unitPriceOverride.trim() !== ''
      ? Math.max(0, Number(unitPriceOverride) || 0)
      : (selectedItem?.defaultUnitPrice ?? 0);
  const previewTotal = selectedItem ? parsedQty * effectiveUnitPrice : 0;
  const parsedPaid = amountPaid === '' ? previewTotal : Math.max(0, Number(amountPaid) || 0);
  const previewBalance = Math.max(0, previewTotal - parsedPaid);

  const seedCatalog = useMutation({
    mutationFn: () => apiRequest('/api/v1/commercial/catalog/seed-defaults', { method: 'POST' }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['comm-catalog'] });
      setNotice({ tone: 'success', text: 'Default cooperative trading catalog loaded.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const addCatalogMutation = useMutation({
    mutationFn: () =>
      apiRequest<CatalogItem>('/api/v1/commercial/catalog', {
        method: 'POST',
        body: JSON.stringify({
          itemCode: catCode.trim().toUpperCase(),
          itemName: catName.trim(),
          itemCategory: catCategory,
          unitOfMeasure: catUom.trim(),
          defaultUnitPrice: Number(catPrice),
        }),
      }),
    onSuccess: (item) => {
      qc.invalidateQueries({ queryKey: ['comm-catalog'] });
      setShowAddCatalog(false);
      setCatCode('');
      setCatName('');
      setCatPrice('');
      setItemId(item.id);
      setNotice({ tone: 'success', text: `Added catalog item ${item.itemCode} — ${item.itemName}.` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const updateCatalogMutation = useMutation({
    mutationFn: () => {
      if (!editCatItem) return Promise.reject(new Error('No item selected.'));
      return apiRequest<CatalogItem>(`/api/v1/commercial/catalog/${editCatItem.id}`, {
        method: 'PUT',
        body: JSON.stringify({
          itemName: edCatName.trim(),
          unitOfMeasure: edCatUom.trim(),
          defaultUnitPrice: Number(edCatPrice),
          isActive: edCatActive,
          allowPriceOverride: edCatOverride,
        }),
      });
    },
    onSuccess: (updated) => {
      setEditCatItem(null);
      qc.invalidateQueries({ queryKey: ['comm-catalog'] });
      setNotice({ tone: 'success', text: `Updated catalog item ${updated.itemCode} (${formatPhp(updated.defaultUnitPrice)}).` });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const requestVoidMutation = useMutation({
    mutationFn: () => {
      if (!voidTarget) return Promise.reject(new Error('No invoice selected.'));
      return apiRequest(`/api/v1/commercial/invoices/${voidTarget.id}/void-request`, {
        method: 'POST',
        idempotencyKey: `comm-void-req-${voidTarget.id}`,
        body: JSON.stringify({ businessDate: getManilaBusinessDate(), reason: voidReason.trim() }),
      });
    },
    onSuccess: () => {
      setVoidTarget(null);
      setVoidReason('');
      qc.invalidateQueries({ queryKey: ['comm-voids'] });
      setNotice({ tone: 'info', text: 'Invoice void requested. Requires 2nd sign-off (Bookkeeper / Branch Head) to execute.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const approveVoidMutation = useMutation({
    mutationFn: (invoiceId: string) =>
      apiRequest(`/api/v1/commercial/invoices/${invoiceId}/approve`, {
        method: 'POST',
        idempotencyKey: `comm-void-app-${invoiceId}`,
      }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['comm-voids'] });
      qc.invalidateQueries({ queryKey: ['comm-invoices'] });
      qc.invalidateQueries({ queryKey: ['comm-treasury'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Invoice void approved: marked VOIDED, GL & Treasury reversed, BIR serial permanently VOIDED.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const createSaleMutation = useMutation({
    mutationFn: () => {
      if (!effectiveItemId) return Promise.reject(new Error('Select a trading product or service first.'));
      if (!isWalkIn && !memberId) return Promise.reject(new Error('Select a cooperative member or switch to Walk-In Buyer.'));
      if (isWalkIn && !buyerName.trim()) return Promise.reject(new Error('Enter the walk-in buyer name.'));
      return apiRequest<Invoice>('/api/v1/commercial/invoices', {
        method: 'POST',
        idempotencyKey: saleIdemKey,
        body: JSON.stringify({
          memberId: isWalkIn ? null : memberId,
          buyerName: isWalkIn ? buyerName.trim() : null,
          itemId: effectiveItemId,
          businessDate,
          quantity: parsedQty,
          unitPriceOverride: selectedItem?.allowPriceOverride && unitPriceOverride.trim() !== '' ? Number(unitPriceOverride) : null,
          amountPaid: parsedPaid,
          cashBankAccountId: parsedPaid > 0 ? effectiveCashId : null,
          orSiRef: orSiRef.trim() || null,
        }),
      });
    },
    onSuccess: (inv) => {
      setSaleIdemKey(createIdempotencyKey());
      setQuantity('1');
      setUnitPriceOverride('');
      setAmountPaid('');
      setOrSiRef('');
      qc.invalidateQueries({ queryKey: ['comm-invoices'] });
      qc.invalidateQueries({ queryKey: ['comm-treasury'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({
        tone: 'success',
        text: `Invoice ${inv.invoiceNo} posted — Total ${formatPhp(inv.totalAmount)}, Paid ${formatPhp(inv.amountPaid)}, AR Balance ${formatPhp(inv.balanceDue)}.`,
      });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  const settleArMutation = useMutation({
    mutationFn: () => {
      if (!settlingInvoice) return Promise.reject(new Error('No invoice selected.'));
      if (!effectiveCashId) return Promise.reject(new Error('Select a receiving Cash/Bank account.'));
      const amt = Number(settleAmount);
      if (!amt || amt <= 0) return Promise.reject(new Error('Enter a positive collection amount.'));
      return apiRequest(`/api/v1/commercial/invoices/${settlingInvoice.id}/settle`, {
        method: 'POST',
        idempotencyKey: settleIdemKey,
        body: JSON.stringify({
          cashBankAccountId: effectiveCashId,
          businessDate: getManilaBusinessDate(),
          amount: amt,
          orRef: settleOrRef.trim() || null,
        }),
      });
    },
    onSuccess: () => {
      setSettleIdemKey(createIdempotencyKey());
      setSettlingInvoice(null);
      setSettleAmount('');
      setSettleOrRef('');
      qc.invalidateQueries({ queryKey: ['comm-invoices'] });
      qc.invalidateQueries({ queryKey: ['comm-treasury'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      setNotice({ tone: 'success', text: 'Trade AR settlement collected and posted cleanly to GL & Treasury.' });
    },
    onError: (e: Error) => setNotice({ tone: 'error', text: e.message }),
  });

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-[#1E3A5F]">Trading &amp; Commercial Billing</h2>
          <p className="text-xs text-[#596375]">
            Record member patronage sales (Coco Peat, Coco Coir, Bukid Rice, Trucking), manage catalog pricing, and collect open Trade AR.
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          {canViewPatronageSummary ? (
            <a
              href={`/api/v1/exports/patronage.csv?fiscalYear=${patronageYear}`}
              download
              className="inline-flex items-center gap-1.5 rounded border border-[#1E3A5F] px-3 py-2 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
            >
              Export Patronage CSV ({patronageYear})
            </a>
          ) : null}
          {canManageCatalog && catalog.length === 0 ? (
            <button
              type="button"
              disabled={seedCatalog.isPending}
              onClick={() => seedCatalog.mutate()}
              className="rounded border border-[#1E3A5F] px-3 py-1.5 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA] disabled:opacity-50"
            >
              Seed Default Catalog
            </button>
          ) : null}
          {canManageCatalog ? (
            <button
              type="button"
              onClick={() => setShowAddCatalog(true)}
              className="inline-flex items-center gap-1.5 rounded bg-[#1E3A5F] px-3.5 py-2 text-xs font-semibold text-white hover:bg-[#162C49]"
            >
              <PackagePlus className="h-3.5 w-3.5" />
              Add Catalog Item
            </button>
          ) : null}
        </div>
      </div>

      {notice ? <NoticeBanner tone={notice.tone} message={notice.text} onDismiss={() => setNotice(null)} /> : null}

      {/* Record Sale / Service Invoice */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <ShoppingBag className="h-4 w-4 text-[#1E3A5F]" />
            <h3 className="text-sm font-bold text-[#1E3A5F]">Record Trading Sale / Service Invoice</h3>
          </div>
          <label className="inline-flex items-center gap-2 text-xs font-medium text-[#596375]">
            <input
              type="checkbox"
              checked={isWalkIn}
              onChange={(e) => {
                setIsWalkIn(e.target.checked);
                setSaleIdemKey(createIdempotencyKey());
              }}
            />
            Walk-In / Non-Member Buyer
          </label>
        </div>

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
          {isWalkIn ? (
            <div>
              <label htmlFor="sale-walkin" className="block text-xs font-semibold">Walk-In Buyer Name *</label>
              <input
                id="sale-walkin"
                placeholder="Customer full name"
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
                value={buyerName}
                onChange={(e) => setBuyerName(e.target.value)}
              />
            </div>
          ) : (
            <div>
              <label htmlFor="sale-member" className="block text-xs font-semibold">Cooperative Member (Links Patronage) *</label>
              <MemberAutocomplete
                id="sale-member"
                value={memberId}
                selectedLabel={selectedMemberLabel}
                placeholder="Search member code or name..."
                onSelect={(m) => {
                  setMemberId(m?.id ?? '');
                  setSelectedMemberLabel(m ? `${m.memberCode} — ${m.fullName}` : '');
                  setSaleIdemKey(createIdempotencyKey());
                }}
              />
            </div>
          )}

          <div>
            <label htmlFor="sale-item" className="block text-xs font-semibold">Product / Service *</label>
            <select
              id="sale-item"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm"
              value={effectiveItemId}
              onChange={(e) => {
                setItemId(e.target.value);
                setUnitPriceOverride('');
                setSaleIdemKey(createIdempotencyKey());
              }}
            >
              {activeCatalog.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.itemName} ({formatPhp(c.defaultUnitPrice)} / {c.unitOfMeasure})
                </option>
              ))}
            </select>
          </div>

          {selectedItem?.allowPriceOverride ? (
            <div>
              <label htmlFor="sale-override" className="block text-xs font-semibold">Custom Unit Price (PHP)</label>
              <input
                id="sale-override"
                type="number"
                step="0.01"
                min="0"
                placeholder={selectedItem.defaultUnitPrice.toFixed(2)}
                className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm"
                value={unitPriceOverride}
                onChange={(e) => {
                  setUnitPriceOverride(e.target.value);
                  setSaleIdemKey(createIdempotencyKey());
                }}
              />
            </div>
          ) : null}

          <div>
            <label htmlFor="sale-qty" className="block text-xs font-semibold">Quantity *</label>
            <input
              id="sale-qty"
              type="number"
              step="0.5"
              min="0.5"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm"
              value={quantity}
              onChange={(e) => {
                setQuantity(e.target.value);
                setSaleIdemKey(createIdempotencyKey());
              }}
            />
          </div>

          <div>
            <label htmlFor="sale-paid" className="block text-xs font-semibold">
              Cash Paid Now
            </label>
            <input
              id="sale-paid"
              type="number"
              step="0.01"
              min="0"
              placeholder={previewTotal.toFixed(2)}
              className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 font-mono text-sm"
              value={amountPaid}
              onChange={(e) => {
                setAmountPaid(e.target.value);
                setSaleIdemKey(createIdempotencyKey());
              }}
            />
            <p className="mt-1 text-[11px] text-[#596375] tabular-nums">
              Leave blank for full {formatPhp(previewTotal)}
            </p>
          </div>

          <div>
            <label htmlFor="sale-acct" className="block text-xs font-semibold">Receiving Account</label>
            <select id="sale-acct" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={effectiveCashId} onChange={(e) => setCashBankAccountId(e.target.value)}>
              {(treasuryQuery.data ?? []).map((a) => (
                <option key={a.id} value={a.id}>{a.accountName}</option>
              ))}
            </select>
          </div>

          <div>
            <label htmlFor="sale-date" className="block text-xs font-semibold">Business Date</label>
            <input id="sale-date" type="date" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={businessDate} onChange={(e) => setBusinessDate(e.target.value)} />
          </div>

          <div>
            <label htmlFor="sale-ref" className="block text-xs font-semibold">Physical BIR OR / SI Ref</label>
            <input id="sale-ref" placeholder="e.g. SI-2026-0088" className="mt-1 w-full rounded border border-[#C9CFD7] px-3 py-1.5 text-sm" value={orSiRef} onChange={(e) => setOrSiRef(e.target.value)} />
          </div>

          <div className="flex flex-col justify-end rounded-md border border-[#C5D4E6] bg-[#EEF4FA] px-3 py-2 text-xs tabular-nums">
            <div className="flex justify-between">
              <span className="text-[#596375]">Invoice Total:</span>
              <span className="font-mono font-bold text-[#1E3A5F]">{formatPhp(previewTotal)}</span>
            </div>
            <div className="flex justify-between">
              <span className="text-[#596375]">Trade AR Balance:</span>
              <span className={`font-mono font-bold ${previewBalance > 0 ? 'text-amber-800' : 'text-emerald-800'}`}>
                {formatPhp(previewBalance)}
              </span>
            </div>
          </div>
        </div>

        <button
          type="button"
          disabled={createSaleMutation.isPending || catalog.length === 0 || parsedQty <= 0}
          onClick={() => createSaleMutation.mutate()}
          className="mt-4 rounded bg-[#1E3A5F] px-5 py-2 text-xs font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
        >
          {createSaleMutation.isPending ? 'Posting Invoice...' : 'Post Trading Invoice'}
        </button>
      </section>

      {/* Invoices & Trade AR Register */}
      <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h3 className="text-sm font-bold text-[#1E3A5F]">
            Trading Invoices &amp; Trade AR ({(invoicesQuery.data?.totalCount ?? 0).toLocaleString()})
          </h3>
          <div className="relative min-w-[200px]">
            <Search className="pointer-events-none absolute left-2.5 top-2 h-3.5 w-3.5 text-[#596375]" />
            <input
              placeholder="Search invoice, buyer, item..."
              className="w-full rounded border border-[#C9CFD7] py-1 pl-8 pr-2.5 text-xs"
              value={invoiceSearch}
              onChange={(e) => {
                setInvoiceSearch(e.target.value);
                setInvoicePage(1);
              }}
            />
          </div>
        </div>
        {(invoicesQuery.data?.items ?? []).length === 0 ? (
          <div className="mt-3">
            <EmptyState title="No trading invoices yet" description="Sales and service invoices posted above will appear here with live Trade AR balances." />
          </div>
        ) : (
          <>
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs tabular-nums">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-3 py-2">Invoice No.</th>
                  <th className="px-3 py-2">Date</th>
                  <th className="px-3 py-2">Buyer</th>
                  <th className="px-3 py-2">Item</th>
                  <th className="px-3 py-2 text-right">Total</th>
                  <th className="px-3 py-2 text-right">Paid</th>
                  <th className="px-3 py-2 text-right">Balance Due</th>
                  <th className="px-3 py-2">Status</th>
                  <th className="px-3 py-2 text-right">Action</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {(invoicesQuery.data?.items ?? []).map((inv) => (
                  <tr key={inv.id}>
                    <td className="px-3 py-2 font-mono font-semibold text-[#1E3A5F] whitespace-nowrap">{inv.invoiceNo}</td>
                    <td className="px-3 py-2 font-mono whitespace-nowrap">{inv.businessDate}</td>
                    <td className="px-3 py-2 font-medium">{inv.buyerName}</td>
                    <td className="px-3 py-2">{inv.itemName} (×{inv.quantity})</td>
                    <td className="px-3 py-2 text-right font-mono">{formatPhp(inv.totalAmount)}</td>
                    <td className="px-3 py-2 text-right font-mono">{formatPhp(inv.amountPaid)}</td>
                    <td className="px-3 py-2 text-right font-mono font-semibold">{formatPhp(inv.balanceDue)}</td>
                    <td className="px-3 py-2"><StatusBadge status={inv.paymentStatus} /></td>
                    <td className="px-3 py-2 text-right whitespace-nowrap">
                      <div className="inline-flex items-center gap-1.5">
                        {inv.balanceDue > 0 && (inv.paymentStatus === 'UNPAID' || inv.paymentStatus === 'PARTIALLY_PAID') ? (
                          <button
                            type="button"
                            onClick={() => {
                              setSettlingInvoice(inv);
                              setSettleAmount(inv.balanceDue.toFixed(2));
                              setSettleOrRef('');
                              setSettleIdemKey(createIdempotencyKey());
                            }}
                            className="inline-flex items-center gap-1 rounded bg-emerald-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-emerald-800"
                          >
                            <Banknote className="h-3 w-3" />
                            Collect AR
                          </button>
                        ) : null}
                        {inv.paymentStatus !== 'VOIDED' ? (
                          (voidsQuery.data ?? []).some((v) => v.invoiceId === inv.id && v.status === 'PENDING_APPROVAL') ? (
                            canApproveVoid ? (
                              <button
                                type="button"
                                disabled={approveVoidMutation.isPending}
                                onClick={() => approveVoidMutation.mutate(inv.id)}
                                className="rounded bg-rose-700 px-2 py-1 text-[11px] font-semibold text-white hover:bg-rose-800 disabled:opacity-50"
                              >
                                Approve Void
                              </button>
                            ) : (
                              <span className="text-[#596375]">Void Pending</span>
                            )
                          ) : (
                            <button
                              type="button"
                              onClick={() => {
                                setVoidTarget(inv);
                                setVoidReason('');
                              }}
                              className="inline-flex items-center gap-1 rounded border border-rose-700 px-2 py-1 text-[11px] font-semibold text-rose-800 hover:bg-rose-50"
                            >
                              <RotateCcw className="h-3 w-3" /> Void
                            </button>
                          )
                        ) : (
                          <span className="text-[#596375]">Voided</span>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {(invoicesQuery.data?.totalCount ?? 0) > invoicePageSize ? (
            <div className="mt-3 flex items-center justify-between border-t border-[#E2E5E9] pt-3 text-xs text-[#596375]">
              <span className="tabular-nums">
                Page {invoicePage} of {Math.max(1, Math.ceil((invoicesQuery.data?.totalCount ?? 0) / invoicePageSize))}
              </span>
              <div className="flex gap-1.5">
                <button type="button" disabled={invoicePage <= 1} onClick={() => setInvoicePage((p) => Math.max(1, p - 1))} className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] disabled:opacity-40">
                  <ChevronLeft className="h-3.5 w-3.5" /> Prev
                </button>
                <button type="button" disabled={invoicePage >= Math.ceil((invoicesQuery.data?.totalCount ?? 0) / invoicePageSize)} onClick={() => setInvoicePage((p) => p + 1)} className="inline-flex items-center gap-1 rounded border border-[#C9CFD7] px-2.5 py-1 font-semibold text-[#1E3A5F] disabled:opacity-40">
                  Next <ChevronRight className="h-3.5 w-3.5" />
                </button>
              </div>
            </div>
          ) : null}
          </>
        )}
      </section>

      {/* Add Catalog Item Modal */}
      <ModalDialog
        open={showAddCatalog}
        title="Add Trading Catalog Item"
        subtitle="Add a cooperative product or service with default unit price."
        onClose={() => setShowAddCatalog(false)}
      >
        <div className="space-y-3 text-xs">
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <div>
              <label htmlFor="cat-code" className="block font-semibold">Item Code *</label>
              <input id="cat-code" placeholder="e.g. COPRA_MEAL" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono uppercase" value={catCode} onChange={(e) => setCatCode(e.target.value)} />
            </div>
            <div>
              <label htmlFor="cat-cat" className="block font-semibold">Category *</label>
              <select id="cat-cat" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={catCategory} onChange={(e) => setCatCategory(e.target.value as 'PRODUCT' | 'SERVICE')}>
                <option value="PRODUCT">Product (Sales Revenue)</option>
                <option value="SERVICE">Service (Trucking / Hauling)</option>
              </select>
            </div>
            <div className="sm:col-span-2">
              <label htmlFor="cat-name" className="block font-semibold">Item Name *</label>
              <input id="cat-name" placeholder="e.g. Copra Meal Feed Sack" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={catName} onChange={(e) => setCatName(e.target.value)} />
            </div>
            <div>
              <label htmlFor="cat-uom" className="block font-semibold">Unit of Measure *</label>
              <input id="cat-uom" placeholder="sack / kg / trip" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={catUom} onChange={(e) => setCatUom(e.target.value)} />
            </div>
            <div>
              <label htmlFor="cat-price" className="block font-semibold">Default Unit Price (PHP) *</label>
              <input id="cat-price" type="number" step="0.01" min="0" placeholder="0.00" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" value={catPrice} onChange={(e) => setCatPrice(e.target.value)} />
            </div>
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setShowAddCatalog(false)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">
              Cancel
            </button>
            <button
              type="button"
              disabled={addCatalogMutation.isPending || !catCode.trim() || !catName.trim() || !catPrice}
              onClick={() => addCatalogMutation.mutate()}
              className="rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white hover:bg-[#162C49] disabled:opacity-50"
            >
              {addCatalogMutation.isPending ? 'Saving...' : 'Save Catalog Item'}
            </button>
          </div>
        </div>
      </ModalDialog>

      {/* Collect Trade AR Balance Modal */}
      <ModalDialog
        open={Boolean(settlingInvoice)}
        title={settlingInvoice ? `Collect Trade AR — ${settlingInvoice.invoiceNo}` : 'Collect AR Balance'}
        subtitle={settlingInvoice ? `Buyer: ${settlingInvoice.buyerName} · Open Balance: ${formatPhp(settlingInvoice.balanceDue)}` : undefined}
        onClose={() => setSettlingInvoice(null)}
      >
        <div className="space-y-3 text-xs">
          <div>
            <label htmlFor="ar-acct" className="block font-semibold">Receiving Account</label>
            <select id="ar-acct" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={effectiveCashId} onChange={(e) => setCashBankAccountId(e.target.value)}>
              {(treasuryQuery.data ?? []).map((a) => (
                <option key={a.id} value={a.id}>{a.accountName}</option>
              ))}
            </select>
          </div>
          <div>
            <label htmlFor="ar-amt" className="block font-semibold">Amount Collected (PHP) *</label>
            <input
              id="ar-amt"
              type="number"
              step="0.01"
              min="0.01"
              className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono"
              value={settleAmount}
              onChange={(e) => {
                setSettleAmount(e.target.value);
                setSettleIdemKey(createIdempotencyKey());
              }}
            />
          </div>
          <div>
            <label htmlFor="ar-or" className="block font-semibold">Physical BIR OR Ref (optional)</label>
            <input id="ar-or" placeholder="e.g. OR-2026-AR01" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={settleOrRef} onChange={(e) => setSettleOrRef(e.target.value)} />
          </div>
          <div className="flex justify-end gap-2 pt-2">
            <button type="button" onClick={() => setSettlingInvoice(null)} className="rounded border border-[#C9CFD7] px-3.5 py-1.5 font-semibold text-[#596375]">
              Cancel
            </button>
            <button
              type="button"
              disabled={settleArMutation.isPending || !settleAmount}
              onClick={() => settleArMutation.mutate()}
              className="rounded bg-emerald-700 px-4 py-1.5 font-semibold text-white hover:bg-emerald-800 disabled:opacity-50"
            >
              {settleArMutation.isPending ? 'Collecting...' : 'Post AR Settlement'}
            </button>
          </div>
        </div>
      </ModalDialog>

      {/* Catalog Management & Annual Patronage Summary */}
      <div className="grid grid-cols-1 gap-5 lg:grid-cols-2">
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <h3 className="text-sm font-bold text-[#1E3A5F]">Trading Catalog &amp; Pricing ({catalog.length})</h3>
          <div className="mt-3 overflow-x-auto">
            <table className="w-full text-left text-xs tabular-nums">
              <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                <tr>
                  <th className="px-2.5 py-1.5">Item</th>
                  <th className="px-2.5 py-1.5 text-right">Default Price</th>
                  <th className="px-2.5 py-1.5">Flags</th>
                  <th className="px-2.5 py-1.5 text-right">Edit</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-[#E2E5E9]">
                {catalog.map((c) => (
                  <tr key={c.id}>
                    <td className="px-2.5 py-1.5 font-semibold">{c.itemName} <span className="text-[#596375]">({c.unitOfMeasure})</span></td>
                    <td className="px-2.5 py-1.5 text-right font-mono">{formatPhp(c.defaultUnitPrice)}</td>
                    <td className="px-2.5 py-1.5">
                      <StatusBadge status={c.isActive ? 'ACTIVE' : 'INACTIVE'} />{' '}
                      {c.allowPriceOverride ? <StatusBadge status="REGULAR" label="Price Override" tone="navy" /> : null}
                    </td>
                    <td className="px-2.5 py-1.5 text-right">
                      {canManageCatalog ? (
                        <button
                          type="button"
                          onClick={() => {
                            setEditCatItem(c);
                            setEdCatName(c.itemName);
                            setEdCatUom(c.unitOfMeasure);
                            setEdCatPrice(String(c.defaultUnitPrice));
                            setEdCatActive(c.isActive);
                            setEdCatOverride(c.allowPriceOverride);
                          }}
                          className="inline-flex items-center gap-1 rounded border border-[#1E3A5F] px-2 py-0.5 text-[11px] font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
                        >
                          <Pencil className="h-3 w-3" /> Edit
                        </button>
                      ) : (
                        <span className="text-[#596375]">—</span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        {canViewPatronageSummary ? (
        <section className="rounded-lg border border-[#E2E5E9] bg-white p-5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="text-sm font-bold text-[#1E3A5F]">Annual Member Patronage Summary</h3>
            <div className="flex items-center gap-2">
              <input type="number" className="w-20 rounded border border-[#C9CFD7] px-2 py-1 font-mono text-xs" value={patronageYear} onChange={(e) => setPatronageYear(e.target.value)} />
              <button
                type="button"
                onClick={() => setShowPatronageYear((v) => !v)}
                className="rounded border border-[#1E3A5F] px-2.5 py-1 text-xs font-semibold text-[#1E3A5F] hover:bg-[#EEF4FA]"
              >
                {showPatronageYear ? 'Hide' : 'Load Summary'}
              </button>
            </div>
          </div>
          {showPatronageYear ? (
            <div className="mt-3 overflow-x-auto">
              <table className="w-full text-left text-xs tabular-nums">
                <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
                  <tr>
                    <th className="px-2 py-1.5">Member</th>
                    <th className="px-2 py-1.5 text-right">Purchases</th>
                    <th className="px-2 py-1.5 text-right">Loan Int.</th>
                    <th className="px-2 py-1.5 text-right">Patronage Base</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-[#E2E5E9]">
                  {(patronageSummaryQuery.data ?? []).map((p) => (
                    <tr key={p.memberId}>
                      <td className="px-2 py-1.5 font-medium">{p.memberCode} — {p.fullName}</td>
                      <td className="px-2 py-1.5 text-right font-mono">{formatPhp(p.commercialPurchasesTotal)}</td>
                      <td className="px-2 py-1.5 text-right font-mono">{formatPhp(p.loanInterestPaidIncluded)}</td>
                      <td className="px-2 py-1.5 text-right font-mono font-bold text-[#1E3A5F]">{formatPhp(p.totalPatronageBase)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : (
            <p className="mt-3 text-xs text-[#596375]">Select fiscal year and click Load Summary to inspect all members&apos; annual patronage base.</p>
          )}
        </section>
        ) : null}
      </div>

      <ModalDialog open={Boolean(editCatItem)} title={editCatItem ? `Edit Catalog Item — ${editCatItem.itemCode}` : 'Edit Catalog'} onClose={() => setEditCatItem(null)}>
        <div className="space-y-3 text-xs">
          <div><label className="block font-semibold">Item Name *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edCatName} onChange={(e) => setEdCatName(e.target.value)} /></div>
          <div className="grid grid-cols-2 gap-2">
            <div><label className="block font-semibold">UOM *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={edCatUom} onChange={(e) => setEdCatUom(e.target.value)} /></div>
            <div><label className="block font-semibold">Default Price (PHP) *</label><input type="number" step="0.01" className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5 font-mono" value={edCatPrice} onChange={(e) => setEdCatPrice(e.target.value)} /></div>
          </div>
          <label className="flex items-center gap-2"><input type="checkbox" checked={edCatActive} onChange={(e) => setEdCatActive(e.target.checked)} /> Active for Billing</label>
          <label className="flex items-center gap-2"><input type="checkbox" checked={edCatOverride} onChange={(e) => setEdCatOverride(e.target.checked)} /> Allow Custom Unit Price Override (e.g. Trucking trips)</label>
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setEditCatItem(null)} className="rounded border border-[#C9CFD7] px-3 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button type="button" disabled={updateCatalogMutation.isPending} onClick={() => updateCatalogMutation.mutate()} className="rounded bg-[#1E3A5F] px-4 py-1.5 font-semibold text-white disabled:opacity-50">Save Item</button>
          </div>
        </div>
      </ModalDialog>

      <ModalDialog open={Boolean(voidTarget)} title={voidTarget ? `Request Invoice Void — ${voidTarget.invoiceNo}` : 'Void Invoice'} subtitle="Requires 2nd sign-off; marks invoice VOIDED, reverses GL & Treasury, and permanently burns BIR OR/SI serial." onClose={() => setVoidTarget(null)}>
        <div className="space-y-3 text-xs">
          <div><label className="block font-semibold">Documented Void Reason (min 4 chars) *</label><input className="mt-1 w-full rounded border border-[#C9CFD7] px-2.5 py-1.5" value={voidReason} onChange={(e) => setVoidReason(e.target.value)} placeholder="e.g. Duplicate sale invoice issued in error" /></div>
          <div className="flex justify-end gap-2">
            <button type="button" onClick={() => setVoidTarget(null)} className="rounded border border-[#C9CFD7] px-3 py-1.5 font-semibold text-[#596375]">Cancel</button>
            <button type="button" disabled={requestVoidMutation.isPending || voidReason.trim().length < 4} onClick={() => requestVoidMutation.mutate()} className="rounded bg-rose-700 px-4 py-1.5 font-semibold text-white disabled:opacity-50">Submit Void Request</button>
          </div>
        </div>
      </ModalDialog>
    </div>
  );
}
