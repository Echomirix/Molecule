/* 教室呼叫 C 端 Service Worker:离线壳 + 缓存静态资源 */
const CACHE = 'call-system-v1';

self.addEventListener('install', (event) => {
    self.skipWaiting();
});

self.addEventListener('activate', (event) => {
    event.waitUntil(
        caches.keys().then((keys) => Promise.all(keys.filter((k) => k !== CACHE).map((k) => caches.delete(k)))),
    );
    self.clients.claim();
});

// 网络优先,失败时回退缓存(不缓存 API,只缓存静态资源壳)
self.addEventListener('fetch', (event) => {
    const url = new URL(event.request.url);
    if (url.pathname.startsWith('/api') || url.pathname.startsWith('/ws')) return;

    event.respondWith(
        fetch(event.request)
            .then((res) => {
                const copy = res.clone();
                caches.open(CACHE).then((cache) => cache.put(event.request, copy));
                return res;
            })
            .catch(() => caches.match(event.request).then((hit) => hit || caches.match('/'))),
    );
});
