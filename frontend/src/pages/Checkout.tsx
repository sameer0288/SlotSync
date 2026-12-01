import { useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import type { Booking, Payment } from '../api/types'
import { Badge, Button, Card, ErrorState, Loading } from '../components/ui'
import { useToast } from '../components/Toast'
import { duration, money, range, statusTone } from '../lib/format'

export default function Checkout() {
  const { id } = useParams()
  const qc = useQueryClient()
  const toast = useToast()
  const [now, setNow] = useState(() => Date.now())
  // One idempotency key per checkout attempt: a double-click or network retry cannot charge twice.
  const idempotencyKey = useRef(crypto.randomUUID())

  const booking = useQuery({ queryKey: ['booking', id], queryFn: async () => (await api.get<Booking>(`/bookings/${id}`)).data })

  useEffect(() => {
    const t = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(t)
  }, [])

  const pay = useMutation({
    mutationFn: async (testOutcome: 'success' | 'decline') =>
      (await api.post<Payment>(`/bookings/${id}/pay`, { testOutcome }, { headers: { 'Idempotency-Key': idempotencyKey.current } })).data,
    onSuccess: (p) => {
      if (p.status === 'Succeeded') toast('Payment received — your booking is confirmed!')
      else {
        toast(p.failureReason ?? 'Payment failed', 'error')
        idempotencyKey.current = crypto.randomUUID() // a NEW attempt after a decline gets a new key
      }
      qc.invalidateQueries({ queryKey: ['booking', id] })
      qc.invalidateQueries({ queryKey: ['bookings'] })
    },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  if (booking.isPending) return <Loading />
  if (booking.isError) return <ErrorState message={errorMessage(booking.error)} />
  const b = booking.data
  const secondsLeft = b.holdExpiresUtc ? Math.max(0, Math.floor((new Date(b.holdExpiresUtc).getTime() - now) / 1000)) : 0
  const expired = b.status === 'Pending' && secondsLeft === 0

  return (
    <div className="mx-auto max-w-2xl">
      <h1 className="text-2xl font-semibold tracking-tight text-slate-900">{b.status === 'Confirmed' ? 'Booking confirmed' : 'Checkout'}</h1>

      {b.status === 'Confirmed' && (
        <div className="mt-4 rounded-xl border border-emerald-200 bg-emerald-50 p-4 text-sm text-emerald-900">
          You're all set. A calendar invite is being synced, and you can manage this booking from <Link to="/bookings" className="font-medium underline">My bookings</Link>.
        </div>
      )}
      {b.status === 'Pending' && !expired && (
        <div className="mt-4 rounded-xl border border-amber-200 bg-amber-50 p-4 text-sm text-amber-900" aria-live="polite">
          We're holding this slot for you for <span className="font-semibold tabular-nums">{Math.floor(secondsLeft / 60)}:{String(secondsLeft % 60).padStart(2, '0')}</span>.
        </div>
      )}
      {(expired || b.status === 'Cancelled') && (
        <div className="mt-4 rounded-xl border border-red-200 bg-red-50 p-4 text-sm text-red-900">
          This reservation is no longer held. <Link to={`/spaces/${b.resourceId}`} className="font-medium underline">Pick a new time</Link>.
        </div>
      )}

      <Card className="mt-6 divide-y divide-slate-100">
        <div className="flex items-start justify-between gap-3 p-5">
          <div>
            <p className="font-medium text-slate-900">{b.resourceName}</p>
            <p className="text-sm text-slate-500">{b.locationName}, {b.cityName}</p>
            <p className="mt-2 text-sm text-slate-700">{range(b.startUtc, b.endUtc, b.timeZoneId)}</p>
            <p className="text-sm text-slate-500">{duration(b.durationMinutes)} · {b.attendees} {b.attendees === 1 ? 'person' : 'people'}{b.purpose && ` · ${b.purpose}`}</p>
          </div>
          <Badge tone={statusTone[b.status]}>{b.status}</Badge>
        </div>
        <div className="flex justify-between p-5 text-sm">
          <span className="text-slate-600">Total</span>
          <span className="text-lg font-semibold text-slate-900">{money(b.amountMinor, b.currency)}</span>
        </div>
        <div className="p-5 text-xs text-slate-500">
          Free cancellation until {b.freeCancellationHours}h before the start. Later cancellations are not refunded.
        </div>
      </Card>

      {b.status === 'Pending' && !expired && (
        <Card className="mt-6 p-5">
          <div className="flex items-center justify-between">
            <h2 className="font-semibold text-slate-900">Payment</h2>
            <Badge tone="amber">Test mode</Badge>
          </div>
          <p className="mt-2 text-sm text-slate-600">
            Payments run through a <strong>simulated gateway</strong>: no card details are collected and no money moves.
            A production build would open Razorpay/Stripe checkout here.
          </p>
          <div className="mt-4 flex flex-col gap-2 sm:flex-row">
            <Button loading={pay.isPending && pay.variables === 'success'} disabled={pay.isPending} onClick={() => pay.mutate('success')} className="sm:flex-1">
              Pay {money(b.amountMinor, b.currency)}
            </Button>
            <Button variant="secondary" disabled={pay.isPending} onClick={() => pay.mutate('decline')}>
              Simulate a declined card
            </Button>
          </div>
        </Card>
      )}
    </div>
  )
}
