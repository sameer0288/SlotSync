import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import type { CityStats, DayCount, HourCount, Overview, ResourceUtilization } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { P } from '../lib/permissions'
import { BarChart, HourHeatStrip, Meter } from '../components/charts'
import { Card, ErrorState, Loading, PageHeader, StatCard, Tabs } from '../components/ui'
import { compactMoney, money } from '../lib/format'

type RangeKey = '7' | '30' | '90'

export default function Analytics() {
  const { can } = useAuth()
  const [days, setDays] = useState<RangeKey>('30')
  // Tomorrow 00:00 UTC, fixed for the page's lifetime so query keys stay stable.
  const [to] = useState(() => {
    const d = new Date()
    d.setUTCHours(0, 0, 0, 0)
    d.setUTCDate(d.getUTCDate() + 1)
    return d
  })
  const params = { fromUtc: new Date(to.getTime() - Number(days) * 86_400_000).toISOString(), toUtc: to.toISOString() }
  const get = <T,>(path: string) => ({ queryKey: ['analytics', path, days], queryFn: async () => (await api.get<T>(`/analytics/${path}`, { params })).data })

  const overview = useQuery(get<Overview>('overview'))
  const byDay = useQuery(get<DayCount[]>('bookings'))
  const hours = useQuery(get<HourCount[]>('peak-hours'))
  const util = useQuery(get<ResourceUtilization[]>('resource-utilization'))
  const cities = useQuery(get<CityStats[]>('cities'))
  const o = overview.data
  const peak = hours.data?.reduce((a, b) => (b.bookings > a.bookings ? b : a))

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <PageHeader
        title="Analytics"
        subtitle={can(P.WorkspaceAdmin) ? 'Whole platform' : 'Your buildings'}
        actions={<Tabs value={days} onChange={setDays} options={[{ value: '7', label: '7 days' }, { value: '30', label: '30 days' }, { value: '90', label: '90 days' }]} />}
      />
      {overview.isError && <ErrorState message={errorMessage(overview.error)} onRetry={() => overview.refetch()} />}

      <div className="grid grid-cols-2 gap-4 lg:grid-cols-4">
        <StatCard label="Revenue" value={o ? compactMoney(o.revenueMinor) : '—'} sub={o ? money(o.revenueMinor) : undefined} />
        <StatCard label="Bookings" value={o ? o.totalBookings.toLocaleString('en-IN') : '—'} sub={o ? `${o.activeMembers} unique members` : undefined} />
        <StatCard label="Utilization" value={o ? `${o.utilizationPercent}%` : '—'} sub={o ? `${o.bookedHours.toLocaleString('en-IN')} h booked · ${o.activeResources} spaces` : undefined} />
        <StatCard label="Cancellation rate" value={o ? `${o.cancellationRate}%` : '—'} sub={o ? `${o.cancelled.toLocaleString('en-IN')} cancelled` : undefined} />
      </div>

      <div className="grid gap-6 lg:grid-cols-3">
        <Card className="p-5 lg:col-span-2">
          <h2 className="font-semibold text-slate-900">Bookings per day</h2>
          <div className="mt-4">
            {byDay.isPending ? <Loading /> : byDay.data && (
              <BarChart
                data={byDay.data.map((d) => ({ label: new Date(d.date).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' }), value: d.bookings, secondary: d.cancelled }))}
                format={(n) => `${n} bookings`}
              />
            )}
          </div>
        </Card>
        <Card className="p-5">
          <h2 className="font-semibold text-slate-900">Peak hours</h2>
          {peak && <p className="text-sm text-slate-500">Busiest start time: {peak.hour}:00</p>}
          <div className="mt-4">{hours.isPending ? <Loading /> : hours.data && <HourHeatStrip hours={hours.data} />}</div>
        </Card>
      </div>

      <div className="grid gap-6 lg:grid-cols-5">
        <Card className="overflow-hidden lg:col-span-3">
          <h2 className="p-5 pb-3 font-semibold text-slate-900">Most-used spaces</h2>
          {util.isPending ? <Loading /> : (
            <div className="overflow-x-auto">
              <table className="w-full min-w-[480px] text-sm">
                <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
                  <tr><th className="px-5 py-2">Space</th><th className="px-3 py-2 text-right">Bookings</th><th className="px-3 py-2 text-right">Revenue</th><th className="w-40 px-5 py-2">Utilization</th></tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {util.data?.slice(0, 10).map((r) => (
                    <tr key={r.resourceId}>
                      <td className="px-5 py-2.5"><p className="font-medium text-slate-900">{r.name}</p><p className="text-xs text-slate-500">{r.locationName}, {r.cityName}</p></td>
                      <td className="px-3 py-2.5 text-right tabular-nums">{r.bookings}</td>
                      <td className="px-3 py-2.5 text-right tabular-nums">{compactMoney(r.revenueMinor)}</td>
                      <td className="px-5 py-2.5"><Meter value={r.utilizationPercent} /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </Card>
        <Card className="p-5 lg:col-span-2">
          <h2 className="font-semibold text-slate-900">By city</h2>
          {cities.isPending ? <Loading /> : (
            <ul className="mt-4 space-y-4">
              {cities.data?.map((c) => (
                <li key={c.cityName}>
                  <div className="flex justify-between text-sm"><span className="font-medium text-slate-800">{c.cityName}</span><span className="text-slate-500">{compactMoney(c.revenueMinor)} · {c.bookings} bookings</span></div>
                  <div className="mt-1.5"><Meter value={c.utilizationPercent} /></div>
                </li>
              ))}
            </ul>
          )}
        </Card>
      </div>
    </div>
  )
}
