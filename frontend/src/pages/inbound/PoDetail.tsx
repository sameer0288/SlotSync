import { useRef, useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { PackageCheck, Pencil, Truck } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useLocations } from '../../api/hooks'
import type { GoodsReceipt, Paged, PurchaseOrder, Shipment } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { dateTime, qty, rupees, todayIn } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { PoBadge } from '../../components/inbound'
import { ShipmentRow } from '../../components/ShipmentRow'
import { Button, Card, ErrorState, Input, Loading, Modal, PageHeader } from '../../components/ui'

type Action = 'submit' | 'approve' | 'reject' | 'cancel' | 'close'
const done: Record<Action, string> = { submit: 'Submitted for approval', approve: 'Order approved', reject: 'Order rejected', cancel: 'Order cancelled', close: 'Order closed short' }

export default function PoDetail() {
  const { id } = useParams()
  const { user, can } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [dialog, setDialog] = useState<'receive' | 'shipment' | Action | null>(null)

  const po = useQuery({ queryKey: ['purchase-order', id], queryFn: async () => (await api.get<PurchaseOrder>(`/purchase-orders/${id}`)).data })
  const receipts = useQuery({ queryKey: ['goods-receipts', id], queryFn: async () => (await api.get<Paged<GoodsReceipt>>('/goods-receipts', { params: { purchaseOrderId: id, pageSize: 50 } })).data.items })
  const shipments = useQuery({
    queryKey: ['shipments', 'po', id],
    queryFn: async () => (await api.get<Paged<Shipment>>('/shipments', { params: { direction: 'Inbound', pageSize: 100 } })).data.items.filter((s) => s.purchaseOrderId === id),
  })
  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['purchase-order', id] })
    qc.invalidateQueries({ queryKey: ['purchase-orders'] })
    qc.invalidateQueries({ queryKey: ['goods-receipts'] })
    qc.invalidateQueries({ queryKey: ['shipments'] })
    qc.invalidateQueries({ queryKey: ['inventory'] })
  }
  const act = useMutation({
    mutationFn: ({ action, reason }: { action: Action; reason?: string }) => api.post(`/purchase-orders/${id}/${action}`, { reason: reason || null, version: po.data?.version }),
    onSuccess: (_, v) => { toast(done[v.action]); setDialog(null); refresh() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  if (po.isPending) return <Loading />
  if (po.isError) return <ErrorState message={errorMessage(po.error)} />
  const o = po.data
  const open = o.status === 'Approved' || o.status === 'PartiallyReceived'
  const own = o.createdById === user?.id

  return (
    <div className="mx-auto max-w-6xl">
      <Link to="/inbound/purchase-orders" className="text-sm text-slate-500 hover:text-slate-900">← Purchase orders</Link>
      <PageHeader
        title={o.number}
        subtitle={`${o.supplierName} → ${o.warehouseCode} · expected ${new Date(o.expectedDate).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' })}`}
        actions={<>
          {(o.status === 'Draft' || o.status === 'Rejected') && can(P.PurchaseCreate) && <Link to={`/inbound/purchase-orders/${o.id}/edit`} className="inline-flex items-center gap-2 rounded-lg border border-slate-300 bg-white px-4 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50"><Pencil className="size-4" /> Edit</Link>}
          {o.status === 'Draft' && can(P.PurchaseCreate) && <Button loading={act.isPending} onClick={() => act.mutate({ action: 'submit' })}>Submit for approval</Button>}
          {o.status === 'PendingApproval' && can(P.PurchaseApprove) && <>
            <Button variant="danger" onClick={() => setDialog('reject')}>Reject</Button>
            <Button loading={act.isPending} onClick={() => act.mutate({ action: 'approve' })}>Approve</Button>
          </>}
          {open && can(P.GoodsReceiptCreate) && <Button onClick={() => setDialog('receive')}><PackageCheck className="size-4" /> Receive goods</Button>}
          {['Draft', 'PendingApproval', 'Approved', 'Rejected'].includes(o.status) && o.lines?.every((l) => l.quantityReceived === 0) && (can(P.PurchaseCreate) || can(P.PurchaseApprove)) &&
            <Button variant="ghost" onClick={() => setDialog('cancel')}>Cancel order</Button>}
          {o.status === 'PartiallyReceived' && can(P.PurchaseApprove) && <Button variant="secondary" onClick={() => setDialog('close')}>Close short</Button>}
        </>}
      />

      <div className="mb-6 flex flex-wrap items-center gap-3 text-sm text-slate-600">
        <PoBadge status={o.status} />
        <span>Created by {o.createdBy} · {dateTime(o.createdUtc)}</span>
        {o.approvedBy && <span>· Approved by {o.approvedBy} · {dateTime(o.approvedUtc!)}</span>}
      </div>
      {o.statusReason && <p className="mb-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-900">{o.status === 'Rejected' ? 'Rejected: ' : ''}{o.statusReason}</p>}
      {o.status === 'PendingApproval' && can(P.PurchaseApprove) && own && <p className="mb-4 rounded-lg bg-slate-50 p-3 text-sm text-slate-600">You created this order. Orders above the self-approval limit must be approved by someone else.</p>}

      <Card className="overflow-x-auto">
        <table className="w-full min-w-[760px] text-sm">
          <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
            <tr><th className="px-4 py-3">Product</th><th className="px-4 py-3 text-right">Ordered</th><th className="px-4 py-3 text-right">Received</th><th className="px-4 py-3 text-right">Remaining</th><th className="px-4 py-3 text-right">Unit price</th><th className="px-4 py-3 text-right">GST</th><th className="px-4 py-3 text-right">Line total</th></tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {o.lines?.map((l) => (
              <tr key={l.id}>
                <td className="px-4 py-2.5"><p className="text-slate-900">{l.productName}</p><p className="font-mono text-xs text-slate-500">{l.sku} · {l.unit}</p></td>
                <td className="px-4 py-2.5 text-right tabular-nums">{qty(l.quantityOrdered)}</td>
                <td className="px-4 py-2.5 text-right tabular-nums text-emerald-700">{l.quantityReceived ? qty(l.quantityReceived) : '—'}</td>
                <td className="px-4 py-2.5 text-right tabular-nums">{l.quantityRemaining ? qty(l.quantityRemaining) : <span className="text-slate-400">—</span>}</td>
                <td className="px-4 py-2.5 text-right tabular-nums">{rupees(l.unitPrice)}</td>
                <td className="px-4 py-2.5 text-right tabular-nums text-slate-600">{l.taxRatePercent}%</td>
                <td className="px-4 py-2.5 text-right tabular-nums font-medium">{rupees(l.lineTotal)}</td>
              </tr>
            ))}
          </tbody>
        </table>
        <dl className="ml-auto grid w-72 grid-cols-2 gap-y-1 p-4 text-sm">
          <dt className="text-slate-500">Subtotal</dt><dd className="text-right tabular-nums">{rupees(o.subtotal)}</dd>
          <dt className="text-slate-500">GST</dt><dd className="text-right tabular-nums">{rupees(o.taxTotal)}</dd>
          <dt className="font-medium">Total</dt><dd className="text-right text-base font-semibold tabular-nums">{rupees(o.total)}</dd>
        </dl>
      </Card>

      <div className="mt-6 grid gap-6 lg:grid-cols-2">
        <Card className="p-5">
          <div className="flex items-center justify-between">
            <h2 className="font-semibold text-slate-900">Inbound shipments</h2>
            {open && (can(P.PurchaseCreate) || can(P.GoodsReceiptCreate)) && <Button variant="secondary" className="px-3 py-1.5" onClick={() => setDialog('shipment')}><Truck className="size-4" /> Record shipment</Button>}
          </div>
          {shipments.data?.length === 0 && <p className="mt-3 text-sm text-slate-500">No shipment recorded yet.</p>}
          <ul className="mt-3 space-y-3">{shipments.data?.map((s) => <ShipmentRow key={s.id} s={s} onChanged={refresh} />)}</ul>
        </Card>
        <Card className="p-5">
          <h2 className="font-semibold text-slate-900">Goods receipts</h2>
          {receipts.data?.length === 0 && <p className="mt-3 text-sm text-slate-500">Nothing received yet.</p>}
          <ul className="mt-3 divide-y divide-slate-100">
            {receipts.data?.map((g) => (
              <li key={g.id} className="py-2 text-sm">
                <p className="flex justify-between"><span className="font-mono font-medium text-slate-900">{g.number}</span><span className="text-slate-500">{dateTime(g.receivedUtc)}</span></p>
                <p className="text-xs text-slate-600">{g.receivedBy}{g.supplierDeliveryNote && ` · DN ${g.supplierDeliveryNote}`} · accepted <strong>{qty(g.totalAccepted)}</strong>
                  {g.totalDamaged > 0 && <span className="text-red-600"> · damaged {qty(g.totalDamaged)}</span>}
                  {g.totalMissing > 0 && <span className="text-amber-700"> · missing {qty(g.totalMissing)}</span>}</p>
              </li>
            ))}
          </ul>
        </Card>
      </div>

      <Modal open={dialog === 'receive'} onClose={() => setDialog(null)} title={`Receive goods — ${o.number}`}>
        {dialog === 'receive' && <ReceiveForm po={o} onDone={() => { setDialog(null); refresh() }} />}
      </Modal>
      <Modal open={dialog === 'shipment'} onClose={() => setDialog(null)} title="Record inbound shipment">
        {dialog === 'shipment' && <ShipmentForm poId={o.id} onDone={() => { setDialog(null); refresh() }} />}
      </Modal>
      <Modal open={dialog === 'reject' || dialog === 'cancel' || dialog === 'close'} onClose={() => setDialog(null)}
        title={dialog === 'reject' ? 'Reject order' : dialog === 'cancel' ? 'Cancel order' : 'Close order short'}>
        {(dialog === 'reject' || dialog === 'cancel' || dialog === 'close') &&
          <ReasonForm required={dialog === 'reject'} busy={act.isPending} onCancel={() => setDialog(null)} onSubmit={(reason) => act.mutate({ action: dialog, reason })}
            hint={dialog === 'close' ? 'The remaining quantity will not be received. Stock already received stays.' : undefined} />}
      </Modal>
    </div>
  )
}

function ReasonForm({ required, busy, hint, onSubmit, onCancel }: { required: boolean; busy: boolean; hint?: string; onSubmit: (r: string) => void; onCancel: () => void }) {
  const [reason, setReason] = useState('')
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); onSubmit(reason) }} className="space-y-3">
      {hint && <p className="text-sm text-slate-600">{hint}</p>}
      <Input label={required ? 'Reason' : 'Reason (optional)'} required={required} maxLength={500} value={reason} onChange={(e) => setReason(e.target.value)} />
      <div className="flex justify-end gap-2"><Button type="button" variant="secondary" onClick={onCancel}>Back</Button><Button type="submit" variant="danger" loading={busy}>Confirm</Button></div>
    </form>
  )
}

