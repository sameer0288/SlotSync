import { useMutation, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import type { Shipment, ShipmentStatus } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { P } from '../lib/permissions'
import { dateTime } from '../lib/format'
import { useToast } from './Toast'
import { ShipmentBadge, shipLabel } from './inbound'
import { Button } from './ui'
export function ShipmentRow({ s, onChanged }: { s: Shipment; onChanged: () => void }) {
  const { can } = useAuth()
  const toast = useToast()
  const detail = useQuery({ queryKey: ['shipments', s.id], queryFn: async () => (await api.get<Shipment>(`/shipments/${s.id}`)).data })
  const move = useMutation({
    mutationFn: (status: ShipmentStatus) => {
      const note = status === 'Exception' ? prompt('What went wrong? (delay, damage, wrong address...)') : null
      if (status === 'Exception' && !note) throw new Error('A note is required for an exception.')
      return api.patch(`/shipments/${s.id}/status`, { status, note, version: detail.data?.version ?? s.version })
    },
    onSuccess: () => { toast('Shipment updated'); onChanged() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  // Delivery is confirmed by posting the goods receipt, so it's not offered as a manual button.
  const next = (detail.data?.nextStatuses ?? []).filter((x) => x !== 'Delivered')
  return (
    <li className="rounded-lg border border-slate-200 p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-mono font-medium text-slate-900">{s.number}</span>
        <ShipmentBadge status={s.status} late={s.isLate} />
      </div>
      <p className="mt-1 text-xs text-slate-600">{s.carrier ?? 'Carrier n/a'}{s.trackingRef && ` · ${s.trackingRef}`} · expected {dateTime(s.expectedUtc)}</p>
      {detail.data?.history && (
        <ol className="mt-2 space-y-0.5 border-l border-slate-200 pl-3 text-xs text-slate-500">
          {detail.data.history.map((h, i) => <li key={i}><span className="font-medium text-slate-700">{shipLabel[h.toStatus]}</span> · {dateTime(h.changedUtc)}{h.changedBy && ` · ${h.changedBy}`}{h.note && ` — ${h.note}`}</li>)}
        </ol>
      )}
      {next.length > 0 && can(P.ShipmentUpdateStatus) && (
        <div className="mt-2 flex flex-wrap gap-1">
          {next.map((st) => <Button key={st} variant="ghost" className="px-2 py-1 text-xs" disabled={move.isPending} onClick={() => move.mutate(st)}>Mark {shipLabel[st].toLowerCase()}</Button>)}
        </div>
      )}
    </li>
  )
}
