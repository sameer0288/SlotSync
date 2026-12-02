import { useRef, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowRightLeft, History, PackageMinus, PackagePlus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useLocations, useProductCategories, useWarehouses } from '../../api/hooks'
import type { Balance, Paged, Product } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { date, qty } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { ProductSearch } from '../../components/inventory'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Pagination, Select } from '../../components/ui'

function expiryTone(iso: string | null): 'red' | 'amber' | null {
  if (!iso) return null
  const days = (new Date(iso).getTime() - new Date().setHours(0, 0, 0, 0)) / 86_400_000
  return days < 0 ? 'red' : days <= 7 ? 'amber' : null
}

export default function Stock() {
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const warehouses = useWarehouses()
  const categories = useProductCategories()
  const [dialog, setDialog] = useState<{ kind: 'in' } | { kind: 'out' | 'move'; balance: Balance } | null>(null)
  const q = {
    warehouseId: params.get('warehouseId') ?? '',
    categoryId: params.get('categoryId') ?? '',
    search: params.get('search') ?? '',
    page: Number(params.get('page') ?? 1),
  }
  const update = (patch: Partial<Record<keyof typeof q, string>>) => {
    const next = new URLSearchParams(params)
    Object.entries({ ...patch, page: patch.page ?? '1' }).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    setParams(next)
  }
  const data = useQuery({
    queryKey: ['inventory', 'stock', q],
    queryFn: async () => (await api.get<Paged<Balance>>('/inventory', {
      params: { warehouseId: q.warehouseId || undefined, categoryId: q.categoryId || undefined, search: q.search || undefined, page: q.page, pageSize: 25 },
    })).data,
    placeholderData: keepPreviousData,
  })
  const canMove = can(P.InventoryMove)

  return (
    <div className="mx-auto max-w-7xl">
      <PageHeader
        title="Stock"
        subtitle="On hand, reserved and damaged quantity per bin and batch. Every change is recorded in Movements."
        actions={canMove && <Button onClick={() => setDialog({ kind: 'in' })}><PackagePlus className="size-4" /> Stock in</Button>}
      />
      <Card className="mb-4 grid gap-3 p-4 sm:grid-cols-3">
        <Select label="Warehouse" value={q.warehouseId} onChange={(e) => update({ warehouseId: e.target.value })}>
          <option value="">All my warehouses</option>
          {warehouses.data?.map((w) => <option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}
        </Select>
        <Select label="Category" value={q.categoryId} onChange={(e) => update({ categoryId: e.target.value })}>
          <option value="">All categories</option>
          {categories.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </Select>
        <Input label="Search" placeholder="Name, SKU, barcode or batch" defaultValue={q.search}
          onKeyDown={(e) => e.key === 'Enter' && update({ search: e.currentTarget.value })}
          onBlur={(e) => e.target.value !== q.search && update({ search: e.target.value })} />
      </Card>

      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && <EmptyState title="No stock found" body="Receive goods with Stock in, or change the filters." />}
      {data.data && data.data.items.length > 0 && (
        <Card className="overflow-x-auto">
          <table className={`w-full min-w-[960px] text-sm ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr>
                <th className="px-4 py-3">Product</th><th className="px-4 py-3">Location</th><th className="px-4 py-3">Batch / expiry</th>
                <th className="px-4 py-3 text-right">On hand</th><th className="px-4 py-3 text-right">Reserved</th>
                <th className="px-4 py-3 text-right">Available</th><th className="px-4 py-3 text-right">Damaged</th><th className="px-4 py-3" />
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((b) => {
                const exp = expiryTone(b.expiryDate)
                return (
                  <tr key={b.id} className="hover:bg-slate-50/60">
                    <td className="px-4 py-2.5"><p className="font-medium text-slate-900">{b.productName}</p><p className="font-mono text-xs text-slate-500">{b.sku} · {b.categoryName}</p></td>
                    <td className="px-4 py-2.5"><p className="font-mono text-slate-800">{b.locationCode}</p><p className="text-xs text-slate-500">{b.warehouseCode}{b.locationType !== 'Storage' && ` · ${b.locationType}`}</p></td>
                    <td className="px-4 py-2.5">
                      {b.batchNo ? <span className="font-mono text-xs text-slate-700">{b.batchNo}</span> : <span className="text-slate-400">—</span>}
                      {b.expiryDate && (
                        <p className="mt-0.5">{exp ? <Badge tone={exp}>{exp === 'red' ? 'Expired' : 'Expires'} {date(b.expiryDate, 'UTC')}</Badge>
                          : <span className="text-xs text-slate-500">exp. {date(b.expiryDate, 'UTC')}</span>}</p>
                      )}
                    </td>
                    <td className="px-4 py-2.5 text-right tabular-nums font-medium text-slate-900">{qty(b.onHand)}</td>
                    <td className="px-4 py-2.5 text-right tabular-nums text-slate-600">{b.reserved ? qty(b.reserved) : '—'}</td>
                    <td className="px-4 py-2.5 text-right tabular-nums text-slate-900">{qty(b.available)}</td>
                    <td className={`px-4 py-2.5 text-right tabular-nums ${b.damaged ? 'text-red-600' : 'text-slate-400'}`}>{b.damaged ? qty(b.damaged) : '—'}</td>
                    <td className="px-4 py-2.5">
                      <div className="flex justify-end gap-1">
                        {canMove && b.available > 0 && <>
                          <IconButton label="Stock out" onClick={() => setDialog({ kind: 'out', balance: b })}><PackageMinus className="size-4" /></IconButton>
                          <IconButton label="Move to another bin" onClick={() => setDialog({ kind: 'move', balance: b })}><ArrowRightLeft className="size-4" /></IconButton>
                        </>}
                        <Link to={`/inventory/movements?productId=${b.productId}&warehouseId=${b.warehouseId}`} title="History" aria-label="History"
                          className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-900"><History className="size-4" /></Link>
                      </div>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={q.page} totalPages={data.data.totalPages} onChange={(p) => update({ page: String(p) })} />}

      <Modal open={!!dialog} onClose={() => setDialog(null)}
        title={dialog?.kind === 'in' ? 'Stock in' : dialog?.kind === 'out' ? 'Stock out' : 'Move to another bin'}>
        {dialog?.kind === 'in' && <StockInForm defaultWarehouseId={Number(q.warehouseId) || warehouses.data?.[0]?.id || 0} onDone={() => setDialog(null)} />}
        {dialog && dialog.kind !== 'in' && <OutOrMoveForm kind={dialog.kind} balance={dialog.balance} onDone={() => setDialog(null)} />}
      </Modal>
    </div>
  )
}

function IconButton({ label, onClick, children }: { label: string; onClick: () => void; children: React.ReactNode }) {
  return <button type="button" onClick={onClick} title={label} aria-label={label} className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-900">{children}</button>
}

function useStockMutation(path: string, onDone: () => void, success: string) {
  const qc = useQueryClient()
  const toast = useToast()
  // One key per dialog: a double-click or network retry can't receive/issue the goods twice.
  const key = useRef(crypto.randomUUID())
  return useMutation({
    mutationFn: (body: object) => api.post(`/inventory/${path}`, body, { headers: { 'Idempotency-Key': key.current } }),
    onSuccess: () => { toast(success); qc.invalidateQueries({ queryKey: ['inventory'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
}

function StockInForm({ defaultWarehouseId, onDone }: { defaultWarehouseId: number; onDone: () => void }) {
  const warehouses = useWarehouses()
  const [warehouseId, setWarehouseId] = useState(defaultWarehouseId)
  const locations = useLocations(warehouseId)
  const [product, setProduct] = useState<Product | null>(null)
  const [f, setF] = useState({ locationId: 0, quantity: '', batchNo: '', expiryDate: '', unitCost: '', note: '' })
  const save = useStockMutation('stock-in', onDone, 'Stock received')
  const locationId = f.locationId || locations.data?.find((l) => l.type === 'Receiving')?.id || locations.data?.[0]?.id || 0

  const submit = (e: FormEvent) => {
    e.preventDefault()
    if (!product) return
    save.mutate({
      productId: product.id, locationId, quantity: Number(f.quantity), batchNo: f.batchNo || null, expiryDate: f.expiryDate || null,
      unitCost: f.unitCost ? Number(f.unitCost) : null, note: f.note || null,
    })
  }
  return (
    <form onSubmit={submit} className="space-y-3">
      {product
        ? <div className="flex items-center justify-between rounded-lg border border-brand-600 bg-brand-50 px-3 py-2 text-sm">
            <span><span className="font-medium text-slate-900">{product.name}</span> <span className="font-mono text-xs text-slate-500">{product.sku} · {product.unit}</span></span>
            <button type="button" className="text-xs font-medium text-brand-700" onClick={() => setProduct(null)}>Change</button>
          </div>
        : <ProductSearch onSelect={setProduct} />}
      <div className="grid grid-cols-2 gap-3">
        <Select label="Warehouse" value={warehouseId} onChange={(e) => { setWarehouseId(Number(e.target.value)); setF({ ...f, locationId: 0 }) }}>
          {warehouses.data?.map((w) => <option key={w.id} value={w.id}>{w.code}</option>)}
        </Select>
        <Select label="Location" value={locationId} onChange={(e) => setF({ ...f, locationId: Number(e.target.value) })}>
          {locations.data?.filter((l) => l.type !== 'Quarantine').map((l) => <option key={l.id} value={l.id}>{l.code} ({l.type})</option>)}
        </Select>
        <Input label="Quantity" type="number" min="0.001" step="0.001" required value={f.quantity} onChange={(e) => setF({ ...f, quantity: e.target.value })} />
        <Input label="Unit cost (₹)" type="number" min="0" step="0.01" placeholder={product ? String(product.purchasePrice) : ''} value={f.unitCost} onChange={(e) => setF({ ...f, unitCost: e.target.value })} />
        <Input label={`Batch${product?.tracksExpiry ? '' : ' (optional)'}`} required={product?.tracksExpiry} value={f.batchNo} onChange={(e) => setF({ ...f, batchNo: e.target.value.toUpperCase() })} />
        <Input label={`Expiry${product?.tracksExpiry ? '' : ' (optional)'}`} type="date" required={product?.tracksExpiry} value={f.expiryDate} onChange={(e) => setF({ ...f, expiryDate: e.target.value })} />
      </div>
      <Input label="Note" value={f.note} maxLength={300} onChange={(e) => setF({ ...f, note: e.target.value })} placeholder="e.g. Supplier invoice 4471" />
      <div className="flex justify-end gap-2 pt-1">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending} disabled={!product}>Receive stock</Button>
      </div>
    </form>
  )
}

function OutOrMoveForm({ kind, balance: b, onDone }: { kind: 'out' | 'move'; balance: Balance; onDone: () => void }) {
  const locations = useLocations(b.warehouseId)
  const [quantity, setQuantity] = useState('')
  const [toLocationId, setTo] = useState(0)
  const [note, setNote] = useState('')
  const save = useStockMutation(kind === 'out' ? 'stock-out' : 'move', onDone, kind === 'out' ? 'Stock issued' : 'Stock moved')
  const targets = locations.data?.filter((l) => l.id !== b.locationId && l.type !== 'Quarantine') ?? []
  const to = toLocationId || targets[0]?.id || 0

  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate(kind === 'out' ? { balanceId: b.id, quantity: Number(quantity), note: note || null } : { balanceId: b.id, toLocationId: to, quantity: Number(quantity), note: note || null }) }}
      className="space-y-3">
      <div className="rounded-lg bg-slate-50 p-3 text-sm">
        <p className="font-medium text-slate-900">{b.productName} <span className="font-mono text-xs text-slate-500">{b.sku}</span></p>
        <p className="text-slate-600">{b.warehouseCode} · {b.locationCode}{b.batchNo && ` · batch ${b.batchNo}`} · <strong>{qty(b.available)}</strong> available</p>
      </div>
      <Input label="Quantity" type="number" min="0.001" step="0.001" max={b.available} required value={quantity} onChange={(e) => setQuantity(e.target.value)} />
      {kind === 'move' && (
        <Select label="To location" value={to} onChange={(e) => setTo(Number(e.target.value))}>
          {targets.map((l) => <option key={l.id} value={l.id}>{l.code} ({l.type})</option>)}
        </Select>
      )}
      <Input label="Note" value={note} maxLength={300} onChange={(e) => setNote(e.target.value)} placeholder={kind === 'out' ? 'e.g. Issued to production' : 'e.g. Putaway'} />
      <div className="flex justify-end gap-2 pt-1">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending}>{kind === 'out' ? 'Issue stock' : 'Move stock'}</Button>
      </div>
    </form>
  )
}
