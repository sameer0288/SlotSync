import { useState } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Plus, Trash2 } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useWarehouses } from '../../api/hooks'
import type { Adjustment, AdjustmentReason, AdjustmentStatus, Balance, Paged } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { dateTime, qty } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { BalancePicker, Delta } from '../../components/inventory'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Pagination, Select, Tabs } from '../../components/ui'

const statusTone: Record<AdjustmentStatus, 'amber' | 'green' | 'red'> = { PendingApproval: 'amber', Approved: 'green', Rejected: 'red' }
const statusLabel: Record<AdjustmentStatus, string> = { PendingApproval: 'Awaiting approval', Approved: 'Approved', Rejected: 'Rejected' }
const reasons: { value: AdjustmentReason; label: string; sign: -1 | 1 | 0 }[] = [
  { value: 'Damaged', label: 'Damaged (moves to damaged stock)', sign: -1 },
  { value: 'Lost', label: 'Lost / missing', sign: -1 },
  { value: 'Expired', label: 'Expired', sign: -1 },
  { value: 'Found', label: 'Found extra', sign: 1 },
  { value: 'Correction', label: 'Data correction (+ or −)', sign: 0 },
]

export default function Adjustments() {
  const { can } = useAuth()
  const [status, setStatus] = useState<'PendingApproval' | 'Approved' | 'Rejected' | ''>('PendingApproval')
  const [page, setPage] = useState(1)
  const [creating, setCreating] = useState(false)
  const [open, setOpen] = useState<string | null>(null)
  const data = useQuery({
    queryKey: ['inventory', 'adjustments', status, page],
    queryFn: async () => (await api.get<Paged<Adjustment>>('/inventory/adjustments', { params: { status: status || undefined, page } })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader
        title="Stock adjustments"
        subtitle="Corrections to stock are requested by one person and approved by another before stock changes."
        actions={can(P.InventoryAdjust) && <Button onClick={() => setCreating(true)}><Plus className="size-4" /> New adjustment</Button>}
      />
      <div className="mb-4">
        <Tabs value={status} onChange={(v) => { setStatus(v); setPage(1) }}
          options={[{ value: 'PendingApproval', label: 'Awaiting approval' }, { value: 'Approved', label: 'Approved' }, { value: 'Rejected', label: 'Rejected' }, { value: '', label: 'All' }]} />
      </div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.items.length === 0 && <EmptyState title="Nothing here" body={status === 'PendingApproval' ? 'No adjustments are waiting for approval.' : undefined} />}
      <div className="space-y-2">
        {data.data?.items.map((a) => (
          <Card key={a.id} className="flex flex-wrap items-center justify-between gap-3 p-4">
            <div>
              <p className="flex flex-wrap items-center gap-2 font-medium text-slate-900">
                <span className="font-mono">{a.number}</span><Badge tone={statusTone[a.status]}>{statusLabel[a.status]}</Badge><Badge>{a.reason}</Badge>
              </p>
              <p className="mt-0.5 text-sm text-slate-500">{a.warehouseCode} · requested by {a.requestedBy} · {dateTime(a.requestedUtc)}{a.note && ` · “${a.note}”`}</p>
            </div>
            <Button variant="secondary" onClick={() => setOpen(a.id)}>{a.status === 'PendingApproval' && can(P.InventoryApprove) ? 'Review' : 'View'}</Button>
          </Card>
        ))}
      </div>
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}

      <Modal open={creating} onClose={() => setCreating(false)} title="New stock adjustment">{creating && <CreateForm onDone={() => setCreating(false)} />}</Modal>
      <Modal open={!!open} onClose={() => setOpen(null)} title="Adjustment">{open && <Review id={open} onDone={() => setOpen(null)} />}</Modal>
    </div>
  )
}

