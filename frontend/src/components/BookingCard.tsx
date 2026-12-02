import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import type { Booking } from '../api/types'
import { useToast } from './Toast'
import { Badge, Button, Card, Input, Modal } from './ui'
import { duration, money, range, statusTone, time, zonedToUtc } from '../lib/format'

function localParts(iso: string, timeZone: string) {
  const f = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
  const p = Object.fromEntries(f.formatToParts(new Date(iso)).map((x) => [x.type, x.value]))
  return { day: `${p.year}-${p.month}-${p.day}`, hhmm: `${p.hour}:${p.minute}` }
}

export function BookingCard({ b, showUser }: { b: Booking; showUser?: boolean }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [confirmCancel, setConfirmCancel] = useState(false)
  const [editing, setEditing] = useState(false)
  const [now] = useState(() => Date.now()) // snapshot at mount; the list refetches after every change

  const upcoming = (b.status === 'Confirmed' || b.status === 'Pending') && new Date(b.startUtc).getTime() > now
  const hoursUntil = (new Date(b.startUtc).getTime() - now) / 3_600_000
  const refundable = b.paymentStatus === 'Succeeded' && hoursUntil >= b.freeCancellationHours
  const holdLive = b.status === 'Pending' && b.holdExpiresUtc && new Date(b.holdExpiresUtc).getTime() > now

  const cancel = useMutation({
    mutationFn: async () => (await api.delete<Booking>(`/bookings/${b.id}`)).data,
    onSuccess: (r) => {
      toast(r.refundedAmountMinor > 0 ? `Cancelled. ${money(r.refundedAmountMinor, r.currency)} refunded.` : 'Booking cancelled.')
      qc.invalidateQueries({ queryKey: ['bookings'] })
      setConfirmCancel(false)
    },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <Card className="p-4 sm:p-5">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2">
            <Link to={`/spaces/${b.resourceId}`} className="font-medium text-slate-900 hover:text-brand-700">{b.resourceName}</Link>
            <Badge tone={statusTone[b.status]}>{b.status === 'Pending' && !holdLive ? 'Expired' : b.status}</Badge>
            {b.refundedAmountMinor > 0 && <Badge tone="blue">Refunded {money(b.refundedAmountMinor, b.currency)}</Badge>}
          </div>
          <p className="mt-1 text-sm text-slate-700">{range(b.startUtc, b.endUtc, b.timeZoneId)}</p>
          <p className="text-sm text-slate-500">
            {b.locationName}, {b.cityName} · {duration(b.durationMinutes)} · {b.attendees} ppl{b.purpose && ` · ${b.purpose}`}
            {showUser && ` · ${b.userName}`}
          </p>
        </div>
        <div className="flex shrink-0 flex-wrap items-center gap-2 sm:flex-col sm:items-end">
          <span className="font-semibold text-slate-900">{money(b.amountMinor, b.currency)}</span>
          {upcoming && (
            <div className="flex gap-2">
              {holdLive && <Link to={`/checkout/${b.id}`} className="rounded-lg bg-brand-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-brand-700">Pay now</Link>}
              {!showUser && <Button variant="secondary" className="px-3 py-1.5" onClick={() => setEditing(true)}>Edit</Button>}
              <Button variant="ghost" className="px-3 py-1.5 text-red-600 hover:bg-red-50" onClick={() => setConfirmCancel(true)}>Cancel</Button>
            </div>
          )}
        </div>
      </div>

      <Modal open={confirmCancel} onClose={() => setConfirmCancel(false)} title="Cancel this booking?">
        <p className="text-sm text-slate-600">
          {b.resourceName}, {range(b.startUtc, b.endUtc, b.timeZoneId)}.
        </p>
        <p className="mt-3 rounded-lg bg-slate-50 p-3 text-sm text-slate-700">
          {b.paymentStatus !== 'Succeeded'
            ? 'This booking is not paid, so nothing is charged.'
            : showUser || refundable
              ? `A full refund of ${money(b.amountMinor, b.currency)} will be issued.`
              : `It's less than ${b.freeCancellationHours}h before the start, so this cancellation is not refunded.`}
        </p>
        <div className="mt-5 flex justify-end gap-2">
          <Button variant="secondary" onClick={() => setConfirmCancel(false)}>Keep booking</Button>
          <Button variant="danger" loading={cancel.isPending} onClick={() => cancel.mutate()}>Cancel booking</Button>
        </div>
      </Modal>

      <Modal open={editing} onClose={() => setEditing(false)} title="Edit booking">
        <EditForm b={b} onDone={() => setEditing(false)} />
      </Modal>
    </Card>
  )
}

function EditForm({ b, onDone }: { b: Booking; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const start = localParts(b.startUtc, b.timeZoneId)
  const [day, setDay] = useState(start.day)
  const [hhmm, setHhmm] = useState(start.hhmm)
  const [attendees, setAttendees] = useState(b.attendees)
  const [purpose, setPurpose] = useState(b.purpose ?? '')

  const save = useMutation({
    mutationFn: async () => {
      const startUtc = zonedToUtc(day, hhmm, b.timeZoneId)
      const endUtc = new Date(new Date(startUtc).getTime() + b.durationMinutes * 60_000).toISOString()
      return (await api.put<Booking>(`/bookings/${b.id}`, { startUtc, endUtc, attendees, purpose: purpose || null })).data
    },
    onSuccess: (r) => {
      toast(`Updated: ${time(r.startUtc, r.timeZoneId)} – ${time(r.endUtc, r.timeZoneId)}`)
      qc.invalidateQueries({ queryKey: ['bookings'] })
      onDone()
    },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Input label="Date" type="date" value={day} onChange={(e) => setDay(e.target.value)} required />
        <Input label="Start" type="time" step={900} value={hhmm} onChange={(e) => setHhmm(e.target.value)} required />
      </div>
      <p className="text-xs text-slate-500">Duration stays {duration(b.durationMinutes)} (the price is already set). Times in {b.cityName}.</p>
      <Input label="People" type="number" min={1} value={attendees} onChange={(e) => setAttendees(Number(e.target.value))} />
      <Input label="Purpose" value={purpose} maxLength={500} onChange={(e) => setPurpose(e.target.value)} />
      <div className="flex justify-end gap-2 pt-2">
        <Button type="button" variant="secondary" onClick={onDone}>Close</Button>
        <Button type="submit" loading={save.isPending}>Save changes</Button>
      </div>
    </form>
  )
}
