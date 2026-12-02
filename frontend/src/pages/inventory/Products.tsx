import { useState, type FormEvent } from 'react'
import { useSearchParams } from 'react-router-dom'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Barcode, Plus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useProductCategories } from '../../api/hooks'
import type { Paged, Product, SaveProduct, UnitOfMeasure } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { rupees } from '../../lib/format'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Pagination, Select } from '../../components/ui'

const units: UnitOfMeasure[] = ['Piece', 'Kilogram', 'Gram', 'Litre', 'Millilitre', 'Box', 'Pack', 'Dozen', 'Metre']
const gstSlabs = [0, 5, 12, 18, 28]

export default function Products() {
  const { can } = useAuth()
  const [params, setParams] = useSearchParams()
  const categories = useProductCategories()
  const [editing, setEditing] = useState<Product | 'new' | null>(null)
  const q = {
    search: params.get('search') ?? '',
    categoryId: params.get('categoryId') ?? '',
    status: params.get('status') ?? 'active',
    sort: params.get('sort') ?? '',
    page: Number(params.get('page') ?? 1),
  }
  const update = (patch: Partial<Record<keyof typeof q, string>>) => {
    const next = new URLSearchParams(params)
    Object.entries({ ...patch, page: patch.page ?? '1' }).forEach(([k, v]) => (v ? next.set(k, v) : next.delete(k)))
    setParams(next)
  }

  const data = useQuery({
    queryKey: ['products', q],
    queryFn: async () => (await api.get<Paged<Product>>('/products', {
      params: {
        search: q.search || undefined, categoryId: q.categoryId || undefined, sort: q.sort || undefined, page: q.page, pageSize: 20,
        isActive: q.status === 'all' ? undefined : q.status === 'active',
      },
    })).data,
    placeholderData: keepPreviousData,
  })

  return (
    <div className="mx-auto max-w-7xl">
      <PageHeader
        title="Products"
        subtitle={data.data ? `${data.data.totalCount.toLocaleString('en-IN')} products` : 'Master data for everything you stock'}
        actions={can(P.ProductsManage) && <Button onClick={() => setEditing('new')}><Plus className="size-4" /> Add product</Button>}
      />

      <Card className="mb-4 grid gap-3 p-4 sm:grid-cols-2 lg:grid-cols-4">
        <Input label="Search" placeholder="Name, SKU or scan a barcode" defaultValue={q.search}
          onKeyDown={(e) => e.key === 'Enter' && update({ search: e.currentTarget.value })}
          onBlur={(e) => e.target.value !== q.search && update({ search: e.target.value })} />
        <Select label="Category" value={q.categoryId} onChange={(e) => update({ categoryId: e.target.value })}>
          <option value="">All categories</option>
          {categories.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </Select>
        <Select label="Status" value={q.status} onChange={(e) => update({ status: e.target.value })}>
          <option value="active">Active</option>
          <option value="inactive">Discontinued</option>
          <option value="all">All</option>
        </Select>
        <Select label="Sort" value={q.sort} onChange={(e) => update({ sort: e.target.value })}>
          <option value="">SKU</option>
          <option value="name">Name</option>
          <option value="price">Price: low to high</option>
          <option value="price_desc">Price: high to low</option>
          <option value="updated">Recently updated</option>
        </Select>
      </Card>

      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} onRetry={() => data.refetch()} />}
      {data.data?.items.length === 0 && <EmptyState title="No products match" body="Try another search or category." />}
      {data.data && data.data.items.length > 0 && (
        <Card className="overflow-x-auto">
          <table className={`w-full min-w-[860px] text-sm ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr>
                <th className="px-4 py-3">Product</th><th className="px-4 py-3">Category</th><th className="px-4 py-3">Unit</th>
                <th className="px-4 py-3 text-right">Cost</th><th className="px-4 py-3 text-right">Price</th><th className="px-4 py-3 text-right">GST</th>
                <th className="px-4 py-3 text-right">Reorder at</th><th className="px-4 py-3">Status</th><th className="px-4 py-3" />
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.items.map((p) => (
                <tr key={p.id} className="hover:bg-slate-50/60">
                  <td className="px-4 py-2.5">
                    <p className="font-medium text-slate-900">{p.name}</p>
                    <p className="flex items-center gap-1.5 font-mono text-xs text-slate-500">
                      {p.sku}{p.barcode && <><Barcode className="size-3" aria-label="Barcode" />{p.barcode}</>}
                    </p>
                  </td>
                  <td className="px-4 py-2.5 text-slate-600">{p.categoryName}</td>
                  <td className="px-4 py-2.5 text-slate-600">{p.unit}</td>
                  <td className="px-4 py-2.5 text-right tabular-nums text-slate-600">{rupees(p.purchasePrice)}</td>
                  <td className="px-4 py-2.5 text-right tabular-nums font-medium text-slate-900">{rupees(p.sellingPrice)}</td>
                  <td className="px-4 py-2.5 text-right tabular-nums text-slate-600">{p.taxRatePercent}%</td>
                  <td className="px-4 py-2.5 text-right tabular-nums text-slate-600">{p.reorderLevel}</td>
                  <td className="px-4 py-2.5">
                    <div className="flex gap-1">
                      <Badge tone={p.isActive ? 'green' : 'slate'}>{p.isActive ? 'Active' : 'Discontinued'}</Badge>
                      {p.tracksExpiry && <Badge tone="amber">Expiry</Badge>}
                    </div>
                  </td>
                  <td className="px-4 py-2.5 text-right">
                    {can(P.ProductsManage) && <Button variant="ghost" className="px-2.5 py-1.5" onClick={() => setEditing(p)}>Edit</Button>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={q.page} totalPages={data.data.totalPages} onChange={(p) => update({ page: String(p) })} />}

      <Modal open={!!editing} onClose={() => setEditing(null)} title={editing === 'new' ? 'Add product' : 'Edit product'}>
        {editing && categories.data && (
          <ProductForm product={editing === 'new' ? null : editing} defaultCategoryId={categories.data[0]?.id ?? 0} onDone={() => setEditing(null)} />
        )}
      </Modal>
    </div>
  )
}

function ProductForm({ product, defaultCategoryId, onDone }: { product: Product | null; defaultCategoryId: number; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const categories = useProductCategories()
  const [f, setF] = useState<SaveProduct>(() => product
    ? { ...product, version: product.version }
    : { sku: '', barcode: null, name: '', description: null, categoryId: defaultCategoryId, unit: 'Piece', purchasePrice: 0, sellingPrice: 0,
        taxRatePercent: 18, reorderLevel: 0, tracksExpiry: false, imageUrl: null, isActive: true })
  const set = <K extends keyof SaveProduct>(k: K, v: SaveProduct[K]) => setF({ ...f, [k]: v })
  const margin = f.sellingPrice > 0 ? ((f.sellingPrice - f.purchasePrice) / f.sellingPrice) * 100 : 0

  const save = useMutation({
    mutationFn: async () => {
      const body = { ...f, sku: f.sku.trim().toUpperCase(), barcode: f.barcode?.trim() || null, description: f.description || null, imageUrl: f.imageUrl || null }
      return product ? api.put(`/products/${product.id}`, body) : api.post('/products', body)
    },
    onSuccess: () => {
      toast(product ? 'Product updated' : 'Product added')
      qc.invalidateQueries({ queryKey: ['products'] })
      qc.invalidateQueries({ queryKey: ['product-categories'] })
      onDone()
    },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="max-h-[70vh] space-y-3 overflow-y-auto pr-1">
      <div className="grid gap-3 sm:grid-cols-2">
        <Input label="SKU" required pattern="[A-Za-z0-9][A-Za-z0-9\-]{2,39}" title="3-40 letters, digits or dashes" value={f.sku} onChange={(e) => set('sku', e.target.value.toUpperCase())} />
        <Input label="Barcode (optional)" inputMode="numeric" pattern="[0-9]{8,14}" title="8-14 digits" value={f.barcode ?? ''} onChange={(e) => set('barcode', e.target.value)} />
      </div>
      <Input label="Name" required minLength={2} maxLength={160} value={f.name} onChange={(e) => set('name', e.target.value)} />
      <div className="grid gap-3 sm:grid-cols-2">
        <Select label="Category" value={f.categoryId} onChange={(e) => set('categoryId', Number(e.target.value))}>
          {categories.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
        </Select>
        <Select label="Unit" value={f.unit} onChange={(e) => set('unit', e.target.value as UnitOfMeasure)}>
          {units.map((u) => <option key={u}>{u}</option>)}
        </Select>
        <Input label="Purchase price (₹)" type="number" min={0} step="0.01" required value={f.purchasePrice} onChange={(e) => set('purchasePrice', Number(e.target.value))} />
        <Input label="Selling price (₹)" type="number" min={0} step="0.01" required value={f.sellingPrice} onChange={(e) => set('sellingPrice', Number(e.target.value))}
          hint={f.sellingPrice > 0 ? `Margin ${margin.toFixed(1)}%` : undefined} />
        <Select label="GST" value={f.taxRatePercent} onChange={(e) => set('taxRatePercent', Number(e.target.value))}>
          {gstSlabs.map((g) => <option key={g} value={g}>{g}%</option>)}
        </Select>
        <Input label="Reorder level" type="number" min={0} step="0.001" value={f.reorderLevel} onChange={(e) => set('reorderLevel', Number(e.target.value))} hint="Low-stock alert below this quantity" />
      </div>
      <Input label="Image URL (optional)" type="url" value={f.imageUrl ?? ''} onChange={(e) => set('imageUrl', e.target.value)} />
      <label className="block text-sm">
        <span className="font-medium text-slate-700">Description</span>
        <textarea rows={2} maxLength={2000} value={f.description ?? ''} onChange={(e) => set('description', e.target.value)}
          className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm outline-none focus:border-brand-600 focus:ring-2 focus:ring-brand-100" />
      </label>
      <div className="flex flex-wrap gap-5">
        <label className="flex items-center gap-2 text-sm text-slate-700">
          <input type="checkbox" className="size-4 accent-brand-600" checked={f.tracksExpiry} onChange={(e) => set('tracksExpiry', e.target.checked)} /> Track batch & expiry
        </label>
        <label className="flex items-center gap-2 text-sm text-slate-700">
          <input type="checkbox" className="size-4 accent-brand-600" checked={f.isActive} onChange={(e) => set('isActive', e.target.checked)} /> Active
        </label>
      </div>
      <div className="flex justify-end gap-2 pt-2">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending}>{product ? 'Save changes' : 'Add product'}</Button>
      </div>
    </form>
  )
}
