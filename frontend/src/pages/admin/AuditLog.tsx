import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { AuditLog as Entry, Paged } from '../../api/types'
import { Card, ErrorState, Loading, PageHeader, Pagination } from '../../components/ui'
import { dateTime } from '../../lib/format'

export default function AuditLog() {
  const [page, setPage] = useState(1)
  const data = useQuery({
    queryKey: ['audit', page],
    queryFn: async () => (await api.get<Paged<Entry>>('/audit-logs', { params: { page, pageSize: 30 } })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="Audit log" subtitle="Security-relevant actions: logins, bookings, payments, changes to spaces and users." />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data && (
        <Card className="overflow-x-auto">
          <table className="w-full min-w-[640px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">When</th><th className="px-4 py-3">Who</th><th className="px-4 py-3">Action</th><th className="px-4 py-3">Target</th></tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((a) => (
                <tr key={a.id}>
                  <td className="whitespace-nowrap px-4 py-2.5 text-slate-600">{dateTime(a.createdAtUtc)}</td>
                  <td className="px-4 py-2.5 text-slate-800">{a.userName ?? 'System'}</td>
                  <td className="px-4 py-2.5"><code className="rounded bg-slate-100 px-1.5 py-0.5 text-xs text-slate-800">{a.action}</code>{a.details && <span className="ml-2 text-xs text-slate-500">{a.details}</span>}</td>
                  <td className="px-4 py-2.5 text-xs text-slate-500">{a.entityType} · {a.entityId.slice(0, 8)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data.data.items.length === 0 && <p className="p-6 text-center text-sm text-slate-500">No activity recorded yet.</p>}
        </Card>
      )}
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
    </div>
  )
}
