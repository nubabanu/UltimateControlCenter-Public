import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';

export default defineConfig({
  plugins: [
    vue(),
    {
      name: 'ucc-edition',
      generateBundle() {
        this.emitFile({ type: 'asset', fileName: 'ucc-edition.txt', source: 'Standard' });
      }
    }
  ],
  base: './',
  server: {
    host: '127.0.0.1',
    port: Number(process.env.UCC_DEV_VITE_PORT || 5173),
    strictPort: true,
    proxy: {
      '/api': {
        target: process.env.UCC_API_BASE || 'http://127.0.0.1:5055',
        changeOrigin: false,
        ws: true
      }
    }
  },
  build: {
    outDir: '../src/wwwroot',
    emptyOutDir: true,
    target: 'esnext',
    cssMinify: 'lightningcss',
    chunkSizeWarningLimit: 750,
    rolldownOptions: {
      output: {
        codeSplitting: {
          groups: [
            { name: 'vendor-zrender', test: /node_modules[\\/]zrender[\\/]/, priority: 40 },
            { name: 'vendor-echarts', test: /node_modules[\\/]echarts[\\/]/, priority: 35 },
            { name: 'vendor-livekit', test: /node_modules[\\/]livekit-client[\\/]/, priority: 30 },
            { name: 'vendor-vue', test: /node_modules[\\/](?:@vue|vue)[\\/]/, priority: 25 }
          ]
        }
      }
    }
  }
});
