import { useSearchParams, Link } from 'react-router-dom'
import { useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import { useBookSlot } from '../api/hooks'
import type { ResourceSlots } from '../api/types'
import { SearchForm } from '../components/SearchForm'
import { defaultSearch, type SearchValues } from '../lib/search'
import { Card, EmptyState, ErrorState, Loading, PageHeader, SpaceImage } from '../components/ui'
import { duration, money, time } from '../lib/format'

export default function Search() {
  const [params] = useSearchParams()
  const v: SearchValues = { ...defaultSearch(), ...Object.fromEntries(params) }
  const book = useBookSlot()

  const body = {
    date: v.date,
    durationMinutes: Number(v.duration),
    attendees: Number(v.attendees),
    cityId: v.cityId ? Number(v.cityId) : null,
    categoryId: v.categoryId ? Number(v.categoryId) : null,
    earliestStart: v.from || null,
    latestEnd: v.to || null,
  }
  const results = useQuery({
    queryKey: ['availability', 'search', body],
    queryFn: async () => (await api.post<ResourceSlots[]>('/availability/search', body)).data,
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="Find a slot" subtitle="Live availability, including each space's cleaning/setup buffer." />
      <div className="grid gap-6 lg:grid-cols-[300px_1fr]">
        <Card className="h-fit p-4 lg:sticky lg:top-24">
          {/* key: re-mount the form when the URL changes so its fields match the results */}
          <SearchForm key={params.toString()} initial={v} compact />
        </Card>

        <div className="min-w-0 space-y-4">
          {results.isPending && <Loading label="Checking availability…" />}
          {results.isError && <ErrorState message={errorMessage(results.error)} onRetry={() => results.refetch()} />}
          {results.data?.length === 0 && (
            <EmptyState title="No free slots match" body="Try another date, a shorter duration, fewer people, or all cities." />
          )}
          {results.data && results.data.length > 0 && (
            <p className="text-sm text-slate-500">{results.data.length} spaces available · {duration(body.durationMinutes)} on {v.date}</p>
          )}
          {results.data?.map((r) => (
            <Card key={r.resourceId} className="overflow-hidden sm:flex">
              <SpaceImage category={r.category} imageUrl={r.imageUrl} name={r.name} className="h-28 w-full shrink-0 sm:h-auto sm:w-44" />
              <div className="min-w-0 flex-1 p-4">
                <div className="flex flex-wrap items-start justify-between gap-2">
                  <div>
                    <Link to={`/spaces/${r.resourceId}`} className="font-medium text-slate-900 hover:text-brand-700">{r.name}</Link>
                    <p className="text-sm text-slate-500">{r.locationName}, {r.cityName} · {r.category} · up to {r.capacity}</p>
                  </div>
                  <div className="text-right">
                    <p className="font-semibold text-slate-900">{money(r.priceForDurationMinor, r.currency)}</p>
                    <p className="text-xs text-slate-500">{money(r.hourlyRateMinor, r.currency)}/h</p>
                  </div>
                </div>
                <div className="mt-3 flex flex-wrap gap-2">
                  {r.slots.map((s) => (
                    <button
                      key={s.startUtc}
                      disabled={book.isPending}
                      onClick={() => book.book({ resourceId: r.resourceId, startUtc: s.startUtc, endUtc: s.endUtc, attendees: body.attendees })}
                      className="rounded-lg border border-brand-600/30 bg-brand-50 px-3 py-1.5 text-sm font-medium text-brand-700 transition hover:bg-brand-600 hover:text-white disabled:opacity-50"
                      aria-label={`Book ${r.name} ${time(s.startUtc, r.timeZoneId)} to ${time(s.endUtc, r.timeZoneId)}`}
                    >
                      {time(s.startUtc, r.timeZoneId)}
                    </button>
                  ))}
                </div>
              </div>
            </Card>
          ))}
        </div>
      </div>
    </div>
  )
}
