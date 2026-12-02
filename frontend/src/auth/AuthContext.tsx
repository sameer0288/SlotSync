import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { api, tokenStore } from '../api/client'
import type { AuthResponse, Me } from '../api/types'

interface AuthState {
  user: Me | null
  loading: boolean
  login: (email: string, password: string) => Promise<Me>
  register: (fullName: string, email: string, password: string, isHost: boolean) => Promise<Me>
  logout: () => void
  /** true if the user holds ANY of the given permission codes */
  can: (...permissions: string[]) => boolean
}

const AuthContext = createContext<AuthState | null>(null)

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<Me | null>(null)
  const [loading, setLoading] = useState(!!tokenStore.get())
  const queryClient = useQueryClient()

  const logout = useCallback(() => {
    tokenStore.clear() // JWT logout = forget the token; it simply expires on its own
    setUser(null)
    queryClient.clear()
  }, [queryClient])

  // On page load, turn a stored token back into a user (or discard it if expired).
  useEffect(() => {
    if (!tokenStore.get()) return
    api.get<Me>('/auth/me').then((r) => setUser(r.data)).catch(() => tokenStore.clear()).finally(() => setLoading(false))
  }, [])

  useEffect(() => {
    const onLogout = () => setUser(null)
    window.addEventListener('slotsync:logout', onLogout)
    return () => window.removeEventListener('slotsync:logout', onLogout)
  }, [])

  const accept = (r: AuthResponse) => {
    tokenStore.set(r.accessToken)
    queryClient.clear()
    setUser(r.user)
    return r.user
  }

  const value: AuthState = {
    user,
    loading,
    logout,
    login: async (email, password) => accept((await api.post<AuthResponse>('/auth/login', { email, password })).data),
    register: async (fullName, email, password, isHost) =>
      accept((await api.post<AuthResponse>('/auth/register', { fullName, email, password, isHost })).data),
    can: (...permissions) => !!user && permissions.some((p) => user.permissions.includes(p)),
  }
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

// eslint-disable-next-line react-refresh/only-export-components
export function useAuth() {
  const ctx = useContext(AuthContext)
  if (!ctx) throw new Error('useAuth must be used inside <AuthProvider>')
  return ctx
}
