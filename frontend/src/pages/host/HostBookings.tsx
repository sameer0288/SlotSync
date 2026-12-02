import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { Booking, BookingStatus, Paged } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { BookingCard } from '../../components/BookingCard'
import { EmptyState, ErrorState, Loading, PageHeader, Pagination, Select } from '../../components/ui'

export default function HostBookings() {
  const { can } = useAuth()
  const [status, setStatus] = useState<BookingStatus | ''>('Confirmed')
  const [page, setPage] = useState(1)
  const data = useQuery({
    queryKey: ['bookings', 'host', status, page],
    queryFn: async () => (await api.get<Paged<Booking>>('/bookings', {
      params: { status: status || undefined, fromUtc: status === 'Confirmed' ? new Date().toISOString() : undefined, page, pageSize: 15 },
    })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-5xl">
      <PageHeader
        title="Reservations"
        subtitle={can(P.WorkspaceAdmin) ? 'All bookings on the platform.' : 'Bookings at your buildings.'}
        actions={
          <Select label="Status" value={status} onChange={(e) => { setStatus(e.target.value as BookingStatus | ''); setPage(1) }} className="w-44">
            <option value="Confirmed">Upcoming confirmed</option>
            <option value="Pending">Awaiting payment</option>
            <option value="Completed">Completed</option>
            <option value="Cancelled">Cancelled</option>
            <option value="">All</option>
          </Select>
        }
      />
      {data.data && <p className="mb-3 text-sm text-slate-500">{data.data.totalCount.toLocaleString('en-IN')} bookings</p>}
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && <EmptyState title="No bookings with this status" />}
      <div className={`space-y-3 ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
        {data.data?.items.map((b) => <BookingCard key={b.id} b={b} showUser />)}
      </div>
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
    </div>
  )
}
