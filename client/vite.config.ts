import { defineConfig } from 'vitest/config';

const serverTarget = process.env.HOGSMEADE_SERVER_URL ?? 'http://localhost:8080';
const proxy = {
  '/api': {
    target: serverTarget,
    changeOrigin: false,
  },
  '/ws': {
    target: serverTarget,
    ws: true,
    changeOrigin: false,
  },
};

export default defineConfig({
  server: {
    port: 5173,
    proxy,
  },
  preview: {
    port: 4173,
    proxy,
  },
  build: {
    target: 'es2022',
    chunkSizeWarningLimit: 2000,
  },
  test: {
    environment: 'node',
    include: ['src/**/*.test.ts'],
    restoreMocks: true,
  },
});
