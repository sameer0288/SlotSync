import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import { useWarehouses } from '../../api/hooks'
import type { MovementType, Movement, Paged } from '../../api/types'
import { dateTime, qty, rupees } from '../../lib/format'
import { Delta, MovementBadge } from '../../components/inventory'
import { Card, EmptyState, ErrorState, Input, Loading, PageHeader, Pagination, Select } from '../../components/ui'

const types: MovementType[] = ['Receipt', 'Issue', 'TransferOut', 'TransferIn', 'MoveOut', 'MoveIn', 'AdjustmentIn', 'AdjustmentOut', 'Damage', 'CountCorrection', 'Reserve', 'Release']

export default function Movements() {
  const [params, setParams] = useSearchParams()
  const warehouses = useWarehouses()
  const q = {
    warehouseId: params.get('warehouseId') ?? '', productId: params.get('productId') ?? '', type: params.get('type') ?? '',
    search: params.get('search') ?? '', from: params.get('from') ?? '', to: params.get('to') ?? '', page: Number(params.get('page') ?? 1),
  }
  const update = (patch: Partial<Record<keyof typeof q, string>>) => {
    const next = new URLSearchParams(params)
    Object.entries({ ...patch, page: patch.page ?? '1' }).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    setParams(next)
  }
  const data = useQuery({
    queryKey: ['inventory', 'movements', q],
    queryFn: async () => (await api.get<Paged<Movement>>('/inventory/movements', {
      params: {
        warehouseId: q.warehouseId || undefined, productId: q.productId || undefined, type: q.type || undefined, search: q.search || undefined,
        fromUtc: q.from ? new Date(`${q.from}T00:00:00`).toISOString() : undefined,
        toUtc: q.to ? new Date(new Date(`${q.to}T00:00:00`).getTime() + 86_400_000).toISOString() : undefined,
        page: q.page, pageSize: 30,
      },
    })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-7xl">
      <PageHeader title="Stock movements" subtitle="The append-only ledger: every receipt, issue, transfer, adjustment and count. Rows are never edited or deleted." />
      <Card className="mb-4 grid gap-3 p-4 sm:grid-cols-2 lg:grid-cols-5">
        <Select label="Warehouse" value={q.warehouseId} onChange={(e) => update({ warehouseId: e.target.value })}>
          <option value="">All my warehouses</option>
          {warehouses.data?.map((w) => <option key={w.id} value={w.id}>{w.code}</option>)}
        </Select>
        <Select label="Type" value={q.type} onChange={(e) => update({ type: e.target.value })}>
          <option value="">All types</option>
          {types.map((t) => <option key={t}>{t}</option>)}
        </Select>
        <Input label="Search" placeholder="SKU, name or document no." defaultValue={q.search}
          onKeyDown={(e) => e.key === 'Enter' && update({ search: e.currentTarget.value, productId: '' })}
          onBlur={(e) => e.target.value !== q.search && update({ search: e.target.value })} />
        <Input label="From" type="date" value={q.from} onChange={(e) => update({ from: e.target.value })} />
        <Input label="To" type="date" value={q.to} onChange={(e) => update({ to: e.target.value })} />
      </Card>
      {q.productId && <p className="mb-3 text-sm text-slate-600">Filtered to one product. <button className="font-medium text-brand-700 hover:underline" onClick={() => update({ productId: '' })}>Clear</button></p>}

      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && <EmptyState title="No movements match these filters" />}
      {data.data && data.data.items.length > 0 && (
        <Card className="overflow-x-auto">
          <table className={`w-full min-w-[1000px] text-sm ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr>
                <th className="px-4 py-3">When</th><th className="px-4 py-3">Type</th><th className="px-4 py-3">Product</th><th className="px-4 py-3">Location</th>
                <th className="px-4 py-3 text-right">Change</th><th className="px-4 py-3 text-right">On hand after</th>
                <th className="px-4 py-3">Document</th><th className="px-4 py-3">By</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((m) => (
                <tr key={m.id}>
                  <td className="whitespace-nowrap px-4 py-2.5 text-slate-600">{dateTime(m.createdUtc)}</td>
                  <td className="px-4 py-2.5"><MovementBadge type={m.type} /></td>
                  <td className="px-4 py-2.5"><p className="text-slate-900">{m.productName}</p><p className="font-mono text-xs text-slate-500">{m.sku}{m.batchNo && ` · ${m.batchNo}`}</p></td>
                  <td className="px-4 py-2.5 font-mono text-xs text-slate-700">{m.warehouseCode} · {m.locationCode}</td>
                  <td className="px-4 py-2.5 text-right">
                    <Delta value={m.onHandDelta} />
                    {m.damagedDelta !== 0 && <p className="text-xs text-red-600">damaged +{qty(m.damagedDelta)}</p>}
                    {m.reservedDelta !== 0 && <p className="text-xs text-slate-500">reserved {m.reservedDelta > 0 ? '+' : ''}{qty(m.reservedDelta)}</p>}
                  </td>
                  <td className="px-4 py-2.5 text-right tabular-nums text-slate-900">{qty(m.onHandAfter)}</td>
                  <td className="px-4 py-2.5 text-xs">
                    <p className="font-mono text-slate-700">{m.reference ?? m.sourceType}</p>
                    {(m.note || m.unitCost !== null) && <p className="text-slate-500">{m.note}{m.unitCost !== null && ` · ${rupees(m.unitCost)}/unit`}</p>}
                  </td>
                  <td className="px-4 py-2.5 text-xs text-slate-600">{m.userName ?? 'System'}</td>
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
