import { useState } from 'react'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api, errorMessage } from '../../api/client'
import type { Paged, Role, User } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { useToast } from '../../components/Toast'
import { Badge, Card, ErrorState, Input, Loading, PageHeader, Pagination, Select } from '../../components/ui'

export default function Users() {
  const { user: me } = useAuth()
  const qc = useQueryClient()
  const toast = useToast()
  const [search, setSearch] = useState('')
  const [role, setRole] = useState<Role | ''>('')
  const [page, setPage] = useState(1)

  const data = useQuery({
    queryKey: ['users', search, role, page],
    queryFn: async () => (await api.get<Paged<User>>('/users', { params: { search: search || undefined, role: role || undefined, page, pageSize: 20 } })).data,
    placeholderData: keepPreviousData,
  })
  const update = useMutation({
    mutationFn: (u: { id: string; role: Role; isActive: boolean }) => api.put(`/users/${u.id}`, { role: u.role, isActive: u.isActive }),
    onSuccess: () => { toast('User updated'); qc.invalidateQueries({ queryKey: ['users'] }) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader title="Users" subtitle={data.data ? `${data.data.totalCount} accounts` : undefined} />
      <div className="mb-4 grid gap-3 sm:grid-cols-[1fr_200px]">
        <Input label="Search" placeholder="Name or email" value={search} onChange={(e) => { setSearch(e.target.value); setPage(1) }} />
        <Select label="Role" value={role} onChange={(e) => { setRole(e.target.value as Role | ''); setPage(1) }}>
          <option value="">All roles</option><option>Member</option><option>Host</option><option>Admin</option>
        </Select>
      </div>
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data && (
        <Card className="overflow-x-auto">
          <table className="w-full min-w-[640px] text-sm">
            <thead className="bg-slate-50 text-left text-xs uppercase tracking-wide text-slate-500">
              <tr><th className="px-4 py-3">Name</th><th className="px-4 py-3">Joined</th><th className="px-4 py-3">Role</th><th className="px-4 py-3">Status</th></tr>
            </thead>
            <tbody className={`divide-y divide-slate-100 ${data.isPlaceholderData ? 'opacity-60' : ''}`}>
              {data.data.items.map((u) => (
                <tr key={u.id}>
                  <td className="px-4 py-3"><p className="font-medium text-slate-900">{u.fullName}</p><p className="text-xs text-slate-500">{u.email}</p></td>
                  <td className="px-4 py-3 text-slate-600">{new Date(u.createdAtUtc).toLocaleDateString('en-IN')}</td>
                  <td className="px-4 py-3">
                    <select aria-label={`Role for ${u.fullName}`} value={u.role} disabled={u.id === me?.id || update.isPending}
                      onChange={(e) => update.mutate({ id: u.id, role: e.target.value as Role, isActive: u.isActive })}
                      className="rounded-lg border border-slate-300 px-2 py-1 text-sm">
                      <option>Member</option><option>Host</option><option>Admin</option>
                    </select>
                  </td>
                  <td className="px-4 py-3">
                    <div className="flex items-center gap-3">
                      <Badge tone={u.isActive ? 'green' : 'red'}>{u.isActive ? 'Active' : 'Disabled'}</Badge>
                      {u.id !== me?.id && (
                        <button className="text-sm font-medium text-brand-700 hover:underline" disabled={update.isPending}
                          onClick={() => update.mutate({ id: u.id, role: u.role, isActive: !u.isActive })}>
                          {u.isActive ? 'Disable' : 'Enable'}
                        </button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </Card>
      )}
      {data.data && <Pagination page={page} totalPages={data.data.totalPages} onChange={setPage} />}
    </div>
  )
}
