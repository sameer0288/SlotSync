import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import { useCities } from '../../api/hooks'
import type { Location } from '../../api/types'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader, Select } from '../../components/ui'

type Draft = { id?: number; name: string; address: string; description: string; cityId: number; isActive: boolean }

export default function HostLocations() {
  const [draft, setDraft] = useState<Draft | null>(null)
  const data = useQuery({ queryKey: ['locations', 'mine'], queryFn: async () => (await api.get<Location[]>('/locations/mine')).data })
  const cities = useCities()

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader
        title="Buildings"
        subtitle="Each building belongs to a city; spaces live inside buildings."
        actions={<Button onClick={() => setDraft({ name: '', address: '', description: '', cityId: cities.data?.[0]?.id ?? 1, isActive: true })}>Add building</Button>}
      />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.length === 0 && <EmptyState title="No buildings yet" body="Add your first building to start listing spaces." />}
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {data.data?.map((l) => (
          <Card key={l.id} className="flex flex-col p-5">
            <div className="flex items-start justify-between gap-2">
              <div>
                <p className="font-medium text-slate-900">{l.name}</p>
                <p className="text-sm text-slate-500">{l.cityName}</p>
              </div>
              <Badge tone={l.isActive ? 'green' : 'slate'}>{l.isActive ? 'Active' : 'Hidden'}</Badge>
            </div>
            <p className="mt-2 text-sm text-slate-600">{l.address}</p>
            <p className="mt-1 text-xs text-slate-500">{l.spaceCount} active spaces · host {l.hostName}</p>
            <div className="mt-4 flex gap-2 pt-1">
              <Button variant="secondary" className="px-3 py-1.5" onClick={() => setDraft({ id: l.id, name: l.name, address: l.address, description: l.description ?? '', cityId: l.cityId, isActive: l.isActive })}>Edit</Button>
              <Link to={`/spaces?locationId=${l.id}`} className="rounded-lg px-3 py-1.5 text-sm font-medium text-brand-700 hover:bg-brand-50">View spaces</Link>
            </div>
          </Card>
        ))}
      </div>
      <Modal open={!!draft} onClose={() => setDraft(null)} title={draft?.id ? 'Edit building' : 'Add building'}>
        {draft && <LocationForm draft={draft} onDone={() => setDraft(null)} />}
      </Modal>
    </div>
  )
}

function LocationForm({ draft, onDone }: { draft: Draft; onDone: () => void }) {
  const [d, setD] = useState(draft)
  const cities = useCities()
  const qc = useQueryClient()
  const toast = useToast()
  const save = useMutation({
    mutationFn: async () => {
      const body = { name: d.name, address: d.address, description: d.description || null, cityId: d.cityId, isActive: d.isActive }
      return d.id ? api.put(`/locations/${d.id}`, body) : api.post('/locations', body)
    },
    onSuccess: () => { toast('Building saved'); qc.invalidateQueries({ queryKey: ['locations'] }); qc.invalidateQueries({ queryKey: ['cities'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-3">
      <Input label="Name" required minLength={2} value={d.name} onChange={(e) => setD({ ...d, name: e.target.value })} />
      <Input label="Address" required value={d.address} onChange={(e) => setD({ ...d, address: e.target.value })} />
      <Select label="City" value={d.cityId} onChange={(e) => setD({ ...d, cityId: Number(e.target.value) })}>
        {cities.data?.map((c) => <option key={c.id} value={c.id}>{c.name}, {c.country}</option>)}
      </Select>
      <Input label="Description" value={d.description} onChange={(e) => setD({ ...d, description: e.target.value })} />
      <label className="flex items-center gap-2 text-sm text-slate-700">
        <input type="checkbox" className="size-4 accent-brand-600" checked={d.isActive} onChange={(e) => setD({ ...d, isActive: e.target.checked })} /> Visible on the marketplace
      </label>
      <div className="flex justify-end gap-2 pt-2">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending}>Save</Button>
      </div>
    </form>
  )
}