function CreateForm({ onDone }: { onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const warehouses = useWarehouses()
  const [warehouseId, setWarehouseId] = useState(0)
  const [reason, setReason] = useState<AdjustmentReason>('Damaged')
  const [note, setNote] = useState('')
  const [lines, setLines] = useState<{ balance: Balance; change: string }[]>([])
  const wh = warehouseId || warehouses.data?.[0]?.id || 0
  const sign = reasons.find((r) => r.value === reason)!.sign

  const save = useMutation({
    mutationFn: () => api.post('/inventory/adjustments', {
      warehouseId: wh, reason, note: note || null,
      lines: lines.map((l) => ({ balanceId: l.balance.id, quantityChange: sign === 0 ? Number(l.change) : sign * Math.abs(Number(l.change)) })),
    }),
    onSuccess: () => { toast('Adjustment sent for approval'); qc.invalidateQueries({ queryKey: ['inventory'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <div className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Select label="Warehouse" value={wh} onChange={(e) => { setWarehouseId(Number(e.target.value)); setLines([]) }}>
          {warehouses.data?.map((w) => <option key={w.id} value={w.id}>{w.code}</option>)}
        </Select>
        <Select label="Reason" value={reason} onChange={(e) => setReason(e.target.value as AdjustmentReason)}>
          {reasons.map((r) => <option key={r.value} value={r.value}>{r.label}</option>)}
        </Select>
      </div>
      <BalancePicker warehouseId={wh} exclude={lines.map((l) => l.balance.id)} onPick={(b) => setLines([...lines, { balance: b, change: '' }])} />
      {lines.length > 0 && (
        <ul className="divide-y divide-slate-100 rounded-lg border border-slate-200">
          {lines.map((l, i) => (
            <li key={l.balance.id} className="flex items-center gap-3 px-3 py-2 text-sm">
              <span className="min-w-0 flex-1"><span className="block truncate text-slate-900">{l.balance.productName}</span>
                <span className="font-mono text-xs text-slate-500">{l.balance.locationCode}{l.balance.batchNo && ` · ${l.balance.batchNo}`} · {qty(l.balance.onHand)} on hand</span></span>
              <input type="number" step="0.001" required aria-label="Quantity" placeholder={sign === 0 ? '±qty' : 'qty'} value={l.change}
                onChange={(e) => setLines(lines.map((x, j) => (j === i ? { ...x, change: e.target.value } : x)))}
                className="w-24 rounded-lg border border-slate-300 px-2 py-1 text-right" />
              <button type="button" aria-label="Remove line" onClick={() => setLines(lines.filter((_, j) => j !== i))} className="rounded p-1 text-slate-400 hover:text-red-600"><Trash2 className="size-4" /></button>
            </li>
          ))}
        </ul>
      )}
      <Input label="Note for the approver" value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} />
      <div className="flex justify-end gap-2 pt-1">
        <Button variant="secondary" onClick={onDone}>Cancel</Button>
        <Button loading={save.isPending} disabled={lines.length === 0 || lines.some((l) => !Number(l.change))} onClick={() => save.mutate()}>Request approval</Button>
      </div>
    </div>
  )
}

function Review({ id, onDone }: { id: string; onDone: () => void }) {
  const { user, can } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [note, setNote] = useState('')
  const a = useQuery({ queryKey: ['inventory', 'adjustment', id], queryFn: async () => (await api.get<Adjustment>(`/inventory/adjustments/${id}`)).data })
  const decide = useMutation({
    mutationFn: (action: 'approve' | 'reject') => api.post(`/inventory/adjustments/${id}/${action}`, { note: note || null }),
    onSuccess: (_, action) => { toast(action === 'approve' ? 'Approved — stock updated' : 'Rejected'); qc.invalidateQueries({ queryKey: ['inventory'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  if (a.isPending) return <Loading />
  if (a.isError) return <ErrorState message={errorMessage(a.error)} />
  const d = a.data
  const own = d.requestedById === user?.id

  return (
    <div className="space-y-4 text-sm">
      <div className="flex flex-wrap items-center gap-2"><span className="font-mono font-medium">{d.number}</span><Badge tone={statusTone[d.status]}>{statusLabel[d.status]}</Badge><Badge>{d.reason}</Badge></div>
      <p className="text-slate-600">{d.warehouseCode} · requested by <strong>{d.requestedBy}</strong> on {dateTime(d.requestedUtc)}</p>
      {d.note && <p className="rounded-lg bg-slate-50 p-3 text-slate-700">“{d.note}”</p>}
      <ul className="divide-y divide-slate-100 rounded-lg border border-slate-200">
        {d.lines.map((l) => (
          <li key={l.id} className="flex items-center justify-between gap-3 px-3 py-2">
            <span><span className="block text-slate-900">{l.productName}</span><span className="font-mono text-xs text-slate-500">{l.sku} · {l.locationCode}{l.batchNo && ` · ${l.batchNo}`}</span></span>
            <Delta value={l.quantity} />
          </li>
        ))}
      </ul>
      {d.decidedBy && <p className="text-slate-600">{d.status} by <strong>{d.decidedBy}</strong> on {dateTime(d.decidedUtc!)}{d.decisionNote && ` — “${d.decisionNote}”`}</p>}
      {d.status === 'PendingApproval' && can(P.InventoryApprove) && (own
        ? <p className="rounded-lg bg-amber-50 p-3 text-amber-900">You requested this adjustment, so another approver has to review it.</p>
        : <>
            <Input label="Decision note (optional)" value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} />
            <div className="flex justify-end gap-2">
              <Button variant="danger" loading={decide.isPending && decide.variables === 'reject'} disabled={decide.isPending} onClick={() => decide.mutate('reject')}>Reject</Button>
              <Button loading={decide.isPending && decide.variables === 'approve'} disabled={decide.isPending} onClick={() => decide.mutate('approve')}>Approve &amp; post</Button>
            </div>
          </>)}
    </div>
  )
}
