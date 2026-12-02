import { useState } from 'react'
import { Link } from 'react-router-dom'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { GoodsReceipt, Paged } from '../../api/types'
import { dateTime, qty } from '../../lib/format'
import { Card, EmptyState, ErrorState, Loading, Modal, PageHeader, Pagination } from '../../components/ui'

export default function Receipts() {
  const [page, setPage] = useState(1)
  const [open, setOpen] = useState<string | null>(null)
  const data = useQuery({
    queryKey: ['goods-receipts', 'all', page],
    queryFn: async () => (await api.get<Paged<GoodsReceipt>>('/goods-receipts', { params: { page } })).data,
    placeholderData: keepPreviousData,
  })
  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="Goods receipt notes" subtitle="Every delivery received against a purchase order, with damaged and missing quantities." />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.items.length === 0 && <EmptyState title="No goods received yet" body="Open an approved purchase order and choose Receive goods." />}
      {data.data && data.data.items.length > 0 && (
        <Card className="overflow-x-auto">
          <table className="w-full min-w-[760px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">GRN</th><th className="px-4 py-3">Purchase order</th><th className="px-4 py-3">Warehouse</th><th className="px-4 py-3 text-right">Accepted</th><th className="px-4 py-3 text-right">Damaged</th><th className="px-4 py-3 text-right">Missing</th><th className="px-4 py-3">Received</th></tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((g) => (
                <tr key={g.id} className="hover:bg-slate-50/60">
                  <td className="px-4 py-2.5"><button onClick={() => setOpen(g.id)} className="font-mono font-medium text-brand-700 hover:underline">{g.number}</button>{g.supplierDeliveryNote && <p className="text-xs text-slate-500">DN {g.supplierDeliveryNote}</p>}</td>
                  <td className="px-4 py-2.5"><Link to={`/inbound/purchase-orders/${g.purchaseOrderId}`} className="font-mono text-slate-800 hover:underline">{g.purchaseOrderNumber}</Link><p className="text-xs text-slate-500">{g.supplierName}</p></td>
                  <td className="px-4 py-2.5 font-mono text-slate-700">{g.warehouseCode}</td>
                  <td className="px-4 py-2.5 text-right tabular-nums text-emerald-700">{qty(g.totalAccepted)}</td>
                  <td className={`px-4 py-2.5 text-right tabular-nums ${g.totalDamaged ? 'text-red-600' : 'text-slate-400'}`}>{g.totalDamaged ? qty(g.totalDamaged) : '—'}</td>
                  <td className={`px-4 py-2.5 text-right tabular-nums ${g.totalMissing ? 'text-amber-700' : 'text-slate-400'}`}>{g.totalMissing ? qty(g.totalMissing) : '—'}</td>
                  <td className="px-4 py-2.5 text-xs text-slate-600">{dateTime(g.receivedUtc)}<p>{g.receivedBy}</p></td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
      <Modal open={!!open} onClose={() => setOpen(null)} title="Goods receipt">{open && <Detail id={open} />}</Modal>
    </div>
  )
}

function Detail({ id }: { id: string }) {
  const g = useQuery({ queryKey: ['goods-receipts', id], queryFn: async () => (await api.get<GoodsReceipt>(`/goods-receipts/${id}`)).data })
  if (g.isPending) return <Loading />
  if (g.isError) return <ErrorState message={errorMessage(g.error)} />
  const d = g.data
  return (
    <div className="space-y-3 text-sm">
      <p><span className="font-mono font-medium">{d.number}</span> · {d.purchaseOrderNumber} · {d.supplierName} · {d.warehouseCode}</p>
      <p className="text-slate-600">{d.receivedBy} · {dateTime(d.receivedUtc)}{d.supplierDeliveryNote && ` · DN ${d.supplierDeliveryNote}`}</p>
      <ul className="divide-y divide-slate-100 rounded-lg border border-slate-200">
        {d.lines?.map((l) => (
          <li key={l.id} className="px-3 py-2">
            <p className="text-slate-900">{l.productName} <span className="font-mono text-xs text-slate-500">{l.sku} → {l.locationCode}{l.batchNo && ` · ${l.batchNo}`}</span></p>
            <p className="text-xs text-slate-600">shipped {qty(l.quantityShipped)} · accepted <strong className="text-emerald-700">{qty(l.quantityAccepted)}</strong>
              {l.quantityDamaged > 0 && <span className="text-red-600"> · damaged {qty(l.quantityDamaged)}</span>}
              {l.quantityMissing > 0 && <span className="text-amber-700"> · missing {qty(l.quantityMissing)}</span>}</p>
          </li>
        ))}
      </ul>
    </div>
  )
}
