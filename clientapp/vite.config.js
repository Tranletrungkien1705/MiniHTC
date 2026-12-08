import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// SPA build ra thẳng ../wwwroot để ASP.NET serve tĩnh (100% Pure React SPA, emptyOutDir=false giữ JSON schemas & parity-meta.json).
export default defineConfig({
  plugins: [react()],
  base: '/',
  build: {
    outDir: '../wwwroot',
    emptyOutDir: false,
    assetsDir: 'assets'
  },
  server: {
    proxy: { '/api': 'http://127.0.0.1:8199' }
  }
})
