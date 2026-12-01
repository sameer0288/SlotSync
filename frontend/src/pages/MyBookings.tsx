import { useState } from 'react'
import { Link } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../api/client'
import type { Booking, Paged } from '../api/types'
import { BookingCard } from '../components/BookingCard'
import { EmptyState, ErrorState, Loading, PageHeader, Pagination, Tabs } from '../components/ui'

type Scope = 'upcoming' | 'past'

export default function MyBookings() {
  const [scope, setScope] = useState<Scope>('upcoming')
  const [page, setPage] = useState(1)
  const data = useQuery({
    queryKey: ['bookings', 'my', scope, page],
    queryFn: async () => (await api.get<Paged<Booking>>('/bookings/my', { params: { scope, page, pageSize: 10 } })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-4xl">
      <PageHeader
        title="My bookings"
        actions={<Tabs value={scope} onChange={(v) => { setScope(v); setPage(1) }} options={[{ value: 'upcoming', label: 'Upcoming' }, { value: 'past', label: 'History' }]} />}
      />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && (
        <EmptyState
          title={scope === 'upcoming' ? 'No upcoming bookings' : 'No past bookings yet'}
          body="Find a room or desk and it will show up here."
          action={<Link to="/search" className="text-sm font-medium text-brand-700 hover:underline">Find a slot</Link>}
        />
      )}
      <div className={`space-y-3 ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
        {data.data?.items.map((b) => <BookingCard key={b.id} b={b} />)}
      </div>
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
    </div>
  )
}
