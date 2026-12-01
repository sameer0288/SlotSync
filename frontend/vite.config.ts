import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'
import { defineConfig } from 'vite'

export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Forward /api calls to the ASP.NET Core API during development (avoids CORS in dev).
  server: { proxy: { '/api': 'http://localhost:5000' } },
})
