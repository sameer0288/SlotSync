import { useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import { errorMessage } from '../api/client'
import { Button, Input } from '../components/ui'
import { AuthShell } from './Login'

export default function Register() {
  const { register } = useAuth()
  const navigate = useNavigate()
  const [form, setForm] = useState({ fullName: '', email: '', password: '', isHost: false })
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  // Same rule as the API; checking here just gives faster feedback.
  const weak = form.password.length > 0 && (form.password.length < 8 || !/[a-z]/i.test(form.password) || !/\d/.test(form.password))

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (weak) return
    setBusy(true)
    setError('')
    try {
      const user = await register(form.fullName, form.email, form.password, form.isHost)
      navigate(user.roles.includes('Workspace Host') ? '/host/locations' : '/dashboard', { replace: true })
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <AuthShell title="Create your account" subtitle="Book spaces in minutes, or list your own.">
      <form onSubmit={submit} className="space-y-4">
        <Input label="Full name" required minLength={2} autoComplete="name" value={form.fullName} onChange={(e) => setForm({ ...form, fullName: e.target.value })} />
        <Input label="Work email" type="email" required autoComplete="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} />
        <Input
          label="Password"
          type="password"
          required
          autoComplete="new-password"
          value={form.password}
          onChange={(e) => setForm({ ...form, password: e.target.value })}
          hint="At least 8 characters with a letter and a number."
          aria-invalid={weak}
        />
        <fieldset className="grid grid-cols-2 gap-2">
          <legend className="mb-1 text-sm font-medium text-slate-700">I want to</legend>
          {[{ v: false, t: 'Book spaces' }, { v: true, t: 'List my spaces' }].map((o) => (
            <label key={o.t} className={`cursor-pointer rounded-lg border px-3 py-2 text-center text-sm font-medium ${form.isHost === o.v ? 'border-brand-600 bg-brand-50 text-brand-700' : 'border-slate-300 text-slate-600'}`}>
              <input type="radio" name="role" className="sr-only" checked={form.isHost === o.v} onChange={() => setForm({ ...form, isHost: o.v })} />
              {o.t}
            </label>
          ))}
        </fieldset>
        {error && <p role="alert" className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}
        <Button type="submit" loading={busy} className="w-full">Create account</Button>
      </form>
      <p className="mt-6 text-center text-sm text-slate-500">
        Already have an account? <Link to="/login" className="font-medium text-brand-700 hover:underline">Sign in</Link>
      </p>
    </AuthShell>
  )
}