function ReceiveForm({ po, onDone }: { po: PurchaseOrder; onDone: () => void }) {
  const toast = useToast()
  const locations = useLocations(po.warehouseId)
  const key = useRef(crypto.randomUUID()) // retried submit = same GRN, goods received once
  const dock = locations.data?.find((l) => l.type === 'Receiving')?.id ?? 0
  const pending = (po.lines ?? []).filter((l) => l.quantityRemaining > 0)
  const [deliveryNote, setDeliveryNote] = useState('')
  const [rows, setRows] = useState(() => pending.map((l) => ({ lineId: l.id, shipped: String(l.quantityRemaining), damaged: '0', locationId: 0, batchNo: '', expiryDate: '' })))
  const save = useMutation({
    mutationFn: () => api.post('/goods-receipts', {
      purchaseOrderId: po.id, supplierDeliveryNote: deliveryNote || null, notes: null,
      lines: rows.map((r) => {
        const shipped = Number(r.shipped) || 0
        const damaged = Number(r.damaged) || 0
        return { purchaseOrderLineId: r.lineId, locationId: r.locationId || dock, quantityShipped: shipped, quantityAccepted: Math.max(0, shipped - damaged), quantityDamaged: damaged, batchNo: r.batchNo || null, expiryDate: r.expiryDate || null }
      }),
    }, { headers: { 'Idempotency-Key': key.current } }),
    onSuccess: () => { toast('Goods received — stock updated'); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  const set = (i: number, patch: Partial<(typeof rows)[number]>) => setRows(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)))

  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="max-h-[70vh] space-y-3 overflow-y-auto pr-1 text-sm">
      <Input label="Supplier delivery note / challan no." value={deliveryNote} maxLength={60} onChange={(e) => setDeliveryNote(e.target.value)} />
      <p className="text-slate-600">Enter what arrived. Good units go to the chosen location; damaged units are booked to quarantine as damaged stock.</p>
      {pending.map((l, i) => (
        <div key={l.id} className="rounded-lg border border-slate-200 p-3">
          <p className="font-medium text-slate-900">{l.productName} <span className="font-mono text-xs text-slate-500">{l.sku} · {qty(l.quantityRemaining)} outstanding</span></p>
          <div className="mt-2 grid grid-cols-2 gap-2 sm:grid-cols-3">
            <Input label="Shipped" type="number" min="0" step="0.001" value={rows[i].shipped} onChange={(e) => set(i, { shipped: e.target.value })} />
            <Input label="Damaged" type="number" min="0" step="0.001" value={rows[i].damaged} onChange={(e) => set(i, { damaged: e.target.value })}
              hint={`Accepted: ${qty(Math.max(0, (Number(rows[i].shipped) || 0) - (Number(rows[i].damaged) || 0)))}`} />
            <label className="block text-sm"><span className="font-medium text-slate-700">Put into</span>
              <select value={rows[i].locationId || dock} onChange={(e) => set(i, { locationId: Number(e.target.value) })} className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2">
                {locations.data?.filter((x) => x.type !== 'Quarantine').map((x) => <option key={x.id} value={x.id}>{x.code}</option>)}
              </select>
            </label>
            {l.tracksExpiry && <>
              <Input label="Batch" required value={rows[i].batchNo} onChange={(e) => set(i, { batchNo: e.target.value.toUpperCase() })} />
              <Input label="Expiry" type="date" required min={todayIn()} value={rows[i].expiryDate} onChange={(e) => set(i, { expiryDate: e.target.value })} />
            </>}
          </div>
        </div>
      ))}
      <div className="flex justify-end gap-2"><Button type="button" variant="secondary" onClick={onDone}>Cancel</Button><Button type="submit" loading={save.isPending}>Post goods receipt</Button></div>
    </form>
  )
}

