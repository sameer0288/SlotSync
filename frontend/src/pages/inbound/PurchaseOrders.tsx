import { Link, useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Plus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import type { Paged, PurchaseOrder } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { dateTime, rupees } from '../../lib/format'
import { PoBadge } from '../../components/inbound'
import { Card, EmptyState, ErrorState, Input, Loading, PageHeader, Pagination, Tabs } from '../../components/ui'

type Tab = '' | 'Draft' | 'PendingApproval' | 'open' | 'Received'

export default function PurchaseOrders() {
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const q = { status: (params.get('status') ?? '') as Tab, search: params.get('search') ?? '', supplierId: params.get('supplierId') ?? '', page: Number(params.get('page') ?? 1) }
  const update = (patch: Partial<Record<keyof typeof q, string>>) => {
    const next = new URLSearchParams(params)
    Object.entries({ ...patch, page: patch.page ?? '1' }).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    setParams(next)
  }
  const data = useQuery({
    queryKey: ['purchase-orders', q],
    queryFn: async () => (await api.get<Paged<PurchaseOrder>>('/purchase-orders', {
      params: { status: q.status || undefined, search: q.search || undefined, supplierId: q.supplierId || undefined, page: q.page },
    })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-7xl">
      <PageHeader title="Purchase orders" subtitle="Draft → approval → supplier ships → goods receipt."
        actions={can(P.PurchaseCreate) && <Link to="/inbound/purchase-orders/new" className="inline-flex items-center gap-2 rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white hover:bg-brand-700"><Plus className="size-4" /> New purchase order</Link>} />
      <div className="mb-4 flex flex-wrap items-end justify-between gap-3">
        <Tabs value={q.status} onChange={(v) => update({ status: v })}
          options={[{ value: '', label: 'All' }, { value: 'Draft', label: 'Drafts' }, { value: 'PendingApproval', label: 'Awaiting approval' }, { value: 'open', label: 'Open (to receive)' }, { value: 'Received', label: 'Received' }]} />
        <Input label="Search" placeholder="PO number or supplier" defaultValue={q.search} className="w-64"
          onKeyDown={(e) => e.key === 'Enter' && update({ search: e.currentTarget.value })}
          onBlur={(e) => e.target.value !== q.search && update({ search: e.target.value })} />
      </div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.items.length === 0 && <EmptyState title="No purchase orders here" />}
      {data.data && data.data.items.length > 0 && (
        <Card className="overflow-x-auto">
          <table className={`w-full min-w-[820px] text-sm ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">PO</th><th className="px-4 py-3">Supplier</th><th className="px-4 py-3">Warehouse</th><th className="px-4 py-3">Expected</th><th className="px-4 py-3 text-right">Total</th><th className="px-4 py-3">Status</th></tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((po) => (
                <tr key={po.id} className="hover:bg-slate-50/60">
                  <td className="px-4 py-2.5"><Link to={`/inbound/purchase-orders/${po.id}`} className="font-mono font-medium text-brand-700 hover:underline">{po.number}</Link><p className="text-xs text-slate-500">{dateTime(po.createdUtc)} · {po.createdBy}</p></td>
                  <td className="px-4 py-2.5 text-slate-800">{po.supplierName}<p className="text-xs text-slate-500">{po.lineCount} line{po.lineCount === 1 ? '' : 's'}</p></td>
                  <td className="px-4 py-2.5 font-mono text-slate-700">{po.warehouseCode}</td>
                  <td className="px-4 py-2.5 text-slate-600">{new Date(po.expectedDate).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}</td>
                  <td className="px-4 py-2.5 text-right tabular-nums font-medium text-slate-900">{rupees(po.total)}</td>
                  <td className="px-4 py-2.5"><PoBadge status={po.status} /></td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={q.page} totalPages={data.data.totalPages} onChange={(p) => update({ page: String(p) })} />}
    </div>
  )
}
