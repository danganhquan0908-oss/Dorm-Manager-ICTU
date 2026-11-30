/* DormFix KTX Progressive Web App Service Worker */
const CACHE_NAME = "dormfix-static-v1";
const STATIC_ASSETS = [
  "/manifest.json",
  "/dormfix-theme.css",
  "/mobile-config.js",
  "/lib/signalr.min.js",
  "/icons/icon-192.png",
  "/icons/icon-512.png",
  "/icons/icon.svg"
];

self.addEventListener("install", (event) => {
  event.waitUntil(
    caches.open(CACHE_NAME)
      .then((cache) => cache.addAll(STATIC_ASSETS).catch(() => {}))
      .then(() => self.skipWaiting())
  );
});

self.addEventListener("activate", (event) => {
  event.waitUntil(
    caches.keys()
      .then((keys) => Promise.all(keys.filter((k) => k !== CACHE_NAME).map((k) => caches.delete(k))))
      .then(() => self.clients.claim())
  );
});

self.addEventListener("fetch", (event) => {
  const req = event.request;
  if (req.method !== "GET") return;

  const url = new URL(req.url);
  if (url.origin !== self.location.origin) return;

  // Never cache live API, SignalR hubs, or error pages
  if (url.pathname.startsWith("/api/") || url.pathname.startsWith("/hubs/") || url.pathname.startsWith("/error")) {
    return;
  }

  // Network-first for HTML navigations so users always get fresh app code
  if (req.mode === "navigate") {
    event.respondWith(
      fetch(req).catch(() => caches.match("/") || new Response(
        "<!doctype html><html lang='vi'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><title>Mất kết nối | DormFix KTX</title><body style='font-family:system-ui,sans-serif;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0;background:#EDF2F8;color:#0E1A2B;padding:24px'><div style='max-width:420px;background:#fff;padding:28px;border-radius:18px;box-shadow:0 12px 32px rgba(14,26,43,.1);text-align:center'><h2 style='margin:0 0 8px'>Không có kết nối mạng</h2><p style='color:#41526A;margin:0 0 18px'>Vui lòng kiểm tra Wi-Fi hoặc 4G/5G rồi thử tải lại DormFix KTX.</p><button onclick='location.reload()' style='background:#0066CC;color:#fff;border:0;border-radius:10px;padding:10px 18px;font-weight:600;cursor:pointer'>Thử tải lại</button></div></body></html>",
        { status: 503, headers: { "Content-Type": "text/html; charset=utf-8" } }
      ))
    );
    return;
  }

  // Stale-while-revalidate for static assets (CSS, icons, SignalR lib)
  event.respondWith(
    caches.match(req).then((cached) => {
      const networkFetch = fetch(req).then((res) => {
        if (res && res.ok) {
          const copy = res.clone();
          caches.open(CACHE_NAME).then((cache) => cache.put(req, copy)).catch(() => {});
        }
        return res;
      }).catch(() => cached);
      return cached || networkFetch;
    })
  );
});
