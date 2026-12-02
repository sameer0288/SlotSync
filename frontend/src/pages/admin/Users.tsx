import { useState } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { Paged, RoleInfo, User, Warehouse } from '../../api/types'
import { useRoles, useWarehouses } from '../../api/hooks'
import { P } from '../../lib/permissions'
import { useAuth } from '../../auth/AuthContext'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, ErrorState, Input, Loading, Modal, PageHeader, Pagination, Select } from '../../components/ui'

export default function Users() {
  const { user: me, can } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const roles = useRoles()
  const [search, setSearch] = useState('')
  const [role, setRole] = useState('')
  const [page, setPage] = useState(1)
  const [editing, setEditing] = useState<User | null>(null)
  const [scoping, setScoping] = useState<User | null>(null)
  const warehouses = useWarehouses(true)
  const whCode = (id: number) => warehouses.data?.find((w) => w.id === id)?.code ?? `#${id}`

  const data = useQuery({
    queryKey: ['users', search, role, page],
    queryFn: async () => (await api.get<Paged<User>>('/users', { params: { search: search || undefined, role: role || undefined, page, pageSize: 20 } })).data,
    placeholderData: keepPreviousData,
  })
  const setStatus = useMutation({
    mutationFn: (u: User) => api.put(`/users/${u.id}/status`, { isActive: !u.isActive }),
    onSuccess: () => { toast('User updated'); qc.invalidateQueries({ queryKey: ['users'] }) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="Users" subtitle={data.data ? `${data.data.totalCount} accounts` : undefined} />
      <div className="mb-4 grid gap-3 sm:grid-cols-[1fr_240px]">
        <Input label="Search" placeholder="Name or email" value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
        <Select label="Role" value={role} onChange={(e) => { setRole(e.target.value); setPage(1) }}>
          <option value="">All roles</option>
          {roles.data?.map((r) => <option key={r.id} value={r.name}>{r.name}</option>)}
        </Select>
      </div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data && (
        <Card className="overflow-x-auto">
          <table className="w-full min-w-[720px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">Name</th><th className="px-4 py-3">Roles</th><th className="px-4 py-3">Joined</th><th className="px-4 py-3">Status</th><th className="px-4 py-3" /></tr>
            </thead>
            <tbody className={`divide-y divide-slate-100 ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
              {data.data.items.map((u) => {
                const self = u.id === me?.id
                return (
                  <tr key={u.id}>
                    <td className="px-4 py-3"><p className="font-medium text-slate-900">{u.fullName}{self && <span className="ml-2 text-xs font-normal text-slate-400">(you)</span>}</p><p className="text-xs text-slate-500">{u.email}</p></td>
                    <td className="px-4 py-3">
                      <div className="flex flex-wrap gap-1">{u.roles.map((r) => <Badge key={r} tone="blue">{r}</Badge>)}</div>
                      {u.warehouseIds.length > 0 && <p className="mt-1 font-mono text-[11px] text-slate-500">{u.warehouseIds.map(whCode).join(' · ')}</p>}
                    </td>
                    <td className="px-4 py-3 text-slate-600">{new Date(u.createdAtUtc).toLocaleDateString('en-IN')}</td>
                    <td className="px-4 py-3"><Badge tone={u.isActive ? 'green' : 'red'}>{u.isActive ? 'Active' : 'Disabled'}</Badge></td>
                    <td className="px-4 py-3 text-right">
                      {!self && (
                        <div className="flex justify-end gap-1">
                          <Button variant="ghost" className="px-2.5 py-1.5" onClick={() => setEditing(u)}>Roles</Button>
                          {can(P.WarehouseView) && <Button variant="ghost" className="px-2.5 py-1.5" onClick={() => setScoping(u)}>Warehouses</Button>}
                          <Button variant="ghost" className="px-2.5 py-1.5" disabled={setStatus.isPending} onClick={() => setStatus.mutate(u)}>
                            {u.isActive ? 'Disable' : 'Enable'}
                          </Button>
                        </div>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
      <Modal open={!!editing} onClose={() => setEditing(null)} title={`Roles for ${editing?.fullName ?? ''}`}>
        {editing && roles.data && <RoleEditor user={editing} roles={roles.data} onDone={() => setEditing(null)} />}
      </Modal>
      <Modal open={!!scoping} onClose={() => setScoping(null)} title={`Warehouses for ${scoping?.fullName ?? ''}`}>
        {scoping && warehouses.data && <WarehouseEditor user={scoping} warehouses={warehouses.data} onDone={() => setScoping(null)} />}
      </Modal>
    </div>
  )
}

function RoleEditor({ user, roles, onDone }: { user: User; roles: RoleInfo[]; onDone: () => void }) {
  const { can } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [selected, setSelected] = useState(() => roles.filter((r) => user.roles.includes(r.name)).map((r) => r.id))
  const save = useMutation({
    mutationFn: () => api.put(`/users/${user.id}/roles`, { roleIds: selected }),
    onSuccess: () => { toast('Roles updated'); qc.invalidateQueries({ queryKey: ['users'] }); qc.invalidateQueries({ queryKey: ['roles'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <div>
      <p className="text-sm text-slate-600">A user gets every permission of every role they hold. You can only grant roles whose permissions you have yourself.</p>
      <div className="mt-4 max-h-80 space-y-1 overflow-y-auto pr-1">
        {roles.map((r) => {
          const grantable = r.permissions.every((p) => can(p))
          const checked = selected.includes(r.id)
          return (
            <label key={r.id} className={`flex items-start gap-3 rounded-lg border px-3 py-2 ${checked ? 'border-brand-600 bg-brand-50' : 'border-slate-200'} ${grantable ? 'cursor-pointer' : 'opacity-50'}`}>
              <input type="checkbox" className="mt-0.5 size-4 accent-brand-600" disabled={!grantable} checked={checked}
                onChange={(e) => setSelected(e.target.checked ? [...selected, r.id] : selected.filter((x) => x !== r.id))} />
              <span>
                <span className="block text-sm font-medium text-slate-900">{r.name}</span>
                <span className="block text-xs text-slate-500">{r.description ?? `${r.permissions.length} permissions`}{!grantable && ' · includes permissions you don’t have'}</span>
              </span>
            </label>
          )
        })}
      </div>
      <div className="mt-5 flex justify-end gap-2">
        <Button variant="secondary" onClick={onDone}>Cancel</Button>
        <Button loading={save.isPending} disabled={selected.length === 0} onClick={() => save.mutate()}>Save roles</Button>
      </div>
    </div>
  )
}

// Scope for roles without "warehouse.all" (Warehouse Manager, Inventory Manager, Staff): they only work in these.
function WarehouseEditor({ user, warehouses, onDone }: { user: User; warehouses: Warehouse[]; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [selected, setSelected] = useState<number[]>(user.warehouseIds)
  const save = useMutation({
    mutationFn: () => api.put(`/users/${user.id}/warehouses`, { warehouseIds: selected }),
    onSuccess: () => { toast('Warehouse access updated'); qc.invalidateQueries({ queryKey: ['users'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <div>
      <p className="text-sm text-slate-600">
        Applies to roles limited to assigned warehouses (Warehouse Manager, Inventory Manager, Staff). Roles with access to all warehouses ignore this list.
      </p>
      <div className="mt-4 space-y-1">
        {warehouses.map((w) => {
          const on = selected.includes(w.id)
          return (
            <label key={w.id} className={`flex cursor-pointer items-center gap-3 rounded-lg border px-3 py-2 ${on ? 'border-brand-600 bg-brand-50' : 'border-slate-200'}`}>
              <input type="checkbox" className="size-4 accent-brand-600" checked={on}
                onChange={(e) => setSelected(e.target.checked ? [...selected, w.id] : selected.filter((x) => x !== w.id))} />
              <span className="text-sm"><span className="font-mono text-slate-500">{w.code}</span> <span className="font-medium text-slate-900">{w.name}</span></span>
            </label>
          )
        })}
      </div>
      <div className="mt-5 flex justify-end gap-2">
        <Button variant="secondary" onClick={onDone}>Cancel</Button>
        <Button loading={save.isPending} onClick={() => save.mutate()}>Save</Button>
      </div>
    </div>
  )
}
