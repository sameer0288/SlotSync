import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import { useCities } from '../api/hooks'
import type { BusyBlock, Paged, ResourceDetail, ResourceListItem } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { Card, EmptyState, ErrorState, Loading, PageHeader, Select, Tabs } from '../components/ui'
import { time, todayIn, zonedToUtc } from '../lib/format'

const START = 7
const END = 22
const HOUR_PX = 44
const dayNames = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday']

function addDays(day: string, n: number) {
  const d = new Date(`${day}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + n)
  return d.toISOString().slice(0, 10)
}
const weekday = (day: string) => new Date(`${day}T00:00:00Z`).getUTCDay()

export default function CalendarPage() {
  const [params, setParams] = useSearchParams()
  const { user } = useAuth()
  const cities = useCities()
  const cityId = params.get('cityId') ?? '1'
  const [view, setView] = useState<'week' | 'day'>(() => (window.innerWidth < 768 ? 'day' : 'week'))
  const [anchor, setAnchor] = useState(todayIn())

  const spaces = useQuery({
    queryKey: ['resources', 'calendar', cityId],
    queryFn: async () => (await api.get<Paged<ResourceListItem>>('/resources', { params: { cityId, pageSize: 100 } })).data.items,
  })
  const resourceId = Number(params.get('resourceId') ?? spaces.data?.[0]?.id ?? 0)
  const space = useQuery({
    queryKey: ['resource', resourceId],
    queryFn: async () => (await api.get<ResourceDetail>(`/resources/${resourceId}`)).data,
    enabled: resourceId > 0,
  })
  const tz = space.data?.timeZoneId ?? 'Asia/Kolkata'

  // Week view starts on Monday.
  const first = view === 'week' ? addDays(anchor, -((weekday(anchor) + 6) % 7)) : anchor
  const days = Array.from({ length: view === 'week' ? 7 : 1 }, (_, i) => addDays(first, i))
  const fromUtc = zonedToUtc(days[0], '00:00', tz)
  const toUtc = zonedToUtc(addDays(days.at(-1)!, 1), '00:00', tz)

  const schedule = useQuery({
    queryKey: ['schedule', resourceId, fromUtc, toUtc],
    queryFn: async () => (await api.get<BusyBlock[]>(`/resources/${resourceId}/schedule`, { params: { fromUtc, toUtc } })).data,
    enabled: resourceId > 0,
  })

  const set = (k: string, v: string) => {
    const next = new URLSearchParams(params)
    next.set(k, v)
    if (k === 'cityId') next.delete('resourceId')
    setParams(next)
  }
  const step = view === 'week' ? 7 : 1
  const buffer = (space.data?.policy.bufferMinutes ?? 0) * 60_000

  // Vertical position (px) of an instant inside a given local day column.
  const y = (iso: string, day: string) => {
    const mins = (new Date(iso).getTime() - new Date(zonedToUtc(day, '00:00', tz)).getTime()) / 60_000
    return Math.max(0, Math.min((END - START) * HOUR_PX, ((mins - START * 60) / 60) * HOUR_PX))
  }

  return (
    <div className="mx-auto max-w-7xl">
      <PageHeader title="Calendar" subtitle="See when a space is booked. Free time is white; open a day to book." />

      <Card className="mb-4 grid gap-3 p-4 sm:grid-cols-2 lg:grid-cols-[200px_1fr_auto_auto] lg:items-end">
        <Select label="City" value={cityId} onChange={(e) => set('cityId', e.target.value)}>
          {cities.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </Select>
        <Select label="Space" value={resourceId || ''} onChange={(e) => set('resourceId', e.target.value)}>
          {spaces.data?.map((r) => <option key={r.id} value={r.id}>{r.name} — {r.locationName}</option>)}
        </Select>
        <div className="flex items-center gap-1">
          <button className="rounded-lg border border-slate-300 px-3 py-2 text-sm hover:bg-slate-50" onClick={() => setAnchor(addDays(anchor, -step))} aria-label="Previous">←</button>
          <button className="rounded-lg border border-slate-300 px-3 py-2 text-sm hover:bg-slate-50" onClick={() => setAnchor(todayIn())}>Today</button>
          <button className="rounded-lg border border-slate-300 px-3 py-2 text-sm hover:bg-slate-50" onClick={() => setAnchor(addDays(anchor, step))} aria-label="Next">→</button>
        </div>
        <Tabs value={view} onChange={setView} options={[{ value: 'day', label: 'Day' }, { value: 'week', label: 'Week' }]} />
      </Card>

      {spaces.data?.length === 0 && <EmptyState title="No spaces in this city yet" />}
      {schedule.isError && <ErrorState message={errorMessage(schedule.error)} />}
      {(schedule.isPending || space.isPending) && resourceId > 0 && <Loading />}

      {schedule.data && space.data && (
        <Card className="overflow-x-auto">
          <div className="min-w-[640px]" style={view === 'day' ? { minWidth: 0 } : undefined}>
            <div className="grid border-b border-slate-200" style={{ gridTemplateColumns: `56px repeat(${days.length}, minmax(0,1fr))` }}>
              <div />
              {days.map((d) => (
                <Link key={d} to={`/spaces/${resourceId}?date=${d}`} className={`border-l border-slate-200 px-2 py-2 text-center text-sm hover:bg-brand-50 ${d === todayIn(tz) ? 'font-semibold text-brand-700' : 'text-slate-700'}`}>
                  {new Intl.DateTimeFormat('en-IN', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${d}T00:00:00Z`))}
                </Link>
              ))}
            </div>
            <div className="grid" style={{ gridTemplateColumns: `56px repeat(${days.length}, minmax(0,1fr))` }}>
              <div>
                {Array.from({ length: END - START }, (_, i) => (
                  <div key={i} className="pr-2 text-right text-[11px] text-slate-400" style={{ height: HOUR_PX }}>{START + i}:00</div>
                ))}
              </div>
              {days.map((d) => {
                const rules = space.data.availabilityRules.filter((r) => r.dayOfWeek === dayNames[weekday(d)])
                const blocks = schedule.data.filter((b) => new Date(b.startUtc) < new Date(zonedToUtc(addDays(d, 1), '00:00', tz)) && new Date(b.endUtc) > new Date(zonedToUtc(d, '00:00', tz)))
                return (
                  <div key={d} className="relative border-l border-slate-200 bg-slate-100" style={{ height: (END - START) * HOUR_PX }}>
                    {rules.map((r) => {
                      const top = y(zonedToUtc(d, r.openTime.slice(0, 5), tz), d)
                      const bottom = r.closeTime.startsWith('23:59') ? (END - START) * HOUR_PX : y(zonedToUtc(d, r.closeTime.slice(0, 5), tz), d)
                      return <div key={r.openTime} className="absolute inset-x-0 bg-white" style={{ top, height: bottom - top }} />
                    })}
                    {Array.from({ length: END - START }, (_, i) => <div key={i} className="absolute inset-x-0 border-t border-slate-100" style={{ top: i * HOUR_PX }} />)}
                    {blocks.map((b) => {
                      const top = y(b.startUtc, d)
                      const height = y(b.endUtc, d) - top
                      const mine = !!b.bookingId && !!user
                      const bTop = y(new Date(new Date(b.startUtc).getTime() - buffer).toISOString(), d)
                      const bBottom = y(new Date(new Date(b.endUtc).getTime() + buffer).toISOString(), d)
                      return (
                        <div key={b.startUtc}>
                          {buffer > 0 && <div className="absolute inset-x-0 bg-[repeating-linear-gradient(45deg,#fee2e2_0_4px,transparent_4px_8px)]" style={{ top: bTop, height: bBottom - bTop }} aria-hidden />}
                          <div
                            className={`absolute inset-x-1 overflow-hidden rounded-md px-1.5 py-0.5 text-[11px] leading-tight shadow-sm ${b.status === 'Pending' ? 'border border-dashed border-amber-500 bg-amber-100 text-amber-900' : mine ? 'bg-brand-600 text-white' : 'bg-red-500/85 text-white'}`}
                            style={{ top, height: Math.max(height, 14) }}
                            title={`${time(b.startUtc, tz)}–${time(b.endUtc, tz)} ${b.bookedBy ?? 'Booked'}${b.purpose ? ` · ${b.purpose}` : ''}`}
                          >
                            <span className="font-medium">{time(b.startUtc, tz)}</span> {b.bookedBy ?? (b.status === 'Pending' ? 'On hold' : 'Booked')}
                          </div>
                        </div>
                      )
                    })}
                  </div>
                )
              })}
            </div>
          </div>
        </Card>
      )}
      <div className="mt-3 flex flex-wrap gap-4 text-xs text-slate-600">
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-red-500/85" /> Booked</span>
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-brand-600" /> Visible to you (yours, or you manage it)</span>
        <span className="flex items-center gap-1.5"><span className="size-3 rounded border border-dashed border-amber-500 bg-amber-100" /> Held, awaiting payment</span>
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-[repeating-linear-gradient(45deg,#fee2e2_0_3px,#fff_3px_6px)]" /> Buffer (no bookings)</span>
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-slate-100 ring-1 ring-slate-200" /> Closed</span>
      </div>
    </div>
  )
}
