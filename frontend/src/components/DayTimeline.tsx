import type { DayAvailability } from '../api/types'
import { time, zonedToUtc } from '../lib/format'

// Horizontal bar of one day: grey = closed, green = free, red = booked, striped = buffer around bookings.
export function DayTimeline({ day, startHour = 6, endHour = 23 }: { day: DayAvailability; startHour?: number; endHour?: number }) {
  const span = (endHour - startHour) * 60
  // Minutes since the selected day's local midnight (can be <0 or >1440 for neighbouring days).
  const midnight = new Date(zonedToUtc(day.date, '00:00', day.timeZoneId)).getTime()
  const pos = (iso: string) => {
    const minutes = (new Date(iso).getTime() - midnight) / 60_000
    return Math.max(0, Math.min(100, ((minutes - startHour * 60) / span) * 100))
  }
  const block = (s: { startUtc: string; endUtc: string }) => {
    const left = pos(s.startUtc)
    return { left: `${left}%`, width: `${Math.max(0, pos(s.endUtc) - left)}%` }
  }
  const buffer = day.bufferMinutes * 60_000

  return (
    <div>
      <div className="relative h-10 overflow-hidden rounded-lg bg-slate-200" role="img"
        aria-label={`Availability: ${day.free.map((f) => `${time(f.startUtc, day.timeZoneId)}–${time(f.endUtc, day.timeZoneId)}`).join(', ') || 'no free time'}`}>
        {day.openWindows.map((w) => <div key={w.startUtc} className="absolute inset-y-0 bg-slate-100" style={block(w)} />)}
        {day.free.map((w) => <div key={w.startUtc} className="absolute inset-y-0 bg-emerald-200" style={block(w)} />)}
        {day.busy.map((b) => (
          <div key={b.startUtc}>
            {buffer > 0 && (
              <div className="absolute inset-y-0 bg-[repeating-linear-gradient(45deg,#fecaca_0_4px,#fff_4px_8px)]"
                style={block({ startUtc: new Date(new Date(b.startUtc).getTime() - buffer).toISOString(), endUtc: new Date(new Date(b.endUtc).getTime() + buffer).toISOString() })} />
            )}
            <div className="absolute inset-y-1 rounded bg-red-500/85" style={block(b)} title={`Booked ${time(b.startUtc, day.timeZoneId)}–${time(b.endUtc, day.timeZoneId)}`} />
          </div>
        ))}
      </div>
      <div className="mt-1 flex justify-between text-[11px] text-slate-500">
        {Array.from({ length: (endHour - startHour) / 2 + 1 }, (_, i) => startHour + i * 2).map((h) => <span key={h}>{h}:00</span>)}
      </div>
      <div className="mt-3 flex flex-wrap gap-4 text-xs text-slate-600">
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-emerald-200" /> Free</span>
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-red-500/85" /> Booked</span>
        {buffer > 0 && <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-[repeating-linear-gradient(45deg,#fecaca_0_3px,#fff_3px_6px)]" /> {day.bufferMinutes}-min buffer</span>}
        <span className="flex items-center gap-1.5"><span className="size-3 rounded bg-slate-200" /> Closed</span>
      </div>
    </div>
  )
}
