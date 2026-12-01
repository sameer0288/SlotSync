import { Link } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api } from '../api/client'
import { useCategories, useCities } from '../api/hooks'
import type { Paged, ResourceListItem } from '../api/types'
import { SearchForm } from '../components/SearchForm'
import { Card, SpaceImage } from '../components/ui'
import { money } from '../lib/format'

export default function Home() {
  const cities = useCities()
  const categories = useCategories()
  const featured = useQuery({
    queryKey: ['resources', 'featured'],
    queryFn: async () => (await api.get<Paged<ResourceListItem>>('/resources', { params: { pageSize: 6, sort: 'capacity' } })).data,
  })

  return (
    <div className="mx-auto max-w-6xl space-y-10">
      <section className="overflow-hidden rounded-2xl bg-gradient-to-br from-brand-700 via-brand-600 to-indigo-700 px-5 py-10 text-white sm:px-10 sm:py-14">
        <p className="text-sm font-medium text-brand-100">Flexible workspace, by the hour</p>
        <h1 className="mt-2 max-w-2xl text-3xl font-semibold tracking-tight sm:text-4xl">
          Book a meeting room, desk or event space in minutes.
        </h1>
        <p className="mt-3 max-w-xl text-brand-100">
          Live availability across {cities.data?.length ?? '…'} cities. Pay per hour, get instant confirmation, cancel free up to 24h before.
        </p>
        <Card className="mt-8 p-4 text-slate-800 sm:p-5">
          <SearchForm />
        </Card>
      </section>

      <section>
        <h2 className="text-lg font-semibold text-slate-900">Cities</h2>
        <div className="mt-4 grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
          {cities.data?.map((c) => (
            <Link key={c.id} to={`/spaces?cityId=${c.id}`} className="rounded-xl border border-slate-200 bg-white p-4 transition hover:border-brand-600 hover:shadow-sm">
              <p className="font-medium text-slate-900">{c.name}</p>
              <p className="mt-1 text-xs text-slate-500">{c.locationCount} buildings · {c.spaceCount} spaces</p>
            </Link>
          ))}
        </div>
      </section>

      <section>
        <div className="flex items-end justify-between">
          <h2 className="text-lg font-semibold text-slate-900">Popular spaces</h2>
          <Link to="/spaces" className="text-sm font-medium text-brand-700 hover:underline">View all</Link>
        </div>
        <div className="mt-4 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {featured.data?.items.map((r) => <SpaceCard key={r.id} r={r} />)}
        </div>
      </section>

      <section className="grid gap-4 sm:grid-cols-3">
        {[
          ['No double bookings', 'Every reservation is checked against live bookings and buffers on the server, even when two people click at once.'],
          ['Pay only for the hours you use', 'Transparent hourly pricing. Free cancellation window shown on every space.'],
          ['Synced to your calendar', 'Confirmed bookings are pushed to your calendar automatically.'],
        ].map(([t, b]) => (
          <Card key={t} className="p-5">
            <p className="font-medium text-slate-900">{t}</p>
            <p className="mt-1 text-sm text-slate-500">{b}</p>
          </Card>
        ))}
      </section>

      {categories.data && (
        <section className="flex flex-wrap gap-2">
          {categories.data.map((c) => (
            <Link key={c.id} to={`/spaces?categoryId=${c.id}`} className="rounded-full border border-slate-300 bg-white px-3 py-1.5 text-sm text-slate-700 hover:border-brand-600 hover:text-brand-700">
              {c.name}
            </Link>
          ))}
        </section>
      )}
    </div>
  )
}

export function SpaceCard({ r }: { r: ResourceListItem }) {
  return (
    <Link to={`/spaces/${r.id}`} className="group overflow-hidden rounded-xl border border-slate-200 bg-white transition hover:shadow-md">
      <SpaceImage category={r.category} imageUrl={r.imageUrl} name={r.name} className="h-32 w-full" />
      <div className="p-4">
        <div className="flex items-start justify-between gap-2">
          <div className="min-w-0">
            <p className="truncate font-medium text-slate-900 group-hover:text-brand-700">{r.name}</p>
            <p className="truncate text-sm text-slate-500">{r.locationName}, {r.cityName}</p>
          </div>
          <p className="shrink-0 text-sm font-semibold text-slate-900">{money(r.hourlyRateMinor, r.currency)}<span className="font-normal text-slate-500">/h</span></p>
        </div>
        <p className="mt-2 text-xs text-slate-500">Up to {r.capacity} {r.capacity === 1 ? 'person' : 'people'} · {r.category}</p>
      </div>
    </Link>
  )
}
