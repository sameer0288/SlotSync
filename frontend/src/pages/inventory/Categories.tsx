import { useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Plus } from 'lucide-react'
import { api, errorMessage } from '../../api/client'
import { useProductCategories } from '../../api/hooks'
import type { ProductCategory } from '../../api/types'
import { useAuth } from '../../auth/AuthContext'
import { P } from '../../lib/permissions'
import { useToast } from '../../components/Toast'
import { Button, Card, EmptyState, ErrorState, Input, Loading, Modal, PageHeader } from '../../components/ui'

export default function Categories() {
  const { can } = useAuth()
  const data = useProductCategories()
  const [editing, setEditing] = useState<ProductCategory | 'new' | null>(null)

  return (
    <div className="mx-auto max-w-6xl">
      <PageHeader
        title="Categories"
        subtitle="Group products for filtering, reports and stock alerts."
        actions={can(P.ProductsManage) && <Button onClick={() => setEditing('new')}><Plus className="size-4" /> Add category</Button>}
      />
      {data.isPending && <Loading />}
      {data.isError && <ErrorState message={errorMessage(data.error)} />}
      {data.data?.length === 0 && <EmptyState title="No categories yet" />}
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
        {data.data?.map((c) => (
          <Card key={c.id} className="flex items-start justify-between gap-3 p-4">
            <div className="min-w-0">
              <Link to={`/inventory/products?categoryId=${c.id}`} className="font-medium text-slate-900 hover:text-brand-700">{c.name}</Link>
              <p className="text-sm text-slate-500">{c.productCount} active products</p>
              {c.description && <p className="mt-1 text-xs text-slate-500">{c.description}</p>}
            </div>
            {can(P.ProductsManage) && <Button variant="ghost" className="px-2.5 py-1.5" onClick={() => setEditing(c)}>Edit</Button>}
          </Card>
        ))}
      </div>
      <Modal open={!!editing} onClose={() => setEditing(null)} title={editing === 'new' ? 'Add category' : 'Edit category'}>
        {editing && <CategoryForm category={editing === 'new' ? null : editing} onDone={() => setEditing(null)} />}
      </Modal>
    </div>
  )
}

function CategoryForm({ category, onDone }: { category: ProductCategory | null; onDone: () => void }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [name, setName] = useState(category?.name ?? '')
  const [description, setDescription] = useState(category?.description ?? '')
  const save = useMutation({
    mutationFn: () => {
      const body = { name, description: description || null }
      return category ? api.put(`/product-categories/${category.id}`, body) : api.post('/product-categories', body)
    },
    onSuccess: () => { toast('Category saved'); qc.invalidateQueries({ queryKey: ['product-categories'] }); onDone() },
    onError: (e) => toast(errorMessage(e), 'error'),
  })
  return (
    <form onSubmit={(e: FormEvent) => { e.preventDefault(); save.mutate() }} className="space-y-3">
      <Input label="Name" required minLength={2} maxLength={80} value={name} onChange={(e) => setName(e.target.value)} />
      <Input label="Description" maxLength={300} value={description} onChange={(e) => setDescription(e.target.value)} />
      <div className="flex justify-end gap-2 pt-2">
        <Button type="button" variant="secondary" onClick={onDone}>Cancel</Button>
        <Button type="submit" loading={save.isPending}>Save</Button>
      </div>
    </form>
  )
}
