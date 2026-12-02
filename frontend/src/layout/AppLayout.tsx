import { useState } from 'react'
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom'
import {
  ArrowRightLeft, BarChart3, Boxes, Building2, ClipboardCheck, Factory, FileText, History, PackageCheck, SlidersHorizontal, Truck, CalendarDays, CalendarRange, ClipboardList, Compass, DoorOpen, LayoutGrid,
  ListChecks, LogOut, Menu, Package, ScrollText, Search, SearchCheck, ShieldCheck, Tags, Users, Warehouse, X, type LucideIcon,
} from 'lucide-react'
import { useAuth } from '../auth/AuthContext'
import { HOSTING, P } from '../lib/permissions'

// Navigation is data: later milestones add the Inventory / Inbound / Outbound / Finance sections here.
// An item shows when the user holds ANY of its permissions (from /api/auth/me). The API enforces the same rules.
interface NavItem { to: string; label: string; icon: LucideIcon; perms?: string[]; auth?: boolean; end?: boolean }
const sections: { title: string; items: NavItem[] }[] = [
  {
    title: 'Dashboard',
    items: [
      { to: '/dashboard', label: 'Overview', icon: LayoutGrid, auth: true },
      { to: '/analytics', label: 'Analytics', icon: BarChart3, perms: HOSTING },
    ],
  },
  {
    title: 'Inventory',
    items: [
      { to: '/inventory/products', label: 'Products', icon: Package, perms: [P.ProductsView] },
      { to: '/inventory/stock', label: 'Stock', icon: Boxes, perms: [P.InventoryView] },
      { to: '/inventory/adjustments', label: 'Stock adjustments', icon: SlidersHorizontal, perms: [P.InventoryView] },
      { to: '/inventory/movements', label: 'Stock movements', icon: History, perms: [P.InventoryView] },
      { to: '/inventory/transfers', label: 'Warehouse transfers', icon: ArrowRightLeft, perms: [P.InventoryView] },
      { to: '/inventory/counts', label: 'Stock counts', icon: ClipboardCheck, perms: [P.InventoryView] },
      { to: '/inventory/categories', label: 'Categories', icon: Tags, perms: [P.ProductsView] },
    ],
  },
  {
    title: 'Inbound',
    items: [
      { to: '/inbound/suppliers', label: 'Suppliers', icon: Factory, perms: [P.SuppliersManage, P.PurchaseView] },
      { to: '/inbound/purchase-orders', label: 'Purchase orders', icon: FileText, perms: [P.PurchaseView] },
      { to: '/inbound/receipts', label: 'Goods receipt notes', icon: PackageCheck, perms: [P.PurchaseView, P.GoodsReceiptCreate] },
      { to: '/inbound/shipments', label: 'Inbound shipments', icon: Truck, perms: [P.ShipmentView, P.PurchaseView] },
    ],
  },
  {
    title: 'Workspace',
    items: [
      { to: '/', label: 'Explore', icon: Compass, end: true },
      { to: '/search', label: 'Find a slot', icon: SearchCheck },
      { to: '/spaces', label: 'All spaces', icon: DoorOpen },
      { to: '/calendar', label: 'Calendar', icon: CalendarDays },
      { to: '/bookings', label: 'My bookings', icon: CalendarRange, auth: true },
    ],
  },
  {
    title: 'Hosting',
    items: [
      { to: '/host/spaces', label: 'My spaces', icon: ListChecks, perms: HOSTING },
      { to: '/host/locations', label: 'Buildings', icon: Building2, perms: HOSTING },
      { to: '/host/bookings', label: 'Reservations', icon: ClipboardList, perms: HOSTING },
    ],
  },
  {
    title: 'Administration',
    items: [
      { to: '/warehouses', label: 'Warehouses', icon: Warehouse, perms: [P.WarehouseView] },
      { to: '/admin/users', label: 'Users', icon: Users, perms: [P.UsersManage] },
      { to: '/admin/roles', label: 'Roles & permissions', icon: ShieldCheck, perms: [P.RolesManage, P.UsersManage] },
      { to: '/admin/audit', label: 'Audit logs', icon: ScrollText, perms: [P.AuditView] },
    ],
  },
]

function Logo() {
  return (
    <Link to="/" className="flex h-16 items-center gap-2.5 px-5">
      <span className="grid size-8 place-items-center rounded-lg bg-brand-600 text-sm font-bold text-white">S</span>
      <span className="text-[17px] font-semibold tracking-tight text-slate-900">slotsync</span>
    </Link>
  )
}

