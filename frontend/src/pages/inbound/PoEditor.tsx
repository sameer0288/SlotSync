import { useState, type FormEvent } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Trash2 } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useWarehouses } from '../../api/hooks'
import type { PurchaseOrder, Supplier } from '../../api/types'
import { round2, rupees, todayIn } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { ProductSearch } from '../../components/inventory'
import { Button, Card, ErrorState, Input, Loading, PageHeader, Select } from '../../components/ui'

interface Line { productId: number; sku: string; name: string; unit: string; quantity: string; unitPrice: string; taxRatePercent: number }

// Loads first (edit) then mounts the form with its initial values.
export default function PoEditor() {
  const { id } = useParams()
  const existing = useQuery({ queryKey: ['purchase-order', id], queryFn: async () => (await api.get<PurchaseOrder>(`/purchase-orders/${id}`)).data, enabled: !!id })
  if (id && existing.isPending) return <Loading />
  if (existing.isError) return <ErrorState message={errorMessage(existing.error)} />
  return <Form key={id ?? 'new'} po={existing.data} />
}

function Form({ po }: { po?: PurchaseOrder }) {
  const navigate = useNavigate()
  const qc = useQueryClient()
  const toast = useToast()
  const warehouses = useWarehouses()
  const suppliers = useQuery({ queryKey: ['suppliers', ''], queryFn: async () => (await api.get<Supplier[]>('/suppliers')).data })
  const [supplierId, setSupplierId] = useState(po?.supplierId ?? 0)
  const [warehouseId, setWarehouseId] = useState(po?.warehouseId ?? 0)
  const [expectedDate, setExpectedDate] = useState(po?.expectedDate ?? todayIn('Asia/Kolkata', 7))
  const [notes, setNotes] = useState(po?.notes ?? '')
  const [lines, setLines] = useState<Line[]>(() => po?.lines?.map((l) => ({
    productId: l.productId, sku: l.sku, name: l.productName, unit: l.unit, quantity: String(l.quantityOrdered), unitPrice: String(l.unitPrice), taxRatePercent: l.taxRatePercent,
  })) ?? [])
  const sup = supplierId || suppliers.data?.[0]?.id || 0
  const wh = warehouseId || warehouses.data?.[0]?.id || 0

  // Live preview using the same per-line rounding as the server; the server's numbers are what get saved.
  const totals = lines.reduce((t, l) => {
    const sub = round2((Number(l.quantity) || 0) * (Number(l.unitPrice) || 0))
    const tax = round2((sub * l.taxRatePercent) / 100)
    return { sub: t.sub + sub, tax: t.tax + tax }
  }, { sub: 0, tax: 0 })

  const save = useMutation({
    mutationFn: async () => {
      const body = {
        supplierId: sup, warehouseId: wh, expectedDate, notes: notes || null, version: po?.version,
        lines: lines.map((l) => ({ productId: l.productId, quantity: Number(l.quantity), unitPrice: Number(l.unitPrice), taxRatePercent: l.taxRatePercent })),
      }
      return (po ? await api.put<PurchaseOrder>(`/purchase-orders/${po.id}`, body) : await api.post<PurchaseOrder>('/purchase-orders', body)).data
    },
    onSuccess: (saved) => { toast(po ? 'Order updated' : `${saved.number} created as draft`); qc.invalidateQueries({ queryKey: ['purchase-orders'] }); navigate(`/inbound/purchase-orders/${saved.id}`) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  const setLine = (i: number, patch: Partial<Line>) => setLines(lines.map((l, j) => (j === i ? { ...l, ...patch } : l)))

  return (
    <div className="mx-auto max-w-5xl">
      <PageHeader title={po ? `Edit ${po.number}` : 'New purchase order'} subtitle="Saved as a draft. Submit it for approval from the order page." />
      <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-6">
        <Card className="grid gap-3 p-5 sm:grid-cols-3">
          <Select label="Supplier" value={sup} onChange={(e) => setSupplierId(Number(e.target.value))}>
            {suppliers.data?.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </Select>
          <Select label="Deliver to" value={wh} onChange={(e) => setWarehouseId(Number(e.target.value))}>
            {warehouses.data?.map((w) => <option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}
          </Select>
          <Input label="Expected delivery" type="date" required min={todayIn()} value={expectedDate} onChange={(e) => setExpectedDate(e.target.value)} />
          <Input label="Notes" className="sm:col-span-3" maxLength={1000} value={notes} onChange={(e) => setNotes(e.target.value)} />
        </Card>

        <Card className="p-5">
          <ProductSearch label="Add product" onSelect={(p) => lines.some((l) => l.productId === p.id)
            ? toast(`${p.sku} is already on the order`, 'info')
            : setLines([...lines, { productId: p.id, sku: p.sku, name: p.name, unit: p.unit, quantity: '', unitPrice: String(p.purchasePrice), taxRatePercent: p.taxRatePercent }])} />
          {lines.length > 0 && (
            <div className="mt-4 overflow-x-auto">
              <table className="w-full min-w-[640px] text-sm">
                <thead className="text-left text-xs uppercase tracking-wide text-slate-500">
                  <tr><th className="py-2">Product</th><th className="w-28 py-2 text-right">Qty</th><th className="w-32 py-2 text-right">Unit price ₹</th><th className="w-20 py-2 text-right">GST</th><th className="w-32 py-2 text-right">Line total</th><th className="w-8" /></tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {lines.map((l, i) => {
                    const sub = round2((Number(l.quantity) || 0) * (Number(l.unitPrice) || 0))
                    return (
                      <tr key={l.productId}>
                        <td className="py-2 pr-2"><p className="text-slate-900">{l.name}</p><p className="font-mono text-xs text-slate-500">{l.sku} · {l.unit}</p></td>
                        <td className="py-2"><input type="number" min="0.001" step="0.001" required aria-label={`Quantity of ${l.sku}`} value={l.quantity} onChange={(e) => setLine(i, { quantity: e.target.value })} className="w-full rounded-lg border border-slate-300 px-2 py-1 text-right" /></td>
                        <td className="py-2 pl-2"><input type="number" min="0" step="0.01" required aria-label={`Price of ${l.sku}`} value={l.unitPrice} onChange={(e) => setLine(i, { unitPrice: e.target.value })} className="w-full rounded-lg border border-slate-300 px-2 py-1 text-right" /></td>
                        <td className="py-2 pl-2">
                          <select aria-label={`GST of ${l.sku}`} value={l.taxRatePercent} onChange={(e) => setLine(i, { taxRatePercent: Number(e.target.value) })} className="w-full rounded-lg border border-slate-300 px-1 py-1 text-right">
                            {[0, 5, 12, 18, 28].map((g) => <option key={g} value={g}>{g}%</option>)}
                          </select>
                        </td>
                        <td className="py-2 text-right tabular-nums text-slate-900">{rupees(sub + round2((sub * l.taxRatePercent) / 100))}</td>
                        <td className="py-2 text-right"><button type="button" aria-label="Remove line" onClick={() => setLines(lines.filter((_, j) => j !== i))} className="rounded p-1 text-slate-400 hover:text-red-600"><Trash2 className="size-4" /></button></td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
            </div>
          )}
          <dl className="mt-4 ml-auto grid w-64 grid-cols-2 gap-y-1 text-sm">
            <dt className="text-slate-500">Subtotal</dt><dd className="text-right tabular-nums">{rupees(totals.sub)}</dd>
            <dt className="text-slate-500">GST</dt><dd className="text-right tabular-nums">{rupees(totals.tax)}</dd>
            <dt className="font-medium text-slate-900">Total</dt><dd className="text-right text-base font-semibold tabular-nums text-slate-900">{rupees(totals.sub + totals.tax)}</dd>
          </dl>
        </Card>
        <div className="flex justify-end gap-2">
          <Button type="button" variant="secondary" onClick={() => navigate(-1)}>Cancel</Button>
          <Button type="submit" loading={save.isPending} disabled={lines.length === 0}>{po ? 'Save changes' : 'Save draft'}</Button>
        </div>
      </form>
    </div>
  )
}