function ShipmentForm({ poId, onDone }: { poId: string; onDone: () => void }) {
  const toast = useToast()
  const [f, setF] = useState({ carrier: '', trackingRef: '', expected: todayIn('Asia/Kolkata', 2), notes: '' })
  const save = useMutation({
    mutationFn: () => api.post(`/purchase-orders/${poId}/shipments`, { carrier: f.carrier || null, trackingRef: f.trackingRef || null, expectedUtc: new Date(`${f.expected}T10:00:00+05:30`).toISOString(), notes: f.notes || null }),
    onSuccess: () => { toast('Shipment recorded'); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Input label="Carrier" value={f.carrier} onChange={(e) => setF({ ...f, carrier: e.target.value })} placeholder="e.g. Delhivery" />
        <Input label="Tracking no." value={f.trackingRef} onChange={(e) => setF({ ...f, trackingRef: e.target.value })} />
      </div>
      <Input label="Expected arrival" type="date" required value={f.expected} onChange={(e) => setF({ ...f, expected: e.target.value })} />
      <Input label="Notes" value={f.notes} maxLength={500} onChange={(e) => setF({ ...f, notes: e.target.value })} />
      <div className="flex justify-end gap-2"><Button type="button" variant="secondary" onClick={onDone}>Cancel</Button><Button type="submit" loading={save.isPending}>Save</Button></div>
    </form>
  )
}
