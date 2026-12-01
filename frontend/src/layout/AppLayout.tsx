import { useState } from 'react'
import { Link, NavLink, Outlet, useNavigate } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import type { Role } from '../api/types'

interface NavItem { to: string; label: string; roles?: Role[]; auth?: boolean }
const sections: { title: string; items: NavItem[] }[] = [
  {
    title: 'Book',
    items: [
      { to: '/', label: 'Explore' },
      { to: '/search', label: 'Find a slot' },
      { to: '/spaces', label: 'All spaces' },
      { to: '/calendar', label: 'Calendar' },
    ],
  },
  {
    title: 'You',
    items: [
      { to: '/dashboard', label: 'Dashboard', auth: true },
      { to: '/bookings', label: 'My bookings', auth: true },
    ],
  },
  {
    title: 'Host',
    items: [
      { to: '/host/spaces', label: 'My spaces', roles: ['Host', 'Admin'] },
      { to: '/host/locations', label: 'Buildings', roles: ['Host', 'Admin'] },
      { to: '/host/bookings', label: 'Reservations', roles: ['Host', 'Admin'] },
      { to: '/analytics', label: 'Analytics', roles: ['Host', 'Admin'] },
    ],
  },
  {
    title: 'Admin',
    items: [
      { to: '/admin/users', label: 'Users', roles: ['Admin'] },
      { to: '/admin/audit', label: 'Audit log', roles: ['Admin'] },
    ],
  },
]

export default function AppLayout() {
  const [open, setOpen] = useState(false)
  const { user, logout } = useAuth()
  const navigate = useNavigate()

  const visible = sections
    .map((s) => ({ ...s, items: s.items.filter((i) => (!i.auth || user) && (!i.roles || (user && i.roles.includes(user.role)))) }))
    .filter((s) => s.items.length > 0)

  const nav = (
    <nav className="flex flex-col gap-5 p-3" aria-label="Main">
      {visible.map((s) => (
        <div key={s.title}>
          <p className="px-3 pb-1 text-[11px] font-semibold uppercase tracking-wider text-slate-400">{s.title}</p>
          {s.items.map((n) => (
            <NavLink
              key={n.to}
              to={n.to}
              end={n.to === '/'}
              onClick={() => setOpen(false)}
              className={({ isActive }) =>
                `block rounded-lg px-3 py-2 text-sm font-medium transition-colors ${
                  isActive ? 'bg-brand-50 text-brand-700' : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
                }`
              }
            >
              {n.label}
            </NavLink>
          ))}
        </div>
      ))}
    </nav>
  )

  const logo = (
    <Link to="/" className="flex h-16 items-center gap-2 px-5" onClick={() => setOpen(false)}>
      <span className="grid size-8 place-items-center rounded-lg bg-brand-600 text-sm font-bold text-white">S</span>
      <span className="text-lg font-semibold tracking-tight text-slate-900">SlotSync</span>
    </Link>
  )

  const initials = user?.fullName.split(' ').map((p) => p[0]).slice(0, 2).join('').toUpperCase()

  return (
    <div className="flex min-h-full">
      {/* Desktop sidebar (≥1024px) */}
      <aside className="sticky top-0 hidden h-screen w-60 shrink-0 overflow-y-auto border-r border-slate-200 bg-white lg:block">
        {logo}
        {nav}
      </aside>

      {/* Mobile drawer */}
      {open && (
        <div className="fixed inset-0 z-40 lg:hidden">
          <div className="absolute inset-0 bg-slate-900/40" onClick={() => setOpen(false)} />
          <aside className="absolute inset-y-0 left-0 w-72 overflow-y-auto bg-white shadow-xl">
            {logo}
            {nav}
          </aside>
        </div>
      )}

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-30 flex h-16 items-center gap-3 border-b border-slate-200 bg-white/85 px-4 backdrop-blur sm:px-6">
          <button
            type="button"
            className="rounded-lg p-2 text-slate-600 hover:bg-slate-100 lg:hidden"
            onClick={() => setOpen(true)}
            aria-label="Open menu"
          >
            <svg className="size-5" fill="none" viewBox="0 0 24 24" stroke="currentColor" strokeWidth={2}>
              <path strokeLinecap="round" d="M4 6h16M4 12h16M4 18h16" />
            </svg>
          </button>
          <span className="font-semibold text-slate-900 lg:hidden">SlotSync</span>

          <div className="ml-auto flex items-center gap-3">
            {user ? (
              <>
                <div className="hidden text-right sm:block">
                  <p className="text-sm font-medium text-slate-900">{user.fullName}</p>
                  <p className="text-xs text-slate-500">{user.role}</p>
                </div>
                <span className="grid size-9 place-items-center rounded-full bg-brand-100 text-sm font-semibold text-brand-700" aria-hidden>
                  {initials}
                </span>
                <button
                  onClick={() => { logout(); navigate('/') }}
                  className="rounded-lg px-3 py-2 text-sm font-medium text-slate-600 hover:bg-slate-100"
                >
                  Sign out
                </button>
              </>
            ) : (
              <>
                <Link to="/login" className="rounded-lg px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-100">Sign in</Link>
                <Link to="/register" className="rounded-lg bg-brand-600 px-3 py-2 text-sm font-medium text-white hover:bg-brand-700">Get started</Link>
              </>
            )}
          </div>
        </header>
        <main className="flex-1 p-4 sm:p-6 lg:p-8">
          <Outlet />
        </main>
      </div>
    </div>
  )
}
