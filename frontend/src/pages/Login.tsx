import { useState, type FormEvent } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import { errorMessage } from '../api/client'
import { HOSTING } from '../lib/permissions'
import { Button, Input } from '../components/ui'

export function AuthShell({ title, subtitle, children }: { title: string; subtitle: string; children: React.ReactNode }) {
  return (
    <div className="grid min-h-full lg:grid-cols-2">
      <div className="hidden flex-col justify-between bg-gradient-to-br from-brand-800 via-brand-700 to-brand-600 p-12 text-white lg:flex">
        <Link to="/" className="flex items-center gap-2 text-lg font-semibold">
          <span className="grid size-8 place-items-center rounded-lg bg-white/15 font-bold">S</span> SlotSync
        </Link>
        <div>
          <p className="text-3xl font-semibold leading-tight">Meeting rooms, desks and event spaces by the hour — in every city you work.</p>
          <p className="mt-4 text-brand-100">Real-time availability, instant confirmation, no double bookings.</p>
        </div>
        <p className="text-sm text-brand-100">6 cities · 12 buildings · 36 spaces</p>
      </div>
      <div className="flex items-center justify-center p-6">
        <div className="w-full max-w-sm">
          <Link to="/" className="mb-8 flex items-center gap-2 text-lg font-semibold text-slate-900 lg:hidden">
            <span className="grid size-8 place-items-center rounded-lg bg-brand-600 text-sm font-bold text-white">S</span> SlotSync
          </Link>
          <h1 className="text-2xl font-semibold tracking-tight text-slate-900">{title}</h1>
          <p className="mt-1 text-sm text-slate-500">{subtitle}</p>
          <div className="mt-8">{children}</div>
        </div>
      </div>
    </div>
  )
}

export default function Login() {
  const { login } = useAuth()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError('')
    try {
      const user = await login(email, password)
      const next = params.get('next')
      // Only follow same-site relative paths (prevents open-redirect via ?next=https://evil.com).
      navigate(next?.startsWith('/') && !next.startsWith('//') ? next : user.permissions.some((p) => HOSTING.includes(p)) ? '/analytics' : '/dashboard', { replace: true })
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <AuthShell title="Welcome back" subtitle="Sign in to book and manage your spaces.">
      <form onSubmit={submit} className="space-y-4">
        <Input label="Email" type="email" autoComplete="email" required value={email} onChange={(e) => setEmail(e.target.value)} />
        <Input label="Password" type="password" autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.target.value)} />
        {error && <p role="alert" className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}
        <Button type="submit" loading={busy} className="w-full">Sign in</Button>
      </form>
      <p className="mt-6 text-center text-sm text-slate-500">
        New to SlotSync? <Link to="/register" className="font-medium text-brand-700 hover:underline">Create an account</Link>
      </p>
      <div className="mt-8 rounded-lg border border-slate-200 bg-slate-50 p-3 text-xs text-slate-600">
        <p className="font-medium text-slate-700">Demo accounts (local seed data)</p>
        <p className="mt-1">member@ / host@ / admin@slotsync.dev — password in README</p>
      </div>
    </AuthShell>
  )
}
