import { useMemo, useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Grid3x3, Plus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import type { LocationType, Warehouse, WarehouseLocation } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, ErrorState, Input, Loading, Modal, PageHeader, Select, StatCard } from '../../components/ui'

const typeTone: Record<LocationType, 'green' | 'blue' | 'amber' | 'red'> = { Storage: 'green', Receiving: 'blue', Dispatch: 'amber', Quarantine: 'red' }

export default function WarehouseDetail() {
  const id = Number(useParams().id)
  const { can } = useAuth()
  const manage = can(P.WarehouseManage)
  const [dialog, setDialog] = useState<'add' | 'generate' | WarehouseLocation | null>(null)
  const [zone, setZone] = useState('')

  const warehouse = useQuery({ queryKey: ['warehouse', id], queryFn: async () => (await api.get<Warehouse>(`/warehouses/${id}`)).data })
  const locations = useQuery({ queryKey: ['locations', id], queryFn: async () => (await api.get<WarehouseLocation[]>(`/warehouses/${id}/locations`)).data })

  const zones = useMemo(() => {
    const map = new Map<string, { bins: number; capacity: number }>()
    for (const l of locations.data ?? []) {
      const z = map.get(l.zone) ?? { bins: 0, capacity: 0 }
      map.set(l.zone, { bins: z.bins + 1, capacity: z.capacity + (l.isActive ? l.capacityUnits : 0) })
    }
    return [...map].sort(([a], [b]) => a.localeCompare(b))
  }, [locations.data])

  if (warehouse.isPending) return <Loading />
  if (warehouse.isError) return <ErrorState message={errorMessage(warehouse.error)} />
  const w = warehouse.data
  const shown = (locations.data ?? []).filter((l) => !zone || l.zone === zone)

  return (
    <div className="mx-auto max-w-6xl">
      <Link to="/warehouses" className="text-sm text-slate-500 hover:text-slate-900">← Warehouses</Link>
      <PageHeader
        title={w.name}
        subtitle={`${w.code} · ${w.address}, ${w.cityName}`}
        actions={manage && (
          <>
            <Button variant="secondary" onClick={() => setDialog('generate')}><Grid3x3 className="size-4" /> Generate bins</Button>
            <Button onClick={() => setDialog('add')}><Plus className="size-4" /> Add location</Button>
          </>
        )}
      />

      <div className="mb-6 grid grid-cols-2 gap-4 lg:grid-cols-4">
        <StatCard label="Active locations" value={w.locationCount} />
        <StatCard label="Storage capacity" value={w.capacityUnits.toLocaleString('en-IN')} sub="units across storage bins" />
        <StatCard label="Zones" value={zones.length} />
        <StatCard label="Status" value={w.isActive ? 'Active' : 'Inactive'} />
      </div>

      <div className="mb-3 flex flex-wrap gap-2" role="tablist" aria-label="Filter by zone">
        {[['', 'All zones'] as const, ...zones.map(([z, s]) => [z, `${z} · ${s.bins}`] as const)].map(([z, label]) => (
          <button key={z || 'all'} role="tab" aria-selected={zone === z} onClick={() => setZone(z)}
            className={`rounded-full border px-3 py-1 text-sm ${zone === z ? 'border-brand-600 bg-brand-50 text-brand-700' : 'border-slate-300 bg-white text-slate-600 hover:border-slate-400'}`}>
            {label}
          </button>
        ))}
      </div>

      {locations.isPending ? <Loading /> : (
        <Card className="overflow-x-auto">
          <table className="w-full min-w-[560px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">Code</th><th className="px-4 py-3">Zone</th><th className="px-4 py-3">Type</th><th className="px-4 py-3 text-right">Capacity</th><th className="px-4 py-3">Status</th><th className="px-4 py-3" /></tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {shown.map((l) => (
                <tr key={l.id}>
                  <td className="px-4 py-2.5 font-mono text-slate-900">{l.code}</td>
                  <td className="px-4 py-2.5 text-slate-600">{l.zone}</td>
                  <td className="px-4 py-2.5"><Badge tone={typeTone[l.type]}>{l.type}</Badge></td>
                  <td className="px-4 py-2.5 text-right tabular-nums text-slate-600">{l.capacityUnits}</td>
                  <td className="px-4 py-2.5"><Badge tone={l.isActive ? 'green' : 'slate'}>{l.isActive ? 'Active' : 'Inactive'}</Badge></td>
                  <td className="px-4 py-2.5 text-right">{manage && <Button variant="ghost" className="px-2.5 py-1.5" onClick={() => setDialog(l)}>Edit</Button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {shown.length === 0 && <p className="p-6 text-center text-sm text-slate-500">No locations yet. Use “Generate bins” to create a grid.</p>}
        </Card>
      )}

      <Modal open={!!dialog} onClose={() => setDialog(null)} title={dialog === 'generate' ? 'Generate storage bins' : dialog === 'add' ? 'Add location' : 'Edit location'}>
        {dialog === 'generate' && <GenerateForm warehouseId={id} onDone={() => setDialog(null)} />}
        {dialog && dialog !== 'generate' && <LocationForm warehouseId={id} location={dialog === 'add' ? null : dialog} onDone={() => setDialog(null)} />}
      </Modal>
    </div>
  )
}

function useInvalidate(warehouseId: number) {
  const qc = useQueryClient()
  return () => {
    qc.invalidateQueries({ queryKey: ['locations', warehouseId] })
    qc.invalidateQueries({ queryKey: ['warehouse', warehouseId] })
    qc.invalidateQueries({ queryKey: ['warehouses'] })
  }
}

function GenerateForm({ warehouseId, onDone }: { warehouseId: number; onDone: () => void }) {
  const toast = useToast()
  const invalidate = useInvalidate(warehouseId)
  const [f, setF] = useState({ zone: 'D', aisles: 3, levels: 4, capacityUnitsEach: 50 })
  const gen = useMutation({
    mutationFn: async () => (await api.post<WarehouseLocation[]>(`/warehouses/${warehouseId}/locations/generate`, f)).data,
    onSuccess: (r) => { toast(r.length ? `${r.length} bins created` : 'All those bins already exist'); invalidate(); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); gen.mutate() }} className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Input label="Zone" required pattern="[A-Z0-9]{1,10}" value={f.zone} onChange={(e) => setF({ ...f, zone: e.target.value.toUpperCase() })} />
        <Input label="Capacity per bin" type="number" min={1} value={f.capacityUnitsEach} onChange={(e) => setF({ ...f, capacityUnitsEach: Number(e.target.value) })} />
        <Input label="Aisles" type="number" min={1} max={50} value={f.aisles} onChange={(e) => setF({ ...f, aisles: Number(e.target.value) })} />
        <Input label="Levels per aisle" type="number" min={1} max={20} value={f.levels} onChange={(e) => setF({ ...f, levels: Number(e.target.value) })} />
      </div>
      <p className="rounded-lg bg-slate-50 p-3 text-sm text-slate-600">
        Creates <strong>{f.aisles * f.levels}</strong> bins: {f.zone}-01-01 … {f.zone}-{String(f.aisles).padStart(2, '0')}-{String(f.levels).padStart(2, '0')}. Existing codes are skipped.
      </p>
      <div className="flex justify-end gap-2">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={gen.isPending}>Generate</Button>
      </div>
    </form>
  )
}

function LocationForm({ warehouseId, location, onDone }: { warehouseId: number; location: WarehouseLocation | null; onDone: () => void }) {
  const toast = useToast()
  const invalidate = useInvalidate(warehouseId)
  const [f, setF] = useState({
    code: location?.code ?? '', zone: location?.zone ?? 'A', type: location?.type ?? ('Storage' as LocationType),
    capacityUnits: location?.capacityUnits ?? 50, isActive: location?.isActive ?? true,
  })
  const save = useMutation({
    mutationFn: () => (location ? api.put(`/warehouses/${warehouseId}/locations/${location.id}`, f) : api.post(`/warehouses/${warehouseId}/locations`, f)),
    onSuccess: () => { toast('Location saved'); invalidate(); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-3">
      <div className="grid grid-cols-2 gap-3">
        <Input label="Code" required pattern="[A-Z0-9\-]{1,20}" placeholder="A-01-05" value={f.code} onChange={(e) => setF({ ...f, code: e.target.value.toUpperCase() })} />
        <Input label="Zone" required pattern="[A-Z0-9]{1,10}" value={f.zone} onChange={(e) => setF({ ...f, zone: e.target.value.toUpperCase() })} />
        <Select label="Type" value={f.type} onChange={(e) => setF({ ...f, type: e.target.value as LocationType })}>
          {(['Storage', 'Receiving', 'Dispatch', 'Quarantine'] as const).map((t) => <option key={t}>{t}</option>)}
        </Select>
        <Input label="Capacity (units)" type="number" min={0} value={f.capacityUnits} onChange={(e) => setF({ ...f, capacityUnits: Number(e.target.value) })} />
      </div>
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
