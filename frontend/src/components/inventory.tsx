import { useEffect, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Search } from 'lucide-react'
import { api } from '../api/client'
import type { Balance, MovementType, Paged, Product } from '../api/types'
import { qty } from '../lib/format'
import { Badge } from './ui'

// Debounced value: wait until the user stops typing before hitting the API.
// eslint-disable-next-line react-refresh/only-export-components
export function useDebounced<T>(value: T, ms = 300) {
  const [v, setV] = useState(value)
  useEffect(() => {
    const t = setTimeout(() => setV(value), ms)
    return () => clearTimeout(t)
  }, [value, ms])
  return v
}

const tone: Record<MovementType, 'green' | 'red' | 'blue' | 'amber' | 'slate'> = {
  Receipt: 'green', TransferIn: 'green', MoveIn: 'blue', AdjustmentIn: 'green', Release: 'slate',
  Issue: 'red', TransferOut: 'amber', MoveOut: 'blue', AdjustmentOut: 'red', Reserve: 'slate', Damage: 'red', CountCorrection: 'amber',
}
const label: Record<MovementType, string> = {
  Receipt: 'Receipt', Issue: 'Issue', AdjustmentIn: 'Adjustment +', AdjustmentOut: 'Adjustment −', TransferOut: 'Transfer out', TransferIn: 'Transfer in',
  MoveOut: 'Move out', MoveIn: 'Move in', Reserve: 'Reserve', Release: 'Release', Damage: 'Damaged', CountCorrection: 'Count',
}
export function MovementBadge({ type }: { type: MovementType }) {
  return <Badge tone={tone[type]}>{label[type]}</Badge>
}

export function Delta({ value }: { value: number }) {
  if (value === 0) return <span className="text-slate-400">—</span>
  return <span className={`tabular-nums font-medium ${value > 0 ? 'text-emerald-700' : 'text-red-600'}`}>{value > 0 ? '+' : '−'}{qty(Math.abs(value))}</span>
}

// Type to search active products; click one to select it.
export function ProductSearch({ onSelect, label: text = 'Product' }: { onSelect: (p: Product) => void; label?: string }) {
  const [term, setTerm] = useState('')
  const q = useDebounced(term)
  const results = useQuery({
    queryKey: ['products', 'pick', q],
    queryFn: async () => (await api.get<Paged<Product>>('/products', { params: { search: q, pageSize: 8 } })).data.items,
    enabled: q.trim().length >= 2,
  })
  return (
    <div className="text-sm">
      <span className="font-medium text-slate-700">{text}</span>
      <div className="relative mt-1">
        <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-slate-400" aria-hidden />
        <input value={term} onChange={(e) => setTerm(e.target.value)} placeholder="Name, SKU or barcode" aria-label={text}
          className="w-full rounded-lg border border-slate-300 py-2 pl-9 pr-3 outline-none focus:border-brand-600 focus:ring-2 focus:ring-brand-100" />
      </div>
      {results.data && results.data.length > 0 && (
        <ul className="mt-1 max-h-48 overflow-y-auto rounded-lg border border-slate-200 bg-white shadow-sm">
          {results.data.map((p) => (
            <li key={p.id}>
              <button type="button" onClick={() => { onSelect(p); setTerm('') }} className="flex w-full justify-between gap-3 px-3 py-2 text-left hover:bg-brand-50">
                <span className="truncate">{p.name}</span><span className="shrink-0 font-mono text-xs text-slate-500">{p.sku}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {results.data?.length === 0 && <p className="mt-1 text-xs text-slate-500">No products found.</p>}
    </div>
  )
}

// Pick an existing stock line (product + bin + batch) in a warehouse; shows what is available to take.
export function BalancePicker({ warehouseId, onPick, exclude = [] }: { warehouseId: number; onPick: (b: Balance) => void; exclude?: number[] }) {
  const [term, setTerm] = useState('')
  const q = useDebounced(term)
  const results = useQuery({
    queryKey: ['inventory', 'pick', warehouseId, q],
    queryFn: async () => (await api.get<Paged<Balance>>('/inventory', { params: { warehouseId, search: q || undefined, pageSize: 10 } })).data.items,
    enabled: warehouseId > 0 && q.trim().length >= 2,
  })
  const rows = results.data?.filter((b) => !exclude.includes(b.id))
  return (
    <div className="text-sm">
      <span className="font-medium text-slate-700">Add stock line</span>
      <input value={term} onChange={(e) => setTerm(e.target.value)} placeholder="Search product, SKU or batch in this warehouse" aria-label="Search stock"
        className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 outline-none focus:border-brand-600 focus:ring-2 focus:ring-brand-100" />
      {rows && rows.length > 0 && (
        <ul className="mt-1 max-h-52 overflow-y-auto rounded-lg border border-slate-200 bg-white shadow-sm">
          {rows.map((b) => (
            <li key={b.id}>
              <button type="button" onClick={() => { onPick(b); setTerm('') }} className="grid w-full grid-cols-[1fr_auto] gap-x-3 px-3 py-2 text-left hover:bg-brand-50">
                <span className="truncate">{b.productName} <span className="font-mono text-xs text-slate-500">{b.sku}</span></span>
                <span className="text-xs tabular-nums text-slate-600">{qty(b.available)} avail.</span>
                <span className="font-mono text-xs text-slate-500">{b.locationCode}{b.batchNo && ` · ${b.batchNo}`}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {rows?.length === 0 && <p className="mt-1 text-xs text-slate-500">No stock matches in this warehouse.</p>}
    </div>
  )
}