export default function AppLayout() {
  const [open, setOpen] = useState(false)
  const { user, logout, can } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()

  const visible = sections
    .map((s) => ({ ...s, items: s.items.filter((i) => (!i.auth || user) && (!i.perms || can(...i.perms))) }))
    .filter((s) => s.items.length > 0)

  const nav = (
    <nav className="flex flex-col gap-4 px-3 pb-6" aria-label="Main">
      {visible.map((s) => (
        <div key={s.title}>
          <p className="px-2 pb-1.5 text-[11px] font-semibold uppercase tracking-wider text-slate-400">{s.title}</p>
          <div className="space-y-0.5">
            {s.items.map(({ to, label, icon: Icon, end }) => (
              <NavLink
                key={to}
                to={to}
                end={end}
                onClick={() => setOpen(false)}
                className={({ isActive }) =>
                  `flex items-center gap-2.5 rounded-lg border px-2.5 py-2 text-sm transition-colors ${
                    isActive
                      ? 'border-slate-200 bg-white font-medium text-slate-900 shadow-sm'
                      : 'border-transparent text-slate-600 hover:bg-white/70 hover:text-slate-900'
                  }`
                }
              >
                <Icon className="size-4 shrink-0" strokeWidth={1.75} aria-hidden />
                {label}
              </NavLink>
            ))}
          </div>
          <div className="mx-2 mt-3 border-t border-slate-200/70" />
        </div>
      ))}
      {user && (
        <button
          onClick={() => { logout(); navigate('/') }}
          className="flex items-center gap-2.5 rounded-lg px-2.5 py-2 text-left text-sm text-slate-600 hover:bg-white/70 hover:text-slate-900"
        >
          <LogOut className="size-4" strokeWidth={1.75} aria-hidden /> Sign out
        </button>
      )}
    </nav>
  )

  const initials = user?.fullName.split(' ').map((p) => p[0]).slice(0, 2).join('').toUpperCase()

  return (
    <div className="flex min-h-full">
      {/* Desktop sidebar (≥1024px) */}
      <aside className="sticky top-0 hidden h-screen w-60 shrink-0 overflow-y-auto border-r border-slate-200 bg-slate-50 lg:block">
        <Logo />
        {nav}
      </aside>

      {/* Mobile / tablet drawer */}
      {open && (
        <div className="fixed inset-0 z-40 lg:hidden" role="dialog" aria-modal="true" aria-label="Navigation">
          <div className="absolute inset-0 bg-slate-900/40" onClick={() => setOpen(false)} />
          <aside className="absolute inset-y-0 left-0 w-72 overflow-y-auto bg-slate-50 shadow-xl">
            <div className="flex items-center justify-between pr-3">
              <Logo />
              <button onClick={() => setOpen(false)} className="rounded-lg p-2 text-slate-500 hover:bg-slate-200" aria-label="Close menu">
                <X className="size-5" />
              </button>
            </div>
            {nav}
          </aside>
        </div>
      )}

      <div className="flex min-w-0 flex-1 flex-col">
        <header className="sticky top-0 z-30 flex h-16 items-center gap-3 border-b border-slate-200 bg-white/90 px-4 backdrop-blur sm:px-6">
          <button type="button" className="rounded-lg p-2 text-slate-600 hover:bg-slate-100 lg:hidden" onClick={() => setOpen(true)} aria-label="Open menu">
            <Menu className="size-5" />
          </button>
          <form
            role="search"
            className="relative hidden w-full max-w-xs sm:block"
            onSubmit={(e) => {
              e.preventDefault()
              const q = new FormData(e.currentTarget).get('q')
              navigate(`/spaces?search=${encodeURIComponent(String(q ?? ''))}`)
            }}
          >
            <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-slate-400" aria-hidden />
            <input
              key={location.pathname}
              name="q"
              type="search"
              placeholder="Search spaces…"
              aria-label="Search spaces"
              className="w-full rounded-lg border border-slate-200 bg-slate-50 py-2 pl-9 pr-3 text-sm outline-none focus:border-brand-600 focus:bg-white"
            />
          </form>

          <div className="ml-auto flex items-center gap-3">
            {user ? (
              <>
                <div className="hidden text-right sm:block">
                  <p className="text-sm font-medium text-slate-900">{user.fullName}</p>
                  <p className="text-xs text-slate-500">{user.roles.join(', ')}</p>
                </div>
                <span className="grid size-9 place-items-center rounded-full bg-brand-100 text-sm font-semibold text-brand-800" aria-hidden>{initials}</span>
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
