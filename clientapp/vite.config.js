import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// SPA build ra tháº³ng ../wwwroot Ä‘á»ƒ ASP.NET serve tÄ©nh (100% Pure React SPA, emptyOutDir=false giá»¯ JSON schemas & parity-meta.json).
export default defineConfig({
  plugins: [react()],
  base: '/',
  build: {
    sourcemap: false,
    outDir: '../wwwroot',
    emptyOutDir: false,
    assetsDir: 'assets'
  },
  server: {
    proxy: { '/api': 'http://127.0.0.1:8199' }
  }
})
