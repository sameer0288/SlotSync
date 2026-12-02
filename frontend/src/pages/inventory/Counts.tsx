import { useState, type FormEvent } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ClipboardCheck, Plus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useWarehouses } from '../../api/hooks'
import type { CountStatus, Paged, StockCount } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { dateTime, qty } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { Delta } from '../../components/inventory'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Pagination, Select } from '../../components/ui'

const tone: Record<CountStatus, 'blue' | 'green' | 'slate'> = { Open: 'blue', Posted: 'green', Cancelled: 'slate' }

export function Counts() {
  const { can } = useAuth()
  const [page, setPage] = useState(1)
  const [creating, setCreating] = useState(false)
  const data = useQuery({
    queryKey: ['inventory', 'counts', page],
    queryFn: async () => (await api.get<Paged<StockCount>>('/inventory/counts', { params: { page } })).data,
    placeholderData: keepPreviousData,
  })
  return (
    <div className="mx-auto max-w-5xl">
      <PageHeader title="Stock counts" subtitle="Count the shelves, compare with the system, post the differences (reconciliation)."
        actions={can(P.InventoryReconcile) && <Button onClick={() => setCreating(true)}><Plus className="size-4" /> New count</Button>} />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.items.length === 0 && <EmptyState title="No counts yet" body="Start a count for a warehouse or a single zone." />}
      <div className="space-y-2">
        {data.data?.items.map((c) => (
          <Link key={c.id} to={`/inventory/counts/${c.id}`} className="block">
            <Card className="flex flex-wrap items-center justify-between gap-3 p-4 transition hover:border-brand-600">
              <div>
                <p className="flex items-center gap-2 font-medium text-slate-900"><span className="font-mono">{c.number}</span><Badge tone={tone[c.status]}>{c.status}</Badge></p>
                <p className="text-sm text-slate-500">{c.warehouseCode}{c.zone && ` · zone ${c.zone}`} · {c.createdBy} · {dateTime(c.createdUtc)}</p>
              </div>
              <div className="text-right text-sm text-slate-600">
                <p>{c.countedLines} / {c.lineCount} counted</p>
                {c.varianceLines > 0 && <p className="text-amber-700">{c.varianceLines} with differences</p>}
              </div>
            </Card>
          </Link>
        ))}
      </div>
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
      <Modal open={creating} onClose={() => setCreating(false)} title="New stock count">{creating && <CreateCount onDone={() => setCreating(false)} />}</Modal>
    </div>
  )
}

function CreateCount({ onDone }: { onDone: () => void }) {
  const navigate = useNavigate()
  const toast = useToast()
  const warehouses = useWarehouses()
  const [warehouseId, setWarehouseId] = useState(0)
  const [zone, setZone] = useState('A')
  const wh = warehouseId || warehouses.data?.[0]?.id || 0
  const create = useMutation({
    mutationFn: async () => (await api.post<StockCount>('/inventory/counts', { warehouseId: wh, zone: zone || null })).data,
    onSuccess: (c) => { toast(`${c.number} opened with ${c.lineCount} lines`); onDone(); navigate(`/inventory/counts/${c.id}`) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); create.mutate() }} className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Select label="Warehouse" value={wh} onChange={(e) => setWarehouseId(Number(e.target.value))}>
          {warehouses.data?.map((w) => <option key={w.id} value={w.id}>{w.code}</option>)}
        </Select>
        <Input label="Zone (empty = whole warehouse)" value={zone} maxLength={10} onChange={(e) => setZone(e.target.value.toUpperCase())} />
      </div>
      <p className="rounded-lg bg-slate-50 p-3 text-sm text-slate-600">The current system quantity of every stocked bin is frozen as the snapshot. Stock can keep moving while you count; only the difference you find is posted.</p>
      <div className="flex justify-end gap-2">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={create.isPending}>Open count</Button>
      </div>
    </form>
  )
}

