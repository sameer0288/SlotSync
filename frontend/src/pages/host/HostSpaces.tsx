import { useState } from 'react'
import { Link } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { Paged, ResourceListItem } from '../../api/types'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, EmptyState, ErrorState, Loading, PageHeader, Pagination } from '../../components/ui'
import { money } from '../../lib/format'

export default function HostSpaces() {
  const [page, setPage] = useState(1)
  const qc = useQueryClient()
  const toast = useToast()
  const data = useQuery({
    queryKey: ['resources', 'mine', page],
    queryFn: async () => (await api.get<Paged<ResourceListItem>>('/resources/mine', { params: { page, pageSize: 20 } })).data,
    placeholderData: keepPreviousData,
  })
  const deactivate = useMutation({
    mutationFn: (id: number) => api.delete(`/resources/${id}`),
    onSuccess: () => { toast('Space deactivated. Existing bookings are kept.'); qc.invalidateQueries({ queryKey: ['resources'] }) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader
        title="My spaces"
        subtitle="Rooms, desks and venues you list on SlotSync."
        actions={<Link to="/host/spaces/new"><Button>Add a space</Button></Link>}
      />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && (
        <EmptyState title="No spaces yet" body="Add a building first, then list rooms and desks in it."
          action={<Link to="/host/locations" className="text-sm font-medium text-brand-700 hover:underline">Add a building</Link>} />
      )}
      {data.data && data.data.items.length > 0 && (
        <Card className="overflow-hidden">
          {/* Table on desktop, stacked rows on phones */}
          <table className="w-full text-sm">
            <thead className="hidden bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500 sm:table-header-group">
              <tr><th className="px-4 py-3">Space</th><th className="px-4 py-3">Building</th><th className="px-4 py-3">Capacity</th><th className="px-4 py-3">Rate</th><th className="px-4 py-3">Status</th><th className="px-4 py-3" /></tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((r) => (
                <tr key={r.id} className="flex flex-col gap-1 p-4 sm:table-row sm:p-0">
                  <td className="sm:px-4 sm:py-3"><Link to={`/spaces/${r.id}`} className="font-medium text-slate-900 hover:text-brand-700">{r.name}</Link><span className="block text-xs text-slate-500">{r.category}</span></td>
                  <td className="text-slate-600 sm:px-4 sm:py-3">{r.locationName}, {r.cityName}</td>
                  <td className="text-slate-600 sm:px-4 sm:py-3">{r.capacity} ppl</td>
                  <td className="text-slate-600 sm:px-4 sm:py-3">{money(r.hourlyRateMinor, r.currency)}/h</td>
                  <td className="sm:px-4 sm:py-3"><Badge tone={r.isActive ? 'green' : 'slate'}>{r.isActive ? 'Active' : 'Inactive'}</Badge></td>
                  <td className="flex gap-2 pt-2 sm:table-cell sm:px-4 sm:py-3 sm:text-right">
                    <Link to={`/host/spaces/${r.id}/edit`} className="rounded-lg px-3 py-1.5 font-medium text-brand-700 hover:bg-brand-50">Edit</Link>
                    {r.isActive && (
                      <button className="rounded-lg px-3 py-1.5 font-medium text-red-600 hover:bg-red-50" disabled={deactivate.isPending}
                        onClick={() => confirm(`Deactivate ${r.name}? It will no longer accept bookings.`) && deactivate.mutate(r.id)}>
                        Deactivate
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
    </div>
  )
}
