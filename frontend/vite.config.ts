import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Geliştirme sırasında /api/v2 Java API'ye (v2), diğer /api istekleri .NET API'ye yönlendirilir (CORS gerekmez).
export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api/v2': 'http://localhost:8080',
      '/api': 'http://localhost:5080',
    },
  },
})
