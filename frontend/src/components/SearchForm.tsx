import { useState, type FormEvent } from 'react'
import { useNavigate } from 'react-router-dom'
import { useCategories, useCities } from '../api/hooks'
import { todayIn } from '../lib/format'
import { Button, Input, Select } from './ui'

export interface SearchValues { cityId: string; date: string; duration: string; attendees: string; categoryId: string; from: string; to: string }

export const defaultSearch = (): SearchValues => ({
  cityId: '', date: todayIn('Asia/Kolkata', 1), duration: '60', attendees: '2', categoryId: '', from: '', to: '',
})

// Search state lives in the URL (?cityId=1&date=...) so results are shareable and survive refresh.
export function SearchForm({ initial, compact }: { initial?: SearchValues; compact?: boolean }) {
  const navigate = useNavigate()
  const cities = useCities()
  const categories = useCategories()
  const [v, setV] = useState<SearchValues>(initial ?? defaultSearch())
  const set = (k: keyof SearchValues) => (e: { target: { value: string } }) => setV({ ...v, [k]: e.target.value })

  const submit = (e: FormEvent) => {
    e.preventDefault()
    const params = new URLSearchParams(Object.entries(v).filter(([, x]) => x !== ''))
    navigate(`/search?${params}`)
  }

  return (
    <form onSubmit={submit} className={`grid gap-3 ${compact ? 'sm:grid-cols-2' : 'sm:grid-cols-2 lg:grid-cols-6'}`}>
      <Select label="City" value={v.cityId} onChange={set('cityId')} className={compact ? '' : 'lg:col-span-2'}>
        <option value="">All cities</option>
        {cities.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
      </Select>
      <Input label="Date" type="date" required min={todayIn()} value={v.date} onChange={set('date')} />
      <Select label="Duration" value={v.duration} onChange={set('duration')}>
        {[30, 60, 90, 120, 180, 240, 480].map((m) => <option key={m} value={m}>{m < 60 ? `${m} min` : `${m / 60} h`}</option>)}
      </Select>
      <Input label="People" type="number" min={1} max={500} required value={v.attendees} onChange={set('attendees')} />
      <Select label="Space type" value={v.categoryId} onChange={set('categoryId')}>
        <option value="">Any type</option>
        {categories.data?.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
      </Select>
      {compact && (
        <>
          <Input label="Earliest start" type="time" step={900} value={v.from} onChange={set('from')} />
          <Input label="Latest end" type="time" step={900} value={v.to} onChange={set('to')} />
        </>
      )}
      <div className={`flex items-end ${compact ? 'sm:col-span-2' : 'sm:col-span-2 lg:col-span-6'}`}>
        <Button type="submit" className="w-full sm:w-auto">Search availability</Button>
      </div>
    </form>
  )
}
