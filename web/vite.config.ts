import { defineConfig } from 'vite'
const apiTarget = process.env.API_PROXY_TARGET ?? 'http://localhost:8080'
export default defineConfig({
  server: { proxy: { '/api': apiTarget, '/health': apiTarget } },
  preview: { proxy: { '/api': apiTarget, '/health': apiTarget } },
})
