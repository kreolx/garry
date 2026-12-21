import { defineConfig } from 'vitest/config';
import type { Plugin } from 'vite';

const rulesRoute: Plugin = {
  name: 'rules-route',
  configureServer(server) {
    server.middlewares.use((request, _response, next) => {
      if (request.url === '/rules' || request.url?.startsWith('/rules?')) {
        request.url = request.url.replace('/rules', '/rules/index.html');
      }
      next();
    });
  },
  configurePreviewServer(server) {
    server.middlewares.use((request, _response, next) => {
      if (request.url === '/rules' || request.url?.startsWith('/rules?')) {
        request.url = request.url.replace('/rules', '/rules/index.html');
      }
      next();
    });
  },
};

const serverTarget = process.env.HOGSMEADE_SERVER_URL ?? 'http://localhost:8080';
const cdnBaseUrl = (process.env.VITE_CDN_URL ?? '').trim().replace(/\/+$/, '');

const originManifest: Plugin = {
  name: 'origin-manifest',
  transformIndexHtml: {
    order: 'post',
    handler(html) {
      return cdnBaseUrl
        ? html.replace(`href="${cdnBaseUrl}/manifest.webmanifest"`, 'href="/manifest.webmanifest"')
        : html;
    },
  },
};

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
  base: cdnBaseUrl ? `${cdnBaseUrl}/` : '/',
  plugins: [rulesRoute, originManifest],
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
    rollupOptions: {
      output: {
        manualChunks: {
          phaser: ['phaser'],
        },
      },
    },
  },
  test: {
    environment: 'node',
    include: ['src/**/*.test.ts'],
    restoreMocks: true,
  },
});
