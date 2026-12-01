import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import { useCategories, useCities } from '../api/hooks'
import type { Paged, ResourceListItem } from '../api/types'
import { EmptyState, ErrorState, Input, Loading, PageHeader, Pagination, Select } from '../components/ui'
import { SpaceCard } from './Home'

export default function Spaces() {
  const [params, setParams] = useSearchParams()
  const cities = useCities()
  const categories = useCategories()
  const q = {
    cityId: params.get('cityId') ?? '',
    categoryId: params.get('categoryId') ?? '',
    minCapacity: params.get('minCapacity') ?? '',
    search: params.get('search') ?? '',
    sort: params.get('sort') ?? '',
    page: Number(params.get('page') ?? 1),
  }
  const update = (patch: Partial<Record<keyof typeof q, string>>) => {
    const next = new URLSearchParams(params)
    Object.entries({ ...patch, page: patch.page ?? '1' }).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    setParams(next)
  }

  // Server-side filtering + pagination: the API returns one page (12 rows) plus the total count.
  const data = useQuery({
    queryKey: ['resources', q],
    queryFn: async () => (await api.get<Paged<ResourceListItem>>('/resources', {
      params: { ...Object.fromEntries(Object.entries(q).filter(([, v]) => v !== '')), pageSize: 12 },
    })).data,
    placeholderData: keepPreviousData, // keep old page visible while the next loads (no flicker)
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="All spaces" subtitle={data.data ? `${data.data.totalCount} spaces` : undefined} />
      <div className="mb-6 grid grid-cols-2 gap-3 lg:grid-cols-5">
        <Input label="Search" placeholder="Name or building" className="col-span-2 lg:col-span-1" defaultValue={q.search}
          onKeyDown={(e) => e.key === 'Enter' && update({ search: e.currentTarget.value })}
          onBlur={(e) => e.target.value !== q.search && update({ search: e.target.value })} />
        <Select label="City" value={q.cityId} onChange={(e) => update({ cityId: e.target.value })}>
          <option value="">All</option>
          {cities.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </Select>
        <Select label="Type" value={q.categoryId} onChange={(e) => update({ categoryId: e.target.value })}>
          <option value="">All</option>
          {categories.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </Select>
        <Select label="Capacity" value={q.minCapacity} onChange={(e) => update({ minCapacity: e.target.value })}>
          <option value="">Any</option>
          {[2, 4, 6, 10, 20, 50].map((n) => <option key={n} value={n}>{n}+ people</option>)}
        </Select>
        <Select label="Sort" value={q.sort} onChange={(e) => update({ sort: e.target.value })}>
          <option value="">City & name</option>
          <option value="price">Price: low to high</option>
          <option value="price_desc">Price: high to low</option>
          <option value="capacity">Largest first</option>
        </Select>
      </div>

      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && <EmptyState title="No spaces match these filters" />}
      <div className={`grid gap-4 sm:grid-cols-2 lg:grid-cols-3 ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
        {data.data?.items.map((r) => <SpaceCard key={r.id} r={r} />)}
      </div>
      {data.data && <Pagination page={data.data.page} totalPages={data.data.totalPages} onChange={(p) => update({ page: String(p) })} />}
    </div>
  )
}
