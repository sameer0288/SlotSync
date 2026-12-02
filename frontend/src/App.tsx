import type { ReactNode } from 'react'
import { Navigate, Route, Routes, useLocation } from 'react-router-dom'
import AppLayout from './layout/AppLayout'
import { useAuth } from './auth/AuthContext'
import { HOSTING, P } from './lib/permissions'
import { Loading } from './components/ui'
import Home from './pages/Home'
import Search from './pages/Search'
import Spaces from './pages/Spaces'
import SpaceDetail from './pages/SpaceDetail'
import Checkout from './pages/Checkout'
import Dashboard from './pages/Dashboard'
import MyBookings from './pages/MyBookings'
import CalendarPage from './pages/CalendarPage'
import Analytics from './pages/Analytics'
import HostSpaces from './pages/host/HostSpaces'
import SpaceForm from './pages/host/SpaceForm'
import HostLocations from './pages/host/HostLocations'
import HostBookings from './pages/host/HostBookings'
import Users from './pages/admin/Users'
import AuditLog from './pages/admin/AuditLog'
import Roles from './pages/admin/Roles'
import Products from './pages/inventory/Products'
import Categories from './pages/inventory/Categories'
import Warehouses from './pages/inventory/Warehouses'
import WarehouseDetail from './pages/inventory/WarehouseDetail'
import Stock from './pages/inventory/Stock'
import Movements from './pages/inventory/Movements'
import Adjustments from './pages/inventory/Adjustments'
import Transfers from './pages/inventory/Transfers'
import { CountSheet, Counts } from './pages/inventory/Counts'
import Suppliers from './pages/inbound/Suppliers'
import PurchaseOrders from './pages/inbound/PurchaseOrders'
import PoEditor from './pages/inbound/PoEditor'
import PoDetail from './pages/inbound/PoDetail'
import Receipts from './pages/inbound/Receipts'
import InboundShipments from './pages/inbound/InboundShipments'
import Login from './pages/Login'
import Register from './pages/Register'
import Placeholder from './pages/Placeholder'

// Route guard: like a protected-route wrapper in any React app. The API enforces the same rules
// server-side; this only keeps users away from pages that would fail anyway.
function RequireAuth({ perms, children }: { perms?: string[]; children: ReactNode }) {
  const { user, loading, can } = useAuth()
  const location = useLocation()
  if (loading) return <Loading />
  if (!user) return <Navigate to={`/login?next=${encodeURIComponent(location.pathname + location.search)}`} replace />
  if (perms && !can(...perms)) return <Placeholder title="Not allowed" message="Your account does not have access to this page." />
  return children
}

export default function App() {
  return (
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route path="/register" element={<Register />} />
      <Route element={<AppLayout />}>
        <Route index element={<Home />} />
        <Route path="search" element={<Search />} />
        <Route path="spaces" element={<Spaces />} />
        <Route path="spaces/:id" element={<SpaceDetail />} />
        <Route path="calendar" element={<CalendarPage />} />
        <Route path="dashboard" element={<RequireAuth><Dashboard /></RequireAuth>} />
        <Route path="checkout/:id" element={<RequireAuth><Checkout /></RequireAuth>} />
        <Route path="bookings" element={<RequireAuth><MyBookings /></RequireAuth>} />
        <Route path="host/spaces" element={<RequireAuth perms={HOSTING}><HostSpaces /></RequireAuth>} />
        <Route path="host/spaces/new" element={<RequireAuth perms={HOSTING}><SpaceForm /></RequireAuth>} />
        <Route path="host/spaces/:id/edit" element={<RequireAuth perms={HOSTING}><SpaceForm /></RequireAuth>} />
        <Route path="host/locations" element={<RequireAuth perms={HOSTING}><HostLocations /></RequireAuth>} />
        <Route path="host/bookings" element={<RequireAuth perms={HOSTING}><HostBookings /></RequireAuth>} />
        <Route path="analytics" element={<RequireAuth perms={HOSTING}><Analytics /></RequireAuth>} />
        <Route path="inventory/products" element={<RequireAuth perms={[P.ProductsView]}><Products /></RequireAuth>} />
        <Route path="inventory/stock" element={<RequireAuth perms={[P.InventoryView]}><Stock /></RequireAuth>} />
        <Route path="inventory/movements" element={<RequireAuth perms={[P.InventoryView]}><Movements /></RequireAuth>} />
        <Route path="inventory/adjustments" element={<RequireAuth perms={[P.InventoryView]}><Adjustments /></RequireAuth>} />
        <Route path="inventory/transfers" element={<RequireAuth perms={[P.InventoryView]}><Transfers /></RequireAuth>} />
        <Route path="inventory/counts" element={<RequireAuth perms={[P.InventoryView]}><Counts /></RequireAuth>} />
        <Route path="inventory/counts/:id" element={<RequireAuth perms={[P.InventoryView]}><CountSheet /></RequireAuth>} />
        <Route path="inventory/categories" element={<RequireAuth perms={[P.ProductsView]}><Categories /></RequireAuth>} />
        <Route path="inbound/suppliers" element={<RequireAuth perms={[P.SuppliersManage, P.PurchaseView]}><Suppliers /></RequireAuth>} />
        <Route path="inbound/purchase-orders" element={<RequireAuth perms={[P.PurchaseView]}><PurchaseOrders /></RequireAuth>} />
        <Route path="inbound/purchase-orders/new" element={<RequireAuth perms={[P.PurchaseCreate]}><PoEditor /></RequireAuth>} />
        <Route path="inbound/purchase-orders/:id" element={<RequireAuth perms={[P.PurchaseView, P.GoodsReceiptCreate]}><PoDetail /></RequireAuth>} />
        <Route path="inbound/purchase-orders/:id/edit" element={<RequireAuth perms={[P.PurchaseCreate]}><PoEditor /></RequireAuth>} />
        <Route path="inbound/receipts" element={<RequireAuth perms={[P.PurchaseView, P.GoodsReceiptCreate]}><Receipts /></RequireAuth>} />
        <Route path="inbound/shipments" element={<RequireAuth perms={[P.ShipmentView, P.PurchaseView]}><InboundShipments /></RequireAuth>} />
        <Route path="warehouses" element={<RequireAuth perms={[P.WarehouseView]}><Warehouses /></RequireAuth>} />
        <Route path="warehouses/:id" element={<RequireAuth perms={[P.WarehouseView]}><WarehouseDetail /></RequireAuth>} />
        <Route path="admin/users" element={<RequireAuth perms={[P.UsersManage]}><Users /></RequireAuth>} />
        <Route path="admin/roles" element={<RequireAuth perms={[P.RolesManage, P.UsersManage]}><Roles /></RequireAuth>} />
        <Route path="admin/audit" element={<RequireAuth perms={[P.AuditView]}><AuditLog /></RequireAuth>} />
        <Route path="*" element={<Placeholder title="Page not found" message="The page you are looking for does not exist." />} />
      </Route>
    </Routes>
  )
}
