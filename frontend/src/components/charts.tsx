import { useState } from 'react'

// Lightweight SVG/CSS charts. Shortcut: no chart library; switch to Recharts if you need zoom, legends or tooltips everywhere.

export function BarChart({ data, height = 180, format = String }: {
  data: { label: string; value: number; secondary?: number }[]
  height?: number
  format?: (n: number) => string
}) {
  const [hover, setHover] = useState<number | null>(null)
  const max = Math.max(1, ...data.map((d) => d.value))
  const active = hover !== null ? data[hover] : null

  return (
    <div>
      <div className="mb-2 h-5 text-xs text-slate-600" aria-live="polite">
        {active ? <><span className="font-medium text-slate-900">{active.label}</span> · {format(active.value)}{active.secondary !== undefined && ` · ${active.secondary} cancelled`}</> : 'Hover a bar for details'}
      </div>
      <div className="flex items-end gap-[2px]" style={{ height }} role="img" aria-label="Bar chart">
        {data.map((d, i) => (
          <div
            key={d.label}
            className="group relative flex h-full flex-1 flex-col justify-end"
            onMouseEnter={() => setHover(i)}
            onMouseLeave={() => setHover(null)}
          >
            <div
              className={`w-full rounded-t-sm transition-colors ${hover === i ? 'bg-brand-700' : 'bg-brand-600/80'}`}
              style={{ height: `${(d.value / max) * 100}%`, minHeight: d.value > 0 ? 2 : 0 }}
            />
          </div>
        ))}
      </div>
      <div className="mt-2 flex justify-between text-[11px] text-slate-500">
        <span>{data[0]?.label}</span>
        <span>{data[Math.floor(data.length / 2)]?.label}</span>
        <span>{data.at(-1)?.label}</span>
      </div>
    </div>
  )
}

export function HourHeatStrip({ hours }: { hours: { hour: number; bookings: number }[] }) {
  const max = Math.max(1, ...hours.map((h) => h.bookings))
  const visible = hours.filter((h) => h.hour >= 6 && h.hour <= 22)
  return (
    <div>
      <div className="grid gap-1" style={{ gridTemplateColumns: `repeat(${visible.length}, minmax(0, 1fr))` }}>
        {visible.map((h) => (
          <div key={h.hour} className="flex flex-col items-center gap-1">
            <div
              className="h-16 w-full rounded-md"
              style={{ backgroundColor: `color-mix(in oklab, var(--color-brand-600) ${Math.round((h.bookings / max) * 100)}%, #f1f5f9)` }}
              title={`${h.hour}:00 – ${h.bookings} bookings`}
            />
            <span className="text-[10px] text-slate-500">{h.hour}</span>
          </div>
        ))}
      </div>
      <p className="mt-2 text-xs text-slate-500">Local start hour (darker = busier)</p>
    </div>
  )
}

export function Meter({ value }: { value: number }) {
  const tone = value >= 70 ? 'bg-emerald-500' : value >= 35 ? 'bg-brand-600' : 'bg-amber-500'
  return (
    <div className="flex items-center gap-2">
      <div className="h-2 w-full min-w-16 overflow-hidden rounded-full bg-slate-100">
        <div className={`h-full rounded-full ${tone}`} style={{ width: `${Math.min(100, value)}%` }} />
      </div>
      <span className="w-12 text-right text-xs tabular-nums text-slate-600">{value.toFixed(1)}%</span>
    </div>
  )
}
