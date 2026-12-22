import { getPushPublicKey, savePushSubscription } from './api'

/*
 * Web Push aboneliği (favori maç bildirimleri). Saf tarayıcı kodu; React ve Angular aynı dosyayı kullanır (frontend/src/Push.ts = frontend-angular/src/app/core/push.ts). Bildirimi gösteren service worker: public/sw.js.
 * - Yıldıza ilk dokunuşta çağrılır (izin penceresi kullanıcı etkileşimiyle açılmalı). VAPID anahtarı girişten sonra önceden alınır (loadPushKey) ki izin isteği anahtar beklenirken etkileşim süresini kaçırmasın (Safari).
 * - iPhone / iPad: push yalnızca ana ekrana eklenmiş sitede (iOS 16.4+) çalışır; iOS cihazın tarayıcı sekmesinde 'ios' döner ve arayüz ana ekrana ekleme notunu gösterir. iOS olmayan cihazda bu not hiç çıkmaz (isIosDevice).
 * - Sonuç: 'enabled' (bu çağrıda abone olundu), 'active' (bu oturumda zaten abone; not gösterilmez), 'disabled' (sunucuda push kapalı, not gösterilmez), 'ios', 'unsupported', 'denied' (izin reddedildi), 'dismissed' (izin penceresi kapatıldı), 'failed'.
 */
export type PushSetup = 'enabled' | 'active' | 'disabled' | 'ios' | 'unsupported' | 'denied' | 'dismissed' | 'failed'

// Kullanıcıya not gösterilecek sonuçlar (diğerlerinde not yok).
export const PUSH_NOTES: readonly PushSetup[] = ['enabled', 'ios', 'unsupported', 'denied', 'dismissed', 'failed']

// Bildirim izni verilmedi (reddedildi ya da izin penceresi kapatıldı): yeni eklenen favori geri alınır.
export const PERMISSION_REFUSED: readonly PushSetup[] = ['denied', 'dismissed']

// undefined: henüz sorulmadı; null: sunucuda push kapalı.
let publicKey: string | null | undefined
let subscribed = false

export async function loadPushKey(): Promise<void> {
  if (publicKey !== undefined)
    return

  try {
    publicKey = (await getPushPublicKey())?.publicKey ?? null
  } catch {
    publicKey = undefined // Sonraki denemede tekrar sorulur
  }
}

// Oturum kapanınca: sonraki kullanıcı için anahtar ve abonelik bilgisi yeniden alınsın.
export function resetPush(): void {
  publicKey = undefined
  subscribed = false
}

/*
 * Cihaz kontrolü: iPhone / iPod / iPad mi ? iPad Safari kendini Mac olarak tanıtır; Mac'te dokunmatik ekran olmadığı için "MacIntel + dokunma noktası" iPad demektir. Android, Windows ve Mac'te false: iPhone notu yalnızca iOS cihazda çıkar.
 */
export function isIosDevice(): boolean {
  const nav = navigator

  return /iPad|iPhone|iPod/.test(nav.userAgent) || (nav.platform === 'MacIntel' && nav.maxTouchPoints > 1)
}

/** iOS cihazda tarayıcı sekmesi (ana ekrandan açılmamış): push yok, ana ekrana ekleme notu gösterilir. */
export function isIosBrowserTab(): boolean {
  const nav = navigator as Navigator & { standalone?: boolean }
  const standalone = nav.standalone === true || window.matchMedia?.('(display-mode: standalone)').matches === true

  return isIosDevice() && !standalone
}

// iOS 16.4 öncesinde ana ekrana eklense de push yok: o cihazda "ana ekrana ekle" yerine "desteklenmiyor" denir.
// Sürüm "OS 17_1" (iPhone) ya da "Version/17.1" (iPad, Mac kimliğiyle) kalıbından okunur; okunamazsa destekli sayılır.
function iosSupportsPush(): boolean {
  const m = /OS (\d+)_(\d+)/.exec(navigator.userAgent) ?? /Version\/(\d+)\.(\d+)/.exec(navigator.userAgent)
  if (!m)
    return true

  const [major, minor] = [Number(m[1]), Number(m[2])]

  return major > 16 || (major === 16 && minor >= 4)
}

const supported = () => 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window

// VAPID açık anahtarı base64url => bayt dizisi (PushManager.subscribe applicationServerKey).
function keyBytes(base64url: string): Uint8Array<ArrayBuffer> {
  const base64 = (base64url + '='.repeat((4 - (base64url.length % 4)) % 4)).replace(/-/g, '+').replace(/_/g, '/')
  const raw = atob(base64)
  const bytes = new Uint8Array(new ArrayBuffer(raw.length))
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i)

  return bytes
}

export async function enablePush(lang: string): Promise<PushSetup> {
  if (subscribed)
    return 'active'

  if (isIosBrowserTab())
    return iosSupportsPush() ? 'ios' : 'unsupported'

  if (!supported())
    return 'unsupported'

  if (Notification.permission === 'denied')
    return 'denied'

  try {
    if (publicKey === undefined)
      await loadPushKey()

    if (!publicKey)
      return 'disabled'

    const permission = Notification.permission === 'granted' ? 'granted' : await Notification.requestPermission()
    if (permission === 'denied')
      return 'denied'

    if (permission !== 'granted')
      return 'dismissed'

    const registration = await navigator.serviceWorker.register('/sw.js')
    await navigator.serviceWorker.ready
    const subscription = await registration.pushManager.getSubscription()
      ?? await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(publicKey) })
    const keys = subscription.toJSON().keys ?? {}
    await savePushSubscription({ endpoint: subscription.endpoint, p256dh: keys['p256dh'] ?? '', auth: keys['auth'] ?? '', language: lang })
    subscribed = true

    return 'enabled'
  } catch {
    return 'failed'
  }
}