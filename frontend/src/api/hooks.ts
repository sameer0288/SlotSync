import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useLocation, useNavigate } from 'react-router-dom'
import { api, errorMessage, isConflict } from './client'
import type { Booking, Category, City, ProductCategory, RoleInfo, Warehouse, WarehouseLocation } from './types'
import { useAuth } from '../auth/AuthContext'
import { useToast } from '../components/Toast'

// Reference data changes rarely: cache for 10 minutes so every page doesn't refetch it.
export const useCities = () =>
  useQuery({ queryKey: ['cities'], queryFn: async () => (await api.get<City[]>('/cities')).data, staleTime: 600_000 })

export const useCategories = () =>
  useQuery({ queryKey: ['categories'], queryFn: async () => (await api.get<Category[]>('/categories')).data, staleTime: 600_000 })

export const useRoles = () =>
  useQuery({ queryKey: ['roles'], queryFn: async () => (await api.get<RoleInfo[]>('/roles')).data, staleTime: 60_000 })

export const useProductCategories = () =>
  useQuery({ queryKey: ['product-categories'], queryFn: async () => (await api.get<ProductCategory[]>('/product-categories')).data, staleTime: 300_000 })

export const useWarehouses = (includeInactive = false) =>
  useQuery({ queryKey: ['warehouses', includeInactive], queryFn: async () => (await api.get<Warehouse[]>('/warehouses', { params: { includeInactive } })).data })

export const useLocations = (warehouseId: number) =>
  useQuery({
    queryKey: ['locations', warehouseId],
    queryFn: async () => (await api.get<WarehouseLocation[]>(`/warehouses/${warehouseId}/locations`)).data.filter((l) => l.isActive),
    enabled: warehouseId > 0,
  })

// Reserve a slot: creates a Pending booking (15-minute hold) and goes to checkout.
export function useBookSlot() {
  const { user } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const toast = useToast()
  const qc = useQueryClient()

  const mutation = useMutation({
    mutationFn: async (b: { resourceId: number; startUtc: string; endUtc: string; attendees: number; purpose?: string }) =>
      (await api.post<Booking>('/bookings', b)).data,
    onSuccess: (booking) => navigate(`/checkout/${booking.id}`),
    onError: (e) => {
      toast(isConflict(e) ? `Just taken: ${errorMessage(e)}` : errorMessage(e), 'error')
      qc.invalidateQueries({ queryKey: ['availability'] }) // refresh so the taken slot disappears
    },
  })

  return {
    ...mutation,
    book: (b: Parameters<typeof mutation.mutate>[0]) => {
      if (!user) {
        toast('Sign in to book this space', 'info')
        navigate(`/login?next=${encodeURIComponent(location.pathname + location.search)}`)
        return
      }
      mutation.mutate(b)
    },
  }
}
