import { useState, type FormEvent } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import { useCategories } from '../../api/hooks'
import type { AvailabilityRule, Category, DayOfWeek, Location, ResourceDetail, SaveResource } from '../../api/types'
import { useToast } from '../../components/Toast'
import { Button, Card, ErrorState, Input, Loading, PageHeader, Select } from '../../components/ui'

const week: DayOfWeek[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

const blank: SaveResource = {
  name: '', description: '', locationId: 0, categoryId: 0, capacity: 6, hourlyRateMinor: 100_000, amenities: '', imageUrl: null, isActive: true,
  policy: { bufferMinutes: 15, minDurationMinutes: 30, maxDurationMinutes: 480, maxAdvanceDays: 60, freeCancellationHours: 24 },
  availabilityRules: week.slice(0, 5).map((d) => ({ dayOfWeek: d, openTime: '08:00', closeTime: '20:00' })),
}

function fromDetail({ policy, availabilityRules, ...r }: ResourceDetail): SaveResource {
  return {
    name: r.name, description: r.description, locationId: r.locationId, categoryId: r.categoryId, capacity: r.capacity,
    hourlyRateMinor: r.hourlyRateMinor, amenities: r.amenities, imageUrl: r.imageUrl, isActive: r.isActive, policy,
    availabilityRules: availabilityRules.map((a) => ({ ...a, openTime: a.openTime.slice(0, 5), closeTime: a.closeTime.slice(0, 5) })),
  }
}

// Loads everything first, then mounts the editor with its initial values (no setState-in-effect syncing).
export default function SpaceForm() {
  const { id } = useParams()
  const categories = useCategories()
  const locations = useQuery({ queryKey: ['locations', 'mine'], queryFn: async () => (await api.get<Location[]>('/locations/mine')).data })
  const existing = useQuery({ queryKey: ['resource', Number(id)], queryFn: async () => (await api.get<ResourceDetail>(`/resources/${id}`)).data, enabled: !!id })

  const failed = existing.error ?? locations.error ?? categories.error
  if (failed) return <ErrorState message={errorMessage(failed)} />
  if ((id && !existing.data) || !locations.data || !categories.data) return <Loading />
  if (locations.data.length === 0) return <ErrorState message="Add a building before listing a space." />

  const initial = existing.data
    ? fromDetail(existing.data)
    : { ...blank, locationId: locations.data[0].id, categoryId: categories.data[0]?.id ?? 0 }
  return <Editor key={id ?? 'new'} id={id} initial={initial} locations={locations.data} categories={categories.data} />
}

function Editor({ id, initial, locations, categories }: { id?: string; initial: SaveResource; locations: Location[]; categories: Category[] }) {
  const navigate = useNavigate()
  const qc = useQueryClient()
  const toast = useToast()
  const [form, setForm] = useState<SaveResource>(initial)

  const save = useMutation({
    mutationFn: async () => {
      const body = { ...form, imageUrl: form.imageUrl || null, description: form.description || null, amenities: form.amenities || null }
      return id ? (await api.put<ResourceDetail>(`/resources/${id}`, body)).data : (await api.post<ResourceDetail>('/resources', body)).data
    },
    onSuccess: (r) => {
      toast(id ? 'Space updated' : 'Space created')
      qc.invalidateQueries({ queryKey: ['resources'] })
      qc.invalidateQueries({ queryKey: ['resource', r.id] })
      navigate('/host/spaces')
    },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  const p = form.policy
  const setPolicy = (k: keyof typeof p, v: number) => setForm({ ...form, policy: { ...p, [k]: v } })
  const ruleFor = (d: DayOfWeek) => form.availabilityRules.find((r) => r.dayOfWeek === d)
  const setRule = (d: DayOfWeek, rule: AvailabilityRule | null) =>
    setForm({ ...form, availabilityRules: [...form.availabilityRules.filter((r) => r.dayOfWeek !== d), ...(rule ? [rule] : [])] })

  return (
    <div className="mx-auto max-w-3xl">
      <PageHeader title={id ? 'Edit space' : 'Add a space'} />
      <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-6">
        <Card className="grid gap-4 p-5 sm:grid-cols-2">
          <Input label="Name" required minLength={2} maxLength={120} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} className="sm:col-span-2" />
          <Select label="Building" value={form.locationId} onChange={(e) => setForm({ ...form, locationId: Number(e.target.value) })}>
            {locations.map((l) => <option key={l.id} value={l.id}>{l.name} — {l.cityName}</option>)}
          </Select>
          <Select label="Type" value={form.categoryId} onChange={(e) => setForm({ ...form, categoryId: Number(e.target.value) })}>
            {categories.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </Select>
          <Input label="Capacity (people)" type="number" min={1} max={500} required value={form.capacity} onChange={(e) => setForm({ ...form, capacity: Number(e.target.value) })} />
          <Input label="Hourly rate (₹)" type="number" min={0} step={50} required value={form.hourlyRateMinor / 100} onChange={(e) => setForm({ ...form, hourlyRateMinor: Math.round(Number(e.target.value) * 100) })} />
          <Input label="Amenities" hint="Comma separated, e.g. Projector, Whiteboard" value={form.amenities ?? ''} onChange={(e) => setForm({ ...form, amenities: e.target.value })} className="sm:col-span-2" />
          <Input label="Photo URL (optional)" type="url" value={form.imageUrl ?? ''} onChange={(e) => setForm({ ...form, imageUrl: e.target.value })} className="sm:col-span-2" />
          <label className="block text-sm sm:col-span-2">
            <span className="font-medium text-slate-700">Description</span>
            <textarea rows={3} maxLength={2000} value={form.description ?? ''} onChange={(e) => setForm({ ...form, description: e.target.value })}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm outline-none focus:border-brand-600 focus:ring-2 focus:ring-brand-100" />
          </label>
          <label className="flex items-center gap-2 text-sm text-slate-700">
            <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} className="size-4 accent-brand-600" />
            Accepting bookings
          </label>
        </Card>

        <Card className="p-5">
          <h2 className="font-semibold text-slate-900">Booking rules</h2>
          <div className="mt-4 grid grid-cols-2 gap-4 sm:grid-cols-3">
            <Input label="Buffer between bookings (min)" type="number" min={0} max={240} step={5} value={p.bufferMinutes} onChange={(e) => setPolicy('bufferMinutes', Number(e.target.value))} />
            <Input label="Minimum duration (min)" type="number" min={15} step={15} value={p.minDurationMinutes} onChange={(e) => setPolicy('minDurationMinutes', Number(e.target.value))} />
            <Input label="Maximum duration (min)" type="number" min={15} step={15} max={1440} value={p.maxDurationMinutes} onChange={(e) => setPolicy('maxDurationMinutes', Number(e.target.value))} />
            <Input label="Book up to (days ahead)" type="number" min={1} max={365} value={p.maxAdvanceDays} onChange={(e) => setPolicy('maxAdvanceDays', Number(e.target.value))} />
            <Input label="Free cancellation (hours before)" type="number" min={0} max={720} value={p.freeCancellationHours} onChange={(e) => setPolicy('freeCancellationHours', Number(e.target.value))} />
          </div>
        </Card>

        <Card className="p-5">
          <h2 className="font-semibold text-slate-900">Operating hours</h2>
          <p className="text-xs text-slate-500">Local time of the building's city.</p>
          <div className="mt-4 divide-y divide-slate-100">
            {week.map((d) => {
              const r = ruleFor(d)
              return (
                <div key={d} className="flex flex-wrap items-center gap-3 py-2">
                  <label className="flex w-36 items-center gap-2 text-sm text-slate-700">
                    <input type="checkbox" className="size-4 accent-brand-600" checked={!!r}
                      onChange={(e) => setRule(d, e.target.checked ? { dayOfWeek: d, openTime: '09:00', closeTime: '18:00' } : null)} />
                    {d}
                  </label>
                  {r ? (
                    <div className="flex items-center gap-2 text-sm">
                      <input type="time" step={900} value={r.openTime} onChange={(e) => setRule(d, { ...r, openTime: e.target.value })} className="rounded-lg border border-slate-300 px-2 py-1" aria-label={`${d} opens`} />
                      <span className="text-slate-400">to</span>
                      <input type="time" step={900} value={r.closeTime} onChange={(e) => setRule(d, { ...r, closeTime: e.target.value })} className="rounded-lg border border-slate-300 px-2 py-1" aria-label={`${d} closes`} />
                    </div>
                  ) : <span className="text-sm text-slate-400">Closed</span>}
                </div>
              )
            })}
          </div>
        </Card>

        <div className="flex justify-end gap-2">
          <Button type="button" variant="secondary" onClick={() => navigate(-1)}>Cancel</Button>
          <Button type="submit" loading={save.isPending}>{id ? 'Save changes' : 'Create space'}</Button>
        </div>
      </form>
    </div>
  )
}
