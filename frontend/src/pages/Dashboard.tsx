import { useState } from 'react'
import { Link } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import type { Booking, Paged } from '../api/types'
import { useAuth } from '../auth/AuthContext'
import { BookingCard } from '../components/BookingCard'
import { SearchForm } from '../components/SearchForm'
import { Card, EmptyState, ErrorState, Loading, StatCard } from '../components/ui'
import { duration, money, range } from '../lib/format'

export default function Dashboard() {
  const { user } = useAuth()
  const upcoming = useQuery({
    queryKey: ['bookings', 'my', 'upcoming', 'dash'],
    queryFn: async () => (await api.get<Paged<Booking>>('/bookings/my', { params: { scope: 'upcoming', pageSize: 5 } })).data,
  })
  const history = useQuery({
    queryKey: ['bookings', 'my', 'past', 'dash'],
    queryFn: async () => (await api.get<Paged<Booking>>('/bookings/my', { params: { scope: 'past', pageSize: 50 } })).data,
  })

  const done = history.data?.items.filter((b) => b.status === 'Completed') ?? []
  const spent = done.reduce((s, b) => s + b.amountMinor, 0)
  const minutes = done.reduce((s, b) => s + b.durationMinutes, 0)
  const [hour] = useState(() => Number(new Intl.DateTimeFormat('en-GB', { hour: 'numeric', hourCycle: 'h23', timeZone: 'Asia/Kolkata' }).format(new Date())))
  const greeting = hour < 12 ? 'Good morning' : hour < 17 ? 'Good afternoon' : 'Good evening'

  return (
    <div className="mx-auto max-w-6xl space-y-6">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight text-slate-900">{greeting}, {user?.fullName.split(' ')[0]}</h1>
        <p className="text-sm text-slate-500">Here's your workspace at a glance.</p>
      </div>

      <div className="grid grid-cols-2 gap-4 lg:grid-cols-4">
        <StatCard label="Upcoming" value={upcoming.data?.totalCount ?? '—'} sub="confirmed or awaiting payment" />
        <StatCard label="Completed" value={history.data ? done.length : '—'} sub="in your recent history" />
        <StatCard label="Hours booked" value={history.data ? duration(minutes) : '—'} sub="recent completed bookings" />
        <StatCard label="Spent" value={history.data ? money(spent) : '—'} sub="recent completed bookings" />
      </div>

      <div className="grid gap-6 lg:grid-cols-3">
        <section className="space-y-3 lg:col-span-2">
          <div className="flex items-center justify-between">
            <h2 className="font-semibold text-slate-900">Upcoming bookings</h2>
            <Link to="/bookings" className="text-sm font-medium text-brand-700 hover:underline">View all</Link>
          </div>
          {upcoming.isPending && <Loading />}
          {upcoming.isError && <ErrorState message={errorMessage(upcoming.error)} />}
          {upcoming.data?.items.length === 0 && <EmptyState title="Nothing booked yet" body="Use quick booking to find a room for your next meeting." />}
          {upcoming.data?.items.map((b) => <BookingCard key={b.id} b={b} />)}
        </section>

        <aside className="space-y-6">
          <Card className="p-5">
            <h2 className="font-semibold text-slate-900">Quick booking</h2>
            <div className="mt-4"><SearchForm compact /></div>
          </Card>
          <Card className="p-5">
            <h2 className="font-semibold text-slate-900">Recent activity</h2>
            <ul className="mt-3 space-y-3">
              {history.data?.items.slice(0, 5).map((b) => (
                <li key={b.id} className="text-sm">
                  <p className="font-medium text-slate-800">{b.resourceName} <span className="font-normal text-slate-500">· {b.status.toLowerCase()}</span></p>
                  <p className="text-xs text-slate-500">{range(b.startUtc, b.endUtc, b.timeZoneId)}</p>
                </li>
              ))}
              {history.data?.items.length === 0 && <li className="text-sm text-slate-500">No activity yet.</li>}
            </ul>
          </Card>
        </aside>
      </div>
    </div>
  )
}
