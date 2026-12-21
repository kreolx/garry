const CONTENT_CACHE_PREFIX = 'hogsmeade-content-';
const CONTENT_CACHE = `${CONTENT_CACHE_PREFIX}v1`;

self.addEventListener('install', (event) => {
  event.waitUntil(self.skipWaiting());
});

self.addEventListener('activate', (event) => {
  event.waitUntil(Promise.all([
    self.clients.claim(),
    caches.keys().then((keys) => Promise.all(
      keys.filter((key) => key.startsWith(CONTENT_CACHE_PREFIX) && key !== CONTENT_CACHE)
        .map((key) => caches.delete(key)),
    )),
  ]));
});

self.addEventListener('fetch', (event) => {
  const request = event.request;
  if (request.method !== 'GET') return;
  const url = new URL(request.url);
  const versionedImage = url.origin === self.location.origin
    && /^\/(hero|npc|enemies)\//.test(url.pathname)
    && url.searchParams.has('v');
  if (!versionedImage) return;

  event.respondWith(caches.open(CONTENT_CACHE).then(async (cache) => {
    const cached = await cache.match(request);
    if (cached) return cached;
    const response = await fetch(request);
    if (response.ok) await cache.put(request, response.clone());
    return response;
  }));
});
