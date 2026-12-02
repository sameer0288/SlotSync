import { useState } from 'react'
import { Link } from 'react-router-dom'
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { Paged, Shipment } from '../../api/types'
import { ShipmentRow } from '../../components/ShipmentRow'
import { EmptyState, ErrorState, Loading, PageHeader, Pagination, Tabs } from '../../components/ui'

export default function InboundShipments() {
  const qc = useQueryClient()
  const [status, setStatus] = useState<'open' | 'Delivered' | ''>('open')
  const [page, setPage] = useState(1)
  const data = useQuery({
    queryKey: ['shipments', 'inbound', status, page],
    queryFn: async () => (await api.get<Paged<Shipment>>('/shipments', { params: { direction: 'Inbound', status: status || undefined, page } })).data,
    placeholderData: keepPreviousData,
  })
  const late = data.data?.items.filter((s) => s.isLate).length ?? 0
  return (
    <div className="mx-auto max-w-5xl">
      <PageHeader title="Inbound shipments" subtitle={`Supplier deliveries on their way to our warehouses${late ? ` · ${late} late on this page` : ''}.`} />
      <div className="mb-4">
        <Tabs value={status} onChange={(v) => { setStatus(v); setPage(1) }} options={[{ value: 'open', label: 'On the way' }, { value: 'Delivered', label: 'Arrived' }, { value: '', label: 'All' }]} />
      </div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.items.length === 0 && <EmptyState title="No shipments" body="Record a shipment from an approved purchase order when the supplier dispatches." />}
      <div className="space-y-3">
        {data.data?.items.map((s) => (
          <div key={s.id}>
            <p className="mb-1 text-xs text-slate-500">
              <Link to={`/inbound/purchase-orders/${s.purchaseOrderId}`} className="font-mono font-medium text-brand-700 hover:underline">{s.orderNumber}</Link> · {s.counterparty} → {s.warehouseCode}
            </p>
            <ul><ShipmentRow s={s} onChanged={() => qc.invalidateQueries({ queryKey: ['shipments'] })} /></ul>
          </div>
        ))}
      </div>
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
    </div>
  )
}
