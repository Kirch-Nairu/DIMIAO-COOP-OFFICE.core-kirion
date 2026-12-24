import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { apiRequest, createIdempotencyKey, formatPhp } from '../../shared/apiClient';

interface CatalogItem {
  id: string;
  itemCode: string;
  itemName: string;
  itemCategory: string;
  unitOfMeasure: string;
  defaultUnitPrice: number;
}

interface Invoice {
  id: string;
  invoiceNo: string;
  buyerName: string;
  itemName: string;
  businessDate: string;
  quantity: number;
  totalAmount: number;
  amountPaid: number;
  balanceDue: number;
  paymentStatus: string;
  orSiRef: string | null;
}

interface CashBankAccount {
  id: string;
  accountName: string;
}

export function CommercialDocumentsPage() {
  const qc = useQueryClient();
  const [itemId, setItemId] = useState('');
  const [buyerName, setBuyerName] = useState('Walk-In Member Buyer');
  const [quantity, setQuantity] = useState('10');
  const [amountPaid, setAmountPaid] = useState('300');
  const [cashBankId, setCashBankId] = useState('');
  const [orRef, setOrRef] = useState('');
  const [saleIdemKey, setSaleIdemKey] = useState(() => createIdempotencyKey());
  const [message, setMessage] = useState<string | null>(null);

  const catalogQuery = useQuery({
    queryKey: ['commercial-catalog'],
    queryFn: () => apiRequest<CatalogItem[]>('/api/v1/commercial/catalog'),
  });

  const invoicesQuery = useQuery({
    queryKey: ['commercial-invoices'],
    queryFn: () => apiRequest<Invoice[]>('/api/v1/commercial/invoices'),
  });

  const treasuryQuery = useQuery({
    queryKey: ['treasury-commercial'],
    queryFn: () => apiRequest<CashBankAccount[]>('/api/v1/treasury/accounts'),
  });

  const seedCatalog = useMutation({
    mutationFn: () => apiRequest('/api/v1/commercial/catalog/seed-defaults', { method: 'POST' }),
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['commercial-catalog'] });
      setMessage('Seeded DiCoPro catalog (Bukid Rice, Coco Peat, Coco Coir, Trucking Services).');
    },
    onError: (err: Error) => setMessage(err.message),
  });

  const createSale = useMutation({
    mutationFn: () => {
      if (!itemId) return Promise.reject(new Error('Select a catalog product or service first.'));
      if (Number(amountPaid) > 0 && !cashBankId) return Promise.reject(new Error('Select a Treasury Cash/Bank account when Amount Paid > 0.'));
      return apiRequest<Invoice>('/api/v1/commercial/invoices', {
        method: 'POST',
        idempotencyKey: saleIdemKey,
        body: JSON.stringify({
          buyerName,
          itemId,
          quantity: Number(quantity),
          amountPaid: Number(amountPaid),
          cashBankAccountId: Number(amountPaid) > 0 ? cashBankId : null,
          orSiRef: orRef || null,
        }),
      });
    },
    onSuccess: (inv) => {
      setSaleIdemKey(createIdempotencyKey());
      setOrRef('');
      qc.invalidateQueries({ queryKey: ['commercial-invoices'] });
      setMessage(`Recorded ${inv.invoiceNo}: Total ${formatPhp(inv.totalAmount)}, Balance Due ${formatPhp(inv.balanceDue)} (${inv.paymentStatus}).`);
    },
    onError: (err: Error) => setMessage(err.message),
  });

  return (
    <div className="space-y-4">
      <div className="rounded-md border border-[#E2E5E9] bg-white p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="text-base font-bold text-[#24364B]">Commercial Trading, Trade AR &amp; Official PDF Documents</h2>
            <p className="mt-1 text-xs text-[#596375]">
              Full cash, credit, and partial-payment invoicing with atomic Trade AR GL parity, physical BIR OR deduplication, and server-rendered QuestPDF outputs.
            </p>
          </div>
          <div className="flex gap-2">
            <button type="button" className="rounded border border-[#24364B] px-3 py-1.5 text-xs font-semibold text-[#24364B]" onClick={() => seedCatalog.mutate()}>
              Seed Default Catalog
            </button>
            <a href="/api/v1/documents/trial-balance.pdf" target="_blank" rel="noreferrer" className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white">
              Download Trial Balance PDF
            </a>
          </div>
        </div>

        {message ? (
          <div className="mt-3 rounded border border-[#C0D4EA] bg-[#EEF4FA] px-3 py-2 text-xs text-[#244A75]">{message}</div>
        ) : null}

        <div className="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-6">
          <select aria-label="Catalog item" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={itemId} onChange={(e) => setItemId(e.target.value)}>
            <option value="">Select product/service...</option>
            {(catalogQuery.data ?? []).map((c) => (
              <option key={c.id} value={c.id}>{c.itemName} ({formatPhp(c.defaultUnitPrice)}/{c.unitOfMeasure})</option>
            ))}
          </select>
          <input aria-label="Buyer name" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={buyerName} onChange={(e) => setBuyerName(e.target.value)} />
          <input aria-label="Quantity" type="number" step="0.01" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={quantity} onChange={(e) => setQuantity(e.target.value)} />
          <input aria-label="Amount paid" type="number" step="0.01" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={amountPaid} onChange={(e) => setAmountPaid(e.target.value)} />
          <select aria-label="Treasury account" className="rounded border border-[#C9CFD7] px-2 py-1.5 text-xs" value={cashBankId} onChange={(e) => setCashBankId(e.target.value)}>
            <option value="">Cash/Bank...</option>
            {(treasuryQuery.data ?? []).map((a) => (
              <option key={a.id} value={a.id}>{a.accountName}</option>
            ))}
          </select>
          <button type="button" disabled={createSale.isPending || !itemId} className="rounded bg-[#24364B] px-3 py-1.5 text-xs font-semibold text-white disabled:opacity-50" onClick={() => createSale.mutate()}>
            {createSale.isPending ? 'Recording...' : 'Record Sale'}
          </button>
        </div>

        <div className="mt-2">
          <input aria-label="BIR OR reference" placeholder="Physical BIR OR / SI Reference (unique)" className="w-full max-w-xs rounded border border-[#C9CFD7] px-2 py-1 text-xs" value={orRef} onChange={(e) => setOrRef(e.target.value)} />
        </div>

        <div className="mt-4 overflow-x-auto">
          <table className="w-full text-left text-xs">
            <thead className="border-b border-[#E2E5E9] bg-[#F7F7F5] text-[#596375]">
              <tr>
                <th className="px-3 py-2">Invoice</th>
                <th className="px-3 py-2">Buyer</th>
                <th className="px-3 py-2">Item</th>
                <th className="px-3 py-2 text-right">Total</th>
                <th className="px-3 py-2 text-right">Paid</th>
                <th className="px-3 py-2 text-right">Balance Due</th>
                <th className="px-3 py-2">Status</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-[#E2E5E9]">
              {(invoicesQuery.data ?? []).map((inv) => (
                <tr key={inv.id}>
                  <td className="px-3 py-2 font-mono font-semibold text-[#24364B]">{inv.invoiceNo}</td>
                  <td className="px-3 py-2">{inv.buyerName}</td>
                  <td className="px-3 py-2">{inv.itemName} (×{inv.quantity})</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(inv.totalAmount)}</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(inv.amountPaid)}</td>
                  <td className="px-3 py-2 text-right font-mono">{formatPhp(inv.balanceDue)}</td>
                  <td className="px-3 py-2">{inv.paymentStatus}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
