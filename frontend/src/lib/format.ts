export function money(minor: number, currency = 'INR') {
  return new Intl.NumberFormat('en-IN', { style: 'currency', currency, maximumFractionDigits: minor % 100 === 0 ? 0 : 2 }).format(minor / 100)
}

// Warehouse module money is decimal rupees (not paise like workspace bookings).
export function rupees(amount: number) {
  return new Intl.NumberFormat('en-IN', { style: 'currency', currency: 'INR', minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(amount)
}

// Quantities are decimal(18,3): show 12, 12.5 or 0.125 without trailing zeros.
export function qty(n: number) {
  return new Intl.NumberFormat('en-IN', { maximumFractionDigits: 3 }).format(n)
}

// Same rule as the server (PurchaseMath): round each line to paise, half away from zero. Display only; the server recalculates.
export function round2(n: number) {
  return (Math.sign(n) * Math.round(Math.abs(n) * 100 + 1e-9)) / 100
}

export function compactMoney(minor: number, currency = 'INR') {
  return new Intl.NumberFormat('en-IN', { style: 'currency', currency, notation: 'compact', maximumFractionDigits: 1 }).format(minor / 100)
}

// All times are shown in the SPACE's time zone (a Mumbai room shows Mumbai time, wherever you browse from).
export function time(iso: string, timeZone: string) {
  return new Intl.DateTimeFormat('en-IN', { hour: 'numeric', minute: '2-digit', timeZone }).format(new Date(iso))
}

export function date(iso: string, timeZone: string) {
  return new Intl.DateTimeFormat('en-IN', { weekday: 'short', day: 'numeric', month: 'short', timeZone }).format(new Date(iso))
}

export function dateTime(iso: string, timeZone?: string) {
  return new Intl.DateTimeFormat('en-IN', { dateStyle: 'medium', timeStyle: 'short', timeZone }).format(new Date(iso))
}

export function range(startIso: string, endIso: string, timeZone: string) {
  return `${date(startIso, timeZone)} · ${time(startIso, timeZone)} – ${time(endIso, timeZone)}`
}

export function duration(minutes: number) {
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  return [h && `${h}h`, m && `${m}m`].filter(Boolean).join(' ') || '0m'
}

// "YYYY-MM-DD" for today in a given zone (default IST, where all seeded cities are).
export function todayIn(timeZone = 'Asia/Kolkata', addDays = 0) {
  const d = new Date(Date.now() + addDays * 86_400_000)
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(d)
}

// Local wall-clock "YYYY-MM-DD" + "HH:mm" in a zone -> UTC ISO string. Works for fixed-offset zones and DST.
export function zonedToUtc(day: string, hhmm: string, timeZone: string) {
  const guess = new Date(`${day}T${hhmm}:00Z`)
  const asZone = new Date(guess.toLocaleString('en-US', { timeZone }))
  const asUtc = new Date(guess.toLocaleString('en-US', { timeZone: 'UTC' }))
  return new Date(guess.getTime() - (asZone.getTime() - asUtc.getTime())).toISOString()
}

// Minutes since local midnight for an instant, in a zone.
export function minutesOfDay(iso: string, timeZone: string) {
  const parts = new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone }).formatToParts(new Date(iso))
  const h = Number(parts.find((p) => p.type === 'hour')?.value)
  const m = Number(parts.find((p) => p.type === 'minute')?.value)
  return h * 60 + m
}

export const statusTone: Record<string, 'green' | 'amber' | 'red' | 'slate' | 'blue'> = {
  Confirmed: 'green', Pending: 'amber', Cancelled: 'red', Completed: 'slate',
  Succeeded: 'green', Failed: 'red', Refunded: 'blue',
}
