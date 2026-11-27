import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

declare const process: { env: Record<string, string | undefined> };
const API_TARGET = process.env.CENTRAL_API ?? 'http://127.0.0.1:47831';

export default defineConfig({
  plugins: [react()],
  server: {
    host: '127.0.0.1',
    port: Number(process.env.CENTRAL_WEB_PORT ?? 5173),
    proxy: {
      '/api': {
        target: API_TARGET,
        // A API só aceita Host 127.0.0.1/localhost e Origin igual à própria origem local.
        changeOrigin: true,
        headers: { origin: API_TARGET },
      },
    },
  },
  build: { outDir: 'dist', sourcemap: false },
  test: {
    environment: 'jsdom',
    globals: true,
    css: false,
    include: ['src/**/*.test.{ts,tsx}'],
  },
});