export function CountSheet() {
  const { id } = useParams()
  const { can } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [edits, setEdits] = useState<Record<number, string>>({})
  const data = useQuery({ queryKey: ['inventory', 'count', id], queryFn: async () => (await api.get<StockCount>(`/inventory/counts/${id}`)).data })
  const refresh = () => { setEdits({}); qc.invalidateQueries({ queryKey: ['inventory'] }) }
  const save = useMutation({
    mutationFn: () => api.put(`/inventory/counts/${id}`, { lines: Object.entries(edits).map(([lineId, v]) => ({ lineId: Number(lineId), countedQuantity: v === '' ? null : Number(v) })) }),
    onSuccess: () => { toast('Counts saved'); refresh() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  const act = useMutation({
    mutationFn: (action: 'post' | 'cancel') => api.post(`/inventory/counts/${id}/${action}`),
    onSuccess: (_, a) => { toast(a === 'post' ? 'Posted — differences booked to stock' : 'Count cancelled'); refresh() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  if (data.isPending) return <Loading />
  if (data.isError) return <ErrorState message={errorMessage(data.error)} />
  const c = data.data
  const editable = c.status === 'Open' && can(P.InventoryReconcile)
  const dirty = Object.keys(edits).length > 0

  return (
    <div className="mx-auto max-w-5xl">
      <Link to="/inventory/counts" className="text-sm text-slate-500 hover:text-slate-900">← Stock counts</Link>
      <PageHeader title={c.number} subtitle={`${c.warehouseCode}${c.zone ? ` · zone ${c.zone}` : ''} · ${c.countedLines}/${c.lineCount} counted · ${c.varianceLines} with differences`}
        actions={editable && <>
          <Button variant="ghost" disabled={act.isPending} onClick={() => confirm('Cancel this count? Nothing will be posted.') && act.mutate('cancel')}>Cancel count</Button>
          <Button variant="secondary" loading={save.isPending} disabled={!dirty} onClick={() => save.mutate()}>Save counts</Button>
          <Button loading={act.isPending && act.variables === 'post'} disabled={dirty || c.countedLines === 0}
            onClick={() => confirm(`Post ${c.varianceLines} difference(s) to stock? This cannot be undone.`) && act.mutate('post')}>
            <ClipboardCheck className="size-4" /> Post differences
          </Button>
        </>} />
      {dirty && <p className="mb-3 rounded-lg bg-amber-50 p-3 text-sm text-amber-900">You have unsaved counts. Save them before posting.</p>}
      <Card className="overflow-x-auto">
        <table className="w-full min-w-[640px] text-sm">
          <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
            <tr><th className="px-4 py-3">Bin</th><th className="px-4 py-3">Product</th><th className="px-4 py-3 text-right">System</th><th className="px-4 py-3 text-right">Counted</th><th className="px-4 py-3 text-right">Difference</th></tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {c.lines!.map((l) => {
              const value = edits[l.id] ?? (l.quantity2 === null ? '' : String(l.quantity2))
              const diff = value === '' ? null : Number(value) - l.quantity
              return (
                <tr key={l.id}>
                  <td className="px-4 py-2 font-mono text-slate-800">{l.locationCode}</td>
                  <td className="px-4 py-2"><span className="text-slate-900">{l.productName}</span> <span className="font-mono text-xs text-slate-500">{l.sku}{l.batchNo && ` · ${l.batchNo}`}</span></td>
                  <td className="px-4 py-2 text-right tabular-nums text-slate-600">{qty(l.quantity)}</td>
                  <td className="px-4 py-2 text-right">
                    {editable
                      ? <input type="number" min="0" step="0.001" aria-label={`Counted ${l.sku} at ${l.locationCode}`} value={value}
                          onChange={(e) => setEdits({ ...edits, [l.id]: e.target.value })} className="w-24 rounded-lg border border-slate-300 px-2 py-1 text-right" />
                      : <span className="tabular-nums">{l.quantity2 === null ? '—' : qty(l.quantity2)}</span>}
                  </td>
                  <td className="px-4 py-2 text-right">{diff === null ? <span className="text-slate-400">—</span> : <Delta value={diff} />}</td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </Card>
    </div>
  )
}
