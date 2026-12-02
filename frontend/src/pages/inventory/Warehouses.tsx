import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { MapPin, Plus, Warehouse as WarehouseIcon } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useCities, useWarehouses } from '../../api/hooks'
import type { Warehouse } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Select } from '../../components/ui'

export default function Warehouses() {
  const { can } = useAuth()
  const manage = can(P.WarehouseManage)
  const data = useWarehouses(manage)
  const [editing, setEditing] = useState<Warehouse | 'new' | null>(null)

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader
        title="Warehouses"
        subtitle={can(P.WarehouseAll) ? 'All distribution centres.' : 'Warehouses assigned to you.'}
        actions={manage && <Button onClick={() => setEditing('new')}><Plus className="size-4" /> Add warehouse</Button>}
      />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.length === 0 && (
        <EmptyState title="No warehouses" body={can(P.WarehouseAll) ? 'Add your first distribution centre.' : 'Ask an administrator to assign you to a warehouse.'} />
      )}
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {data.data?.map((w) => (
          <Card key={w.id} className="flex flex-col p-5">
            <div className="flex items-start justify-between gap-2">
              <div className="flex items-center gap-3">
                <span className="grid size-10 place-items-center rounded-lg bg-brand-50 text-brand-700"><WarehouseIcon className="size-5" aria-hidden /></span>
                <div>
                  <Link to={`/warehouses/${w.id}`} className="font-medium text-slate-900 hover:text-brand-700">{w.name}</Link>
                  <p className="font-mono text-xs text-slate-500">{w.code}</p>
                </div>
              </div>
              <Badge tone={w.isActive ? 'green' : 'slate'}>{w.isActive ? 'Active' : 'Inactive'}</Badge>
            </div>
            <p className="mt-3 flex items-start gap-1.5 text-sm text-slate-600"><MapPin className="mt-0.5 size-3.5 shrink-0 text-slate-400" aria-hidden />{w.address}, {w.cityName}</p>
            <dl className="mt-4 grid grid-cols-2 gap-3 border-t border-slate-100 pt-3 text-sm">
              <div><dt className="text-xs text-slate-500">Locations</dt><dd className="font-semibold text-slate-900">{w.locationCount}</dd></div>
              <div><dt className="text-xs text-slate-500">Storage capacity</dt><dd className="font-semibold text-slate-900">{w.capacityUnits.toLocaleString('en-IN')} units</dd></div>
            </dl>
            <div className="mt-4 flex gap-2">
              <Link to={`/warehouses/${w.id}`} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50">Locations</Link>
              {manage && <Button variant="ghost" className="px-3 py-1.5" onClick={() => setEditing(w)}>Edit</Button>}
            </div>
          </Card>
        ))}
      </div>
      <Modal open={!!editing} onClose={() => setEditing(null)} title={editing === 'new' ? 'Add warehouse' : 'Edit warehouse'}>
        {editing && <WarehouseForm warehouse={editing === 'new' ? null : editing} onDone={() => setEditing(null)} />}
      </Modal>
    </div>
  )
}

function WarehouseForm({ warehouse, onDone }: { warehouse: Warehouse | null; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const cities = useCities()
  const [f, setF] = useState({
    code: warehouse?.code ?? '', name: warehouse?.name ?? '', address: warehouse?.address ?? '',
    cityId: warehouse?.cityId ?? cities.data?.[0]?.id ?? 1, isActive: warehouse?.isActive ?? true,
  })
  const save = useMutation({
    mutationFn: () => (warehouse ? api.put(`/warehouses/${warehouse.id}`, f) : api.post('/warehouses', f)),
    onSuccess: () => { toast('Warehouse saved'); qc.invalidateQueries({ queryKey: ['warehouses'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-3">
      <div className="grid gap-3 sm:grid-cols-[140px_1fr]">
        <Input label="Code" required pattern="[A-Z0-9\-]{2,20}" title="2-20 uppercase letters, digits or dashes" placeholder="BLR-02"
          value={f.code} onChange={(e) => setF({ ...f, code: e.target.value.toUpperCase() })} />
        <Input label="Name" required minLength={2} value={f.name} onChange={(e) => setF({ ...f, name: e.target.value })} />
      </div>
      <Input label="Address" required value={f.address} onChange={(e) => setF({ ...f, address: e.target.value })} />
      <Select label="City" value={f.cityId} onChange={(e) => setF({ ...f, cityId: Number(e.target.value) })}>
        {cities.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
      </Select>
      <label className="flex items-center gap-2 text-sm text-slate-700">
        <input type="checkbox" className="size-4 accent-brand-600" checked={f.isActive} onChange={(e) => setF({ ...f, isActive: e.target.checked })} /> Active
      </label>
      <div className="flex justify-end gap-2 pt-2">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending}>Save</Button>
      </div>
    </form>
  )
}
