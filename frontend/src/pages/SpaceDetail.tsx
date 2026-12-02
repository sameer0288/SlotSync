import { useMemo, useState } from 'react'
import { Link, useParams, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import { useBookSlot } from '../api/hooks'
import type { DayAvailability, ResourceDetail } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { P } from '../lib/permissions'
import { DayTimeline } from '../components/DayTimeline'
import { Badge, Button, Card, ErrorState, Input, Loading, Select, SpaceImage } from '../components/ui'
import { duration as fmtDuration, money, time, todayIn } from '../lib/format'

const days = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

export default function SpaceDetail() {
  const id = Number(useParams().id)
  const [params] = useSearchParams()
  const { user, can } = useAuth()
  const [date, setDate] = useState(params.get('date') ?? todayIn('Asia/Kolkata', 1))
  const [minutes, setMinutes] = useState(60)
  const [attendees, setAttendees] = useState(1)
  const [purpose, setPurpose] = useState('')
  const book = useBookSlot()

  const space = useQuery({ queryKey: ['resource', id], queryFn: async () => (await api.get<ResourceDetail>(`/resources/${id}`)).data })
  const day = useQuery({
    queryKey: ['availability', id, date],
    queryFn: async () => (await api.get<DayAvailability>('/availability', { params: { resourceId: id, date } })).data,
    enabled: !!space.data,
  })

  // Start times every 15 min that fit `minutes` inside a free window (the server re-checks everything).
  const starts = useMemo(() => {
    if (!day.data) return []
    const step = 15 * 60_000
    const out: { startUtc: string; endUtc: string }[] = []
    for (const w of day.data.free) {
      const end = new Date(w.endUtc).getTime()
      for (let t = Math.ceil(new Date(w.startUtc).getTime() / step) * step; t + minutes * 60_000 <= end; t += step)
        out.push({ startUtc: new Date(t).toISOString(), endUtc: new Date(t + minutes * 60_000).toISOString() })
    }
    return out
  }, [day.data, minutes])

  if (space.isPending) return <Loading />
  if (space.isError) return <ErrorState message={errorMessage(space.error)} />
  const s = space.data
  const p = s.policy
  const durations = [30, 45, 60, 90, 120, 180, 240, 360, 480].filter((m) => m >= p.minDurationMinutes && m <= p.maxDurationMinutes)
  const canManage = can(P.WorkspaceAdmin) || (can(P.WorkspaceHost) && user?.id === s.hostId)

  return (
    <div className="mx-auto max-w-6xl">
      <Link to="/spaces" className="text-sm text-slate-500 hover:text-slate-900">← All spaces</Link>
      <div className="mt-3 grid gap-6 lg:grid-cols-[1fr_380px]">
        <div className="min-w-0 space-y-6">
          <Card className="overflow-hidden">
            <SpaceImage category={s.category} imageUrl={s.imageUrl} name={s.name} className="h-48 w-full sm:h-56" />
            <div className="p-5">
              <div className="flex flex-wrap items-start justify-between gap-3">
                <div>
                  <h1 className="text-2xl font-semibold tracking-tight text-slate-900">{s.name}</h1>
                  <p className="mt-1 text-sm text-slate-500">{s.locationName} · {s.address}</p>
                </div>
                <div className="flex items-center gap-2">
                  {!s.isActive && <Badge tone="red">Inactive</Badge>}
                  <Badge tone="blue">{s.category}</Badge>
                  {canManage && <Link to={`/host/spaces/${s.id}/edit`} className="text-sm font-medium text-brand-700 hover:underline">Edit</Link>}
                </div>
              </div>
              {s.description && <p className="mt-4 text-sm text-slate-600">{s.description}</p>}
              <dl className="mt-5 grid grid-cols-2 gap-4 text-sm sm:grid-cols-4">
                <div><dt className="text-slate-500">Capacity</dt><dd className="font-medium text-slate-900">{s.capacity} people</dd></div>
                <div><dt className="text-slate-500">Price</dt><dd className="font-medium text-slate-900">{money(s.hourlyRateMinor, s.currency)}/h</dd></div>
                <div><dt className="text-slate-500">Buffer</dt><dd className="font-medium text-slate-900">{p.bufferMinutes} min</dd></div>
                <div><dt className="text-slate-500">Free cancel</dt><dd className="font-medium text-slate-900">{p.freeCancellationHours}h before</dd></div>
              </dl>
              {s.amenities && (
                <div className="mt-5 flex flex-wrap gap-2">
                  {s.amenities.split(',').map((a) => <span key={a} className="rounded-full bg-slate-100 px-3 py-1 text-xs text-slate-700">{a.trim()}</span>)}
                </div>
              )}
            </div>
          </Card>

          <Card className="p-5">
            <div className="flex flex-wrap items-end justify-between gap-3">
              <div>
                <h2 className="font-semibold text-slate-900">Availability</h2>
                <p className="text-xs text-slate-500">Times in {s.cityName} ({s.timeZoneId})</p>
              </div>
              <Input label="Date" type="date" value={date} min={todayIn()} onChange={(e) => setDate(e.target.value)} className="w-44" />
            </div>
            <div className="mt-4">
              {day.isPending && <Loading />}
              {day.isError && <ErrorState message={errorMessage(day.error)} />}
              {day.data && (day.data.openWindows.length === 0
                ? <p className="rounded-lg bg-slate-50 p-4 text-sm text-slate-600">Closed on this day.</p>
                : <DayTimeline day={day.data} />)}
            </div>
          </Card>

          <Card className="p-5">
            <h2 className="font-semibold text-slate-900">Opening hours</h2>
            <dl className="mt-3 grid gap-x-8 gap-y-1 text-sm sm:grid-cols-2">
              {days.map((d) => {
                const rules = s.availabilityRules.filter((r) => r.dayOfWeek === d)
                return (
                  <div key={d} className="flex justify-between border-b border-slate-100 py-1.5">
                    <dt className="text-slate-600">{d}</dt>
                    <dd className="font-medium text-slate-900">{rules.length ? rules.map((r) => `${r.openTime.slice(0, 5)}–${r.closeTime.slice(0, 5)}`).join(', ') : 'Closed'}</dd>
                  </div>
                )
              })}
            </dl>
          </Card>
        </div>

        <Card className="h-fit p-5 lg:sticky lg:top-24">
          <h2 className="font-semibold text-slate-900">Book this space</h2>
          <div className="mt-4 grid grid-cols-2 gap-3">
            <Select label="Duration" value={minutes} onChange={(e) => setMinutes(Number(e.target.value))}>
              {durations.map((m) => <option key={m} value={m}>{fmtDuration(m)}</option>)}
            </Select>
            <Input label="People" type="number" min={1} max={s.capacity} value={attendees} onChange={(e) => setAttendees(Number(e.target.value))} />
          </div>
          <Input label="Purpose (optional)" className="mt-3" maxLength={500} value={purpose} onChange={(e) => setPurpose(e.target.value)} placeholder="e.g. Client pitch" />
          <p className="mt-4 text-sm font-medium text-slate-700">Start time</p>
          <div className="mt-2 grid max-h-64 grid-cols-3 gap-2 overflow-y-auto pr-1">
            {starts.map((t) => (
              <button
                key={t.startUtc}
                disabled={book.isPending || attendees < 1 || attendees > s.capacity || !s.isActive}
                onClick={() => book.book({ resourceId: s.id, ...t, attendees, purpose: purpose || undefined })}
                className="rounded-lg border border-slate-200 px-2 py-2 text-sm font-medium text-slate-700 transition hover:border-brand-600 hover:bg-brand-50 hover:text-brand-700 disabled:opacity-50"
              >
                {time(t.startUtc, s.timeZoneId)}
              </button>
            ))}
          </div>
          {day.data && starts.length === 0 && <p className="mt-2 text-sm text-slate-500">No {fmtDuration(minutes)} slots left on this day.</p>}
          {attendees > s.capacity && <p className="mt-2 text-sm text-red-600">This space fits up to {s.capacity} people.</p>}
          <div className="mt-4 flex items-center justify-between border-t border-slate-100 pt-4">
            <span className="text-sm text-slate-500">Total for {fmtDuration(minutes)}</span>
            <span className="text-lg font-semibold text-slate-900">{money(Math.ceil((s.hourlyRateMinor * minutes) / 60), s.currency)}</span>
          </div>
          <p className="mt-2 text-xs text-slate-500">Your slot is held for 15 minutes while you pay. Free cancellation until {p.freeCancellationHours}h before start.</p>
          {book.isPending && <Button className="mt-3 w-full" loading>Reserving…</Button>}
        </Card>
      </div>
    </div>
  )
}
