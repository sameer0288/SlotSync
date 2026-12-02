import { useMemo, useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Lock } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import type { Permission, RoleInfo } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { useToast } from '../../components/Toast'
import { Badge, Button, Card, ErrorState, Input, Loading, Modal, PageHeader } from '../../components/ui'
import { useRoles } from '../../api/hooks'

const usePermissions = () =>
  useQuery({ queryKey: ['permissions'], queryFn: async () => (await api.get<Permission[]>('/permissions')).data, staleTime: 600_000 })

function byModule(perms: Permission[]) {
  const groups = new Map<string, Permission[]>()
  for (const p of perms) groups.set(p.module, [...(groups.get(p.module) ?? []), p])
  return [...groups]
}

type Draft = { id?: number; name: string; description: string; permissions: string[] }

export default function Roles() {
  const { can } = useAuth()
  const roles = useRoles()
  const perms = usePermissions()
  const [selectedId, setSelectedId] = useState<number | null>(null)
  const [draft, setDraft] = useState<Draft | null>(null)
  const canEdit = can(P.RolesManage)

  if (roles.isPending || perms.isPending) return <Loading />
  if (roles.isError || perms.isError) return <ErrorState message={errorMessage(roles.error ?? perms.error)} />

  const selected = roles.data.find((r) => r.id === selectedId) ?? roles.data[0]

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader
        title="Roles & permissions"
        subtitle="Built-in roles are defined by the system. Create custom roles for anything else."
        actions={canEdit && <Button onClick={() => setDraft({ name: '', description: '', permissions: [] })}>New role</Button>}
      />
      <div className="grid gap-6 lg:grid-cols-[320px_1fr]">
        <Card className="h-fit divide-y divide-slate-100">
          {roles.data.map((r) => (
            <button key={r.id} onClick={() => setSelectedId(r.id)}
              className={`flex w-full items-center justify-between gap-3 px-4 py-3 text-left transition ${r.id === selected.id ? 'bg-brand-50' : 'hover:bg-slate-50'}`}>
              <span className="min-w-0">
                <span className="flex items-center gap-1.5 text-sm font-medium text-slate-900">{r.isSystem && <Lock className="size-3.5 text-slate-400" aria-label="Built-in" />}{r.name}</span>
                <span className="block text-xs text-slate-500">{r.userCount} users · {r.permissions.length} permissions</span>
              </span>
            </button>
          ))}
        </Card>

        <Card className="p-5">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div>
              <h2 className="text-lg font-semibold text-slate-900">{selected.name}</h2>
              <p className="text-sm text-slate-500">{selected.description}</p>
            </div>
            <div className="flex items-center gap-2">
              {selected.isSystem ? <Badge>Built-in · read-only</Badge> : canEdit && (
                <>
                  <Button variant="secondary" onClick={() => setDraft({ id: selected.id, name: selected.name, description: selected.description ?? '', permissions: selected.permissions })}>Edit</Button>
                  <DeleteRole role={selected} onDeleted={() => setSelectedId(null)} />
                </>
              )}
            </div>
          </div>
          <PermissionGrid all={perms.data} value={selected.permissions} readOnly />
        </Card>
      </div>

      <Modal open={!!draft} onClose={() => setDraft(null)} title={draft?.id ? 'Edit role' : 'New role'}>
        {draft && <RoleForm draft={draft} all={perms.data} onDone={(id) => { setDraft(null); if (id) setSelectedId(id) }} />}
      </Modal>
    </div>
  )
}

function PermissionGrid({ all, value, readOnly, onChange }: { all: Permission[]; value: string[]; readOnly?: boolean; onChange?: (v: string[]) => void }) {
  const { can } = useAuth()
  const groups = useMemo(() => byModule(all), [all])
  return (
    <div className="mt-5 grid gap-5 sm:grid-cols-2">
      {groups.map(([module, items]) => (
        <fieldset key={module}>
          <legend className="mb-2 text-xs font-semibold uppercase tracking-wider text-slate-400">{module}</legend>
          <div className="space-y-1.5">
            {items.map((p) => {
              const on = value.includes(p.code)
              const grantable = can(p.code)
              return (
                <label key={p.code} className={`flex items-start gap-2 text-sm ${readOnly || !grantable ? '' : 'cursor-pointer'}`} title={!readOnly && !grantable ? 'You can only grant permissions you have' : undefined}>
                  <input type="checkbox" className="mt-0.5 size-4 accent-brand-600" checked={on} disabled={readOnly || !grantable}
                    onChange={(e) => onChange?.(e.target.checked ? [...value, p.code] : value.filter((c) => c !== p.code))} />
                  <span className={on ? 'text-slate-900' : 'text-slate-500'}>
                    {p.description} <code className="ml-1 text-[11px] text-slate-400">{p.code}</code>
                  </span>
                </label>
              )
            })}
          </div>
        </fieldset>
      ))}
    </div>
  )
}

function RoleForm({ draft, all, onDone }: { draft: Draft; all: Permission[]; onDone: (id?: number) => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [d, setD] = useState(draft)
  const save = useMutation({
    mutationFn: async () => {
      const body = { name: d.name, description: d.description || null, permissions: d.permissions }
      return (d.id ? await api.put<RoleInfo>(`/roles/${d.id}`, body) : await api.post<RoleInfo>('/roles', body)).data
    },
    onSuccess: (r) => { toast('Role saved'); qc.invalidateQueries({ queryKey: ['roles'] }); onDone(r.id) },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }}>
      <div className="grid gap-3 sm:grid-cols-2">
        <Input label="Name" required minLength={2} maxLength={60} value={d.name} onChange={(e) => setD({ ...d, name: e.target.value })} />
        <Input label="Description" maxLength={300} value={d.description} onChange={(e) => setD({ ...d, description: e.target.value })} />
      </div>
      <div className="max-h-[50vh] overflow-y-auto pr-1">
        <PermissionGrid all={all} value={d.permissions} onChange={(v) => setD({ ...d, permissions: v })} />
      </div>
      <div className="mt-5 flex items-center justify-between gap-2">
        <span className="text-xs text-slate-500">{d.permissions.length} selected</span>
        <div className="flex gap-2">
          <Button type="button" variant="secondary" onClick={() => onDone()}>Cancel</Button>
          <Button type="submit" loading={save.isPending} disabled={d.permissions.length === 0}>Save role</Button>
        </div>
      </div>
    </form>
  )
}

function DeleteRole({ role, onDeleted }: { role: RoleInfo; onDeleted: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const del = useMutation({
    mutationFn: () => api.delete(`/roles/${role.id}`),
    onSuccess: () => { toast('Role deleted'); qc.invalidateQueries({ queryKey: ['roles'] }); onDeleted() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <Button variant="ghost" className="text-red-600 hover:bg-red-50" loading={del.isPending}
      onClick={() => confirm(`Delete the role "${role.name}"? This cannot be undone.`) && del.mutate()}>
      Delete
    </Button>
  )
}
