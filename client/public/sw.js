/* 教室呼叫 C 端 Service Worker:离线壳 + 缓存静态资源 */
const CACHE = 'molecule-v1';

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
    // Cache API 只接受 GET,且不接受非 http(s) 的 scheme;
    // 不加这两道判断,cache.put 会抛 "Request method 'POST' is unsupported"
    // 与 "Request scheme 'chrome-extension' is unsupported" 之类的错误刷满控制台 ——
    // 那些异常不影响页面,但会淹没真正的问题。
    if (event.request.method !== 'GET') return;

    const url = new URL(event.request.url);
    if (url.protocol !== 'http:' && url.protocol !== 'https:') return;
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
