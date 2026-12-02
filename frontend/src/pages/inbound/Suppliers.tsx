import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Plus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import type { Supplier } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { useToast } from '../../components/Toast'
import { useDebounced } from '../../components/inventory'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader } from '../../components/ui'

export default function Suppliers() {
  const { can } = useAuth()
  const [search, setSearch] = useState('')
  const q = useDebounced(search)
  const [editing, setEditing] = useState<Supplier | 'new' | null>(null)
  const data = useQuery({
    queryKey: ['suppliers', q],
    queryFn: async () => (await api.get<Supplier[]>('/suppliers', { params: { includeInactive: true, search: q || undefined } })).data,
  })
  const manage = can(P.SuppliersManage)

  return (
    <div className="mx-auto max-w-7xl">
      <PageHeader title="Suppliers" subtitle={data.data ? `${data.data.length} suppliers` : undefined}
        actions={manage && <Button onClick={() => setEditing('new')}><Plus className="size-4" /> Add supplier</Button>} />
      <div className="mb-4 max-w-sm"><Input label="Search" placeholder="Name, code or GSTIN" value={search} onChange={(e) => setSearch(e.target.value)} /></div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.length === 0 && <EmptyState title="No suppliers found" />}
      {data.data && data.data.length > 0 && (
        <Card className="overflow-x-auto">
          <table className="w-full min-w-[820px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">Supplier</th><th className="px-4 py-3">Contact</th><th className="px-4 py-3">GSTIN</th><th className="px-4 py-3">Terms</th><th className="px-4 py-3">Open POs</th><th className="px-4 py-3">Status</th><th className="px-4 py-3" /></tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {data.data.map((s) => (
                <tr key={s.id}>
                  <td className="px-4 py-2.5"><p className="font-medium text-slate-900">{s.name}</p><p className="font-mono text-xs text-slate-500">{s.code}{s.city && ` · ${s.city}`}</p></td>
                  <td className="px-4 py-2.5 text-xs text-slate-600"><p>{s.contactName}</p><p>{s.email}</p><p>{s.phone}</p></td>
                  <td className="px-4 py-2.5 font-mono text-xs text-slate-700">{s.taxId ?? '—'}</td>
                  <td className="px-4 py-2.5 text-slate-600">{s.paymentTermsDays} days</td>
                  <td className="px-4 py-2.5">{s.openOrders > 0 ? <Link to={`/inbound/purchase-orders?supplierId=${s.id}&status=open`} className="font-medium text-brand-700 hover:underline">{s.openOrders}</Link> : <span className="text-slate-400">0</span>}</td>
                  <td className="px-4 py-2.5"><Badge tone={s.isActive ? 'green' : 'slate'}>{s.isActive ? 'Active' : 'Inactive'}</Badge></td>
                  <td className="px-4 py-2.5 text-right">{manage && <Button variant="ghost" className="px-2.5 py-1.5" onClick={() => setEditing(s)}>Edit</Button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      )}
      <Modal open={!!editing} onClose={() => setEditing(null)} title={editing === 'new' ? 'Add supplier' : 'Edit supplier'}>
        {editing && <SupplierForm supplier={editing === 'new' ? null : editing} onDone={() => setEditing(null)} />}
      </Modal>
    </div>
  )
}

function SupplierForm({ supplier, onDone }: { supplier: Supplier | null; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [f, setF] = useState({
    code: supplier?.code ?? '', name: supplier?.name ?? '', contactName: supplier?.contactName ?? '', email: supplier?.email ?? '', phone: supplier?.phone ?? '',
    taxId: supplier?.taxId ?? '', address: supplier?.address ?? '', city: supplier?.city ?? '', paymentTermsDays: supplier?.paymentTermsDays ?? 30, isActive: supplier?.isActive ?? true,
  })
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value })
  const save = useMutation({
    mutationFn: () => {
      const body = { ...f, contactName: f.contactName || null, email: f.email || null, phone: f.phone || null, taxId: f.taxId || null, city: f.city || null }
      return supplier ? api.put(`/suppliers/${supplier.id}`, body) : api.post('/suppliers', body)
    },
    onSuccess: () => { toast('Supplier saved'); qc.invalidateQueries({ queryKey: ['suppliers'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="max-h-[70vh] space-y-3 overflow-y-auto pr-1">
      <div className="grid gap-3 sm:grid-cols-[140px_1fr]">
        <Input label="Code" required pattern="[A-Z0-9\-]{2,20}" placeholder="SUP-0026" value={f.code} onChange={(e) => setF({ ...f, code: e.target.value.toUpperCase() })} />
        <Input label="Name" required minLength={2} value={f.name} onChange={set('name')} />
      </div>
      <div className="grid gap-3 sm:grid-cols-3">
        <Input label="Contact" value={f.contactName} onChange={set('contactName')} />
        <Input label="Email" type="email" value={f.email} onChange={set('email')} />
        <Input label="Phone" value={f.phone} onChange={set('phone')} />
      </div>
      <div className="grid gap-3 sm:grid-cols-2">
        <Input label="GSTIN" placeholder="29ABCDE1234F1Z5" pattern="[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]" title="15-character GSTIN"
          value={f.taxId} onChange={(e) => setF({ ...f, taxId: e.target.value.toUpperCase() })} />
        <Input label="Payment terms (days)" type="number" min={0} max={365} value={f.paymentTermsDays} onChange={(e) => setF({ ...f, paymentTermsDays: Number(e.target.value) })} />
      </div>
      <Input label="Address" required value={f.address} onChange={set('address')} />
      <Input label="City" value={f.city} onChange={set('city')} />
      <label className="flex items-center gap-2 text-sm text-slate-700">
        <input type="checkbox" className="size-4 accent-brand-600" checked={f.isActive} onChange={(e) => setF({ ...f, isActive: e.target.checked })} /> Active
      </label>
      <div className="flex justify-end gap-2 pt-1">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending}>Save</Button>
      </div>
    </form>
  )
}
