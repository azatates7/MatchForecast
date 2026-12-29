/*
 * Service worker: yalnızca push bildirimleri (önbellek / çevrimdışı yok). frontend/public/sw.js ve
 * frontend-angular/public/sw.js aynı dosyadır. Bildirim içeriği backend'deki PushMessage: { title, body, url, tag }.
 * - Aynı tag'li yeni bildirim eskisinin yerine geçer (maç başına her tür ayrı; gol etiketi skoru içerir, her gol ayrı bildirimdir).
 * - Tıklanınca site açıksa o sekme maça gider, değilse yeni pencere açılır.
 */
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()))

self.addEventListener('push', event => {
  let data = {}
  try { data = event.data ? event.data.json() : {} } catch { data = { body: event.data ? event.data.text() : '' } }
  event.waitUntil(self.registration.showNotification(data.title || 'MatchForecast', {
    body: data.body || '',
    tag: data.tag || undefined,
    data: { url: data.url || '/' },
    icon: '/icons/icon-192.png',
    badge: '/icons/badge-72.png',
  }))
})

self.addEventListener('notificationclick', event => {
  event.notification.close()
  const url = new URL(event.notification.data?.url || '/', self.location.origin).href
  event.waitUntil((async () => {
    const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
    const open = windows.find(w => new URL(w.url).origin === self.location.origin)
    if (open) {
      try {
        await open.focus()
        return await open.navigate(url)
      } catch {
        // Sayfa bu service worker'ın denetiminde değilse navigate çalışmaz; yeni pencere açılır.
      }
    }
    return self.clients.openWindow(url)
  })())
})