import { defineConfig } from 'vitest/config';
import type { Plugin } from 'vite';

const staticContentPages = ['rules', 'faq', 'blog'] as const;

function rewriteStaticContentUrl(url: string | undefined): string | undefined {
  if (!url) return url;
  const queryIndex = url.indexOf('?');
  const pathname = queryIndex === -1 ? url : url.slice(0, queryIndex);
  const query = queryIndex === -1 ? '' : url.slice(queryIndex);
  for (const page of staticContentPages) {
    if (pathname === `/${page}` || pathname === `/${page}/`) {
      return `/${page}/index.html${query}`;
    }
  }
  return url;
}

const staticContentRoute: Plugin = {
  name: 'static-content-route',
  configureServer(server) {
    server.middlewares.use((request, _response, next) => {
      request.url = rewriteStaticContentUrl(request.url);
      next();
    });
  },
  configurePreviewServer(server) {
    server.middlewares.use((request, _response, next) => {
      request.url = rewriteStaticContentUrl(request.url);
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
  plugins: [staticContentRoute, originManifest],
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
