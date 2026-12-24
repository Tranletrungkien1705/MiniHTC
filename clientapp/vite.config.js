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
    assetsDir: 'assets',
    rollupOptions: {
      output: {
        manualChunks(id) {
          const p = id.replace(/\\/g, '/');
          if (p.includes('/node_modules/three/')) return 'three';
          if (p.includes('/node_modules/')) {
            if (
              p.includes('/node_modules/react/') ||
              p.includes('/node_modules/react-dom/') ||
              p.includes('/node_modules/react-router') ||
              p.includes('/node_modules/scheduler/') ||
              p.includes('/node_modules/@remix-run/')
            ) {
              return 'vendor-react';
            }
            if (p.includes('/node_modules/lucide-react/')) return 'vendor-icons';
            if (
              p.includes('/node_modules/xlsx/') ||
              p.includes('/node_modules/exceljs/') ||
              p.includes('/node_modules/file-saver/')
            ) {
              return 'vendor-xlsx';
            }
            if (
              p.includes('/node_modules/jspdf/') ||
              p.includes('/node_modules/html2canvas/') ||
              p.includes('/node_modules/pdfjs-dist/')
            ) {
              return 'vendor-pdf';
            }
            if (
              p.includes('/node_modules/recharts/') ||
              p.includes('/node_modules/chart.js/') ||
              p.includes('/node_modules/d3')
            ) {
              return 'vendor-charts';
            }
            if (p.includes('/node_modules/leaflet/')) return 'vendor-maps';
            if (p.includes('/node_modules/@microsoft/signalr/')) return 'vendor-signalr';
            if (p.includes('vinacore-ui-kit') || p.includes('@vinacore/ui-kit')) return 'vendor-vinacore-ui';
            return 'vendor-misc';
          }
          if (p.includes('/vinacore-ui/')) return 'vendor-vinacore-ui';
          if (p.includes('/src/data/')) return 'app-data';
          if (p.includes('/src/components/sourcing/')) return 'app-sourcing';
          if (p.includes('/src/pages/')) return 'app-pages';
        }
      }
    }
  },
  server: {
    proxy: { '/api': 'http://127.0.0.1:8199' }
  }
})
