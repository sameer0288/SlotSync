import axios, { AxiosError } from 'axios'

const TOKEN_KEY = 'slotsync.token'

// Shortcut: token in localStorage is readable by any script on the page (XSS risk). Upgrade path:
// httpOnly refresh-token cookie + short-lived in-memory access token.
export const tokenStore = {
  get: () => localStorage.getItem(TOKEN_KEY),
  set: (t: string) => localStorage.setItem(TOKEN_KEY, t),
  clear: () => localStorage.removeItem(TOKEN_KEY),
}

export const api = axios.create({ baseURL: import.meta.env.VITE_API_URL ?? '/api' })

api.interceptors.request.use((config) => {
  const token = tokenStore.get()
  if (token) config.headers.Authorization = `Bearer ${token}`
  return config
})

api.interceptors.response.use(
  (r) => r,
  (error: AxiosError) => {
    // Expired/invalid token: drop it and let the app send the user to /login.
    if (error.response?.status === 401 && tokenStore.get() && !error.config?.url?.includes('/auth/login')) {
      tokenStore.clear()
      window.dispatchEvent(new Event('slotsync:logout'))
    }
    return Promise.reject(error)
  },
)

// The API returns RFC 7807 ProblemDetails: { title, detail, errors? }. Turn any failure into one readable sentence.
export function errorMessage(error: unknown): string {
  if (axios.isAxiosError(error)) {
    const data = error.response?.data as { detail?: string; title?: string; errors?: Record<string, string[]> } | undefined
    if (data?.errors) return Object.values(data.errors).flat().join(' ')
    if (data?.detail) return data.detail
    if (error.response?.status === 429) return 'Too many requests. Please wait a minute and try again.'
    if (!error.response) return 'Cannot reach the server. Is the API running?'
    return data?.title ?? `Request failed (${error.response.status})`
  }
  return error instanceof Error ? error.message : 'Something went wrong'
}

export function isConflict(error: unknown) {
  return axios.isAxiosError(error) && error.response?.status === 409
}
