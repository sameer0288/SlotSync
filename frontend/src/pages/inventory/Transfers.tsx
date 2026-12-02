import { useState } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowRight, Plus, Trash2 } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useLocations, useWarehouses } from '../../api/hooks'
import type { Balance, Paged, Transfer, TransferStatus } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { dateTime, qty } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { BalancePicker } from '../../components/inventory'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Pagination, Select, Tabs } from '../../components/ui'

const tone: Record<TransferStatus, 'blue' | 'amber' | 'green' | 'slate'> = { Requested: 'blue', InTransit: 'amber', Received: 'green', Cancelled: 'slate' }
const statusLabel: Record<TransferStatus, string> = { Requested: 'Requested', InTransit: 'In transit', Received: 'Received', Cancelled: 'Cancelled' }

export default function Transfers() {
  const { can } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [status, setStatus] = useState<TransferStatus | ''>('')
  const [page, setPage] = useState(1)
  const [creating, setCreating] = useState(false)
  const [receiving, setReceiving] = useState<Transfer | null>(null)
  const data = useQuery({
    queryKey: ['inventory', 'transfers', status, page],
    queryFn: async () => (await api.get<Paged<Transfer>>('/inventory/transfers', { params: { status: status || undefined, page } })).data,
    placeholderData: keepPreviousData,
  })
  const act = useMutation({
    mutationFn: ({ id, action }: { id: string; action: 'dispatch' | 'cancel' }) => api.post(`/inventory/transfers/${id}/${action}`),
    onSuccess: (_, v) => { toast(v.action === 'dispatch' ? 'Dispatched — stock left the source warehouse' : 'Transfer cancelled'); qc.invalidateQueries({ queryKey: ['inventory'] }) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  const canTransfer = can(P.InventoryTransfer)
  // Dispatch needs access to the source, receive to the destination (the API enforces the same).
  const mine = useWarehouses()
  const inScope = (id: number) => !!mine.data?.some((w) => w.id === id)

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="Warehouse transfers" subtitle="Stock leaves the source on dispatch and arrives at the destination when received."
        actions={canTransfer && <Button onClick={() => setCreating(true)}><Plus className="size-4" /> New transfer</Button>} />
      <div className="mb-4">
        <Tabs value={status} onChange={(v) => { setStatus(v); setPage(1) }}
          options={[{ value: '', label: 'All' }, { value: 'Requested', label: 'Requested' }, { value: 'InTransit', label: 'In transit' }, { value: 'Received', label: 'Received' }]} />
      </div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.items.length === 0 && <EmptyState title="No transfers" />}
      <div className="space-y-2">
        {data.data?.items.map((t) => (
          <Card key={t.id} className="p-4">
            <div className="flex flex-wrap items-start justify-between gap-3">
              <div>
                <p className="flex flex-wrap items-center gap-2 font-medium text-slate-900">
                  <span className="font-mono">{t.number}</span><Badge tone={tone[t.status]}>{statusLabel[t.status]}</Badge>
                </p>
                <p className="mt-1 flex items-center gap-1.5 font-mono text-sm text-slate-700">{t.fromWarehouseCode}<ArrowRight className="size-3.5 text-slate-400" />{t.toWarehouseCode}</p>
                <p className="text-xs text-slate-500">by {t.createdBy} · {dateTime(t.createdUtc)}{t.note && ` · “${t.note}”`}</p>
              </div>
              {canTransfer && (
                <div className="flex gap-2">
                  {t.status === 'Requested' && inScope(t.fromWarehouseId) && <>
                    <Button variant="ghost" disabled={act.isPending} onClick={() => act.mutate({ id: t.id, action: 'cancel' })}>Cancel</Button>
                    <Button loading={act.isPending && act.variables?.id === t.id} onClick={() => act.mutate({ id: t.id, action: 'dispatch' })}>Dispatch</Button>
                  </>}
                  {t.status === 'InTransit' && (inScope(t.toWarehouseId)
                    ? <Button onClick={() => setReceiving(t)}>Receive</Button>
                    : <span className="text-xs text-slate-500">Awaiting receipt at {t.toWarehouseCode}</span>)}
                </div>
              )}
            </div>
            <ul className="mt-3 divide-y divide-slate-100 rounded-lg border border-slate-100 text-sm">
              {t.lines.map((l) => (
                <li key={l.id} className="flex flex-wrap justify-between gap-2 px-3 py-1.5">
                  <span className="text-slate-800">{l.productName} <span className="font-mono text-xs text-slate-500">{l.sku}{l.batchNo && ` · ${l.batchNo}`} · from {l.locationCode}</span></span>
                  <span className="tabular-nums text-slate-700">
                    {qty(l.quantity)}{l.quantity2 !== null && <> → received <strong className={l.quantity2 < l.quantity ? 'text-red-600' : ''}>{qty(l.quantity2)}</strong> at {l.toLocationCode}</>}
                  </span>
                </li>
              ))}
            </ul>
          </Card>
        ))}
      </div>
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
      <Modal open={creating} onClose={() => setCreating(false)} title="New transfer">{creating && <CreateForm onDone={() => setCreating(false)} />}</Modal>
      <Modal open={!!receiving} onClose={() => setReceiving(null)} title={`Receive ${receiving?.number ?? ''}`}>{receiving && <ReceiveForm t={receiving} onDone={() => setReceiving(null)} />}</Modal>
    </div>
  )
}

function CreateForm({ onDone }: { onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const mine = useWarehouses()
  const destinations = useQuery({ queryKey: ['warehouses', 'destinations'], queryFn: async () => (await api.get<{ id: number; code: string; name: string }[]>('/warehouses/destinations')).data })
  const [from, setFrom] = useState(0)
  const [to, setTo] = useState(0)
  const [note, setNote] = useState('')
  const [lines, setLines] = useState<{ balance: Balance; quantity: string }[]>([])
  // Destinations can be any warehouse the user can see; scoped users may only see their own.
  const fromId = from || mine.data?.[0]?.id || 0
  const toId = to || destinations.data?.find((w) => w.id !== fromId)?.id || 0
  const save = useMutation({
    mutationFn: () => api.post('/inventory/transfers', { fromWarehouseId: fromId, toWarehouseId: toId, note: note || null, lines: lines.map((l) => ({ balanceId: l.balance.id, quantity: Number(l.quantity) })) }),
    onSuccess: () => { toast('Transfer requested'); qc.invalidateQueries({ queryKey: ['inventory'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <div className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Select label="From" value={fromId} onChange={(e) => { setFrom(Number(e.target.value)); setLines([]) }}>
          {mine.data?.map((w) => <option key={w.id} value={w.id}>{w.code}</option>)}
        </Select>
        <Select label="To" value={toId} onChange={(e) => setTo(Number(e.target.value))}>
          {destinations.data?.filter((w) => w.id !== fromId).map((w) => <option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}
        </Select>
      </div>
      <BalancePicker warehouseId={fromId} exclude={lines.map((l) => l.balance.id)} onPick={(b) => setLines([...lines, { balance: b, quantity: '' }])} />
      {lines.length > 0 && (
        <ul className="divide-y divide-slate-100 rounded-lg border border-slate-200 text-sm">
          {lines.map((l, i) => (
            <li key={l.balance.id} className="flex items-center gap-3 px-3 py-2">
              <span className="min-w-0 flex-1"><span className="block truncate">{l.balance.productName}</span><span className="font-mono text-xs text-slate-500">{l.balance.locationCode}{l.balance.batchNo && ` · ${l.balance.batchNo}`} · {qty(l.balance.available)} avail.</span></span>
              <input type="number" min="0.001" step="0.001" max={l.balance.available} aria-label="Quantity" value={l.quantity}
                onChange={(e) => setLines(lines.map((x, j) => (j === i ? { ...x, quantity: e.target.value } : x)))} className="w-24 rounded-lg border border-slate-300 px-2 py-1 text-right" />
              <button type="button" aria-label="Remove line" onClick={() => setLines(lines.filter((_, j) => j !== i))} className="rounded p-1 text-slate-400 hover:text-red-600"><Trash2 className="size-4" /></button>
            </li>
          ))}
        </ul>
      )}
      <Input label="Note" value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} />
      <div className="flex justify-end gap-2">
        <Button variant="secondary" onClick={onDone}>Cancel</Button>
        <Button loading={save.isPending} disabled={!toId || lines.length === 0 || lines.some((l) => !(Number(l.quantity) > 0))} onClick={() => save.mutate()}>Request transfer</Button>
      </div>
    </div>
  )
}

function ReceiveForm({ t, onDone }: { t: Transfer; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const locations = useLocations(t.toWarehouseId)
  const dock = locations.data?.find((l) => l.type === 'Receiving')?.id ?? locations.data?.[0]?.id ?? 0
  const [rows, setRows] = useState(() => t.lines.map((l) => ({ lineId: l.id, quantityReceived: String(l.quantity), toLocationId: 0 })))
  const save = useMutation({
    mutationFn: () => api.post(`/inventory/transfers/${t.id}/receive`, { lines: rows.map((r) => ({ lineId: r.lineId, quantityReceived: Number(r.quantityReceived), toLocationId: r.toLocationId || dock })) }),
    onSuccess: () => { toast('Received — stock added at the destination'); qc.invalidateQueries({ queryKey: ['inventory'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <div className="space-y-3 text-sm">
      <p className="text-slate-600">Enter what actually arrived. A lower quantity records a shortage on the transfer.</p>
      {t.lines.map((l, i) => (
        <div key={l.id} className="grid grid-cols-[1fr_90px_140px] items-end gap-2 rounded-lg border border-slate-200 p-2">
          <span><span className="block text-slate-900">{l.productName}</span><span className="font-mono text-xs text-slate-500">sent {qty(l.quantity)}{l.batchNo && ` · ${l.batchNo}`}</span></span>
          <input type="number" min="0" step="0.001" max={l.quantity} aria-label="Received" value={rows[i].quantityReceived}
            onChange={(e) => setRows(rows.map((r, j) => (j === i ? { ...r, quantityReceived: e.target.value } : r)))} className="rounded-lg border border-slate-300 px-2 py-1 text-right" />
          <select aria-label="Put into location" value={rows[i].toLocationId || dock} onChange={(e) => setRows(rows.map((r, j) => (j === i ? { ...r, toLocationId: Number(e.target.value) } : r)))}
            className="rounded-lg border border-slate-300 px-2 py-1">
            {locations.data?.filter((x) => x.type !== 'Quarantine').map((x) => <option key={x.id} value={x.id}>{x.code}</option>)}
          </select>
        </div>
      ))}
      <div className="flex justify-end gap-2">
        <Button variant="secondary" onClick={onDone}>Cancel</Button>
        <Button loading={save.isPending} onClick={() => save.mutate()}>Confirm receipt</Button>
      </div>
    </div>
  )
}
