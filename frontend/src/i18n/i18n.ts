import { messages, type MessageKey } from './messages'

/*
 * Çerçeveden bağımsız dil durumu. Bu dosya frontend-angular/src/app/core/i18n/i18n.ts ile AYNIDIR.
 * - İlk dil public/boot.js'te, sayfa boyanmadan önce <html lang>'a yazılır (?lang= > kayıtlı seçim > tarayıcı dili).
 *   Burada oradan okunur; tek kaynak <html lang>'dır.
 * - setLang: <html lang>, sayfa başlığı ve localStorage güncellenir, abonelere haber verilir (React/Angular yeniden çizer).
 * - API isteklerinde Accept-Language olarak gönderilir backend hata mesajlarını bu dilde döner (Almancası olmayan mesaj İngilizce gelir).
 * - Tahmin metinleri API'den { tr, en } olarak gelir (loc ile seçilir; Almanca için İngilizce gösterilir); dil değişince yeniden istek gerekmez.
 */
export type Lang = 'tr' | 'en' | 'de'
export const LANGS: readonly Lang[] = ['tr', 'en', 'de']
const isLang = (value: string | null | undefined): value is Lang => value === 'tr' || value === 'en' || value === 'de'
export const LANG_KEY = 'matchforecast.lang'

export interface LocalizedText {
  tr: string
  en: string
}

export type Params = Record<string, string | number>

let current: Lang = isLang(document.documentElement.lang) ? document.documentElement.lang : 'tr'
const listeners = new Set<() => void>()

export const getLang = (): Lang => current

export const subscribeLang = (listener: () => void): (() => void) => {
  listeners.add(listener)

  return () => { listeners.delete(listener) }
}

export function setLang(lang: Lang): void {
  if (lang === current)
    return

  current = lang
  document.documentElement.lang = lang
  document.title = t('brand', undefined, lang)
  // Gizli pencerede/engellendiğinde hata fırlatabilir; o durumda seçim yalnızca bu sayfa açıkken geçerli olur.
  try { localStorage.setItem(LANG_KEY, lang) } catch { /* yok say */ }
  listeners.forEach(l => l())
}

/**
 * Sunucunun bildirdiği varsayılan dil, bağlanılan ülkeye göre (Türkiye => tr, Almanya => de, diğer => en).
 * Yalnızca kullanıcı dili kendisi seçmediyse (kayıtlı seçim veya ?lang= yoksa) uygulanır ve seçim olarak kaydedilmez: başka ülkeden girince o ülkenin dili geçerli olur.
 */
export function applyDefaultLang(lang: Lang): void {
  let saved: string | null = null
  try { saved = localStorage.getItem(LANG_KEY) } catch { /* yok say */ }
  if (isLang(saved) || lang === current)
    return

  current = lang
  document.documentElement.lang = lang
  document.title = t('brand', undefined, lang)
  listeners.forEach(l => l())
}

export function t(key: MessageKey, params?: Params, lang: Lang = current): string {
  // Almanca kısmi çeviridir (messages.ts); olmayan anahtar İngilizce gösterilir.
  let text = messages[lang][key] ?? messages.en[key]
  if (params)
    for (const [name, value] of Object.entries(params)) text = text.split(`{${name}}`).join(String(value))

  return text
}

// Yüzde yazımı dile göre: Türkçede "%55", İngilizcede "55%", Almancada "55 %" (bölünmez boşlukla).
export const pct = (value: number, lang: Lang = current): string => (lang === 'tr' ? `%${value}` : lang === 'de' ? `${value}\u00a0%` : `${value}%`)

// API'den gelen iki dilli metin (tr, en); Almancada İngilizcesi, seçili dil boşsa Türkçesi gösterilir.
export const loc = (text: LocalizedText | null | undefined, lang: Lang = current): string =>
  text ? ((lang === 'de' ? text.en : text[lang]) || text.tr) : ''

// Intl / toLocale* çağrıları için.
export const locale = (lang: Lang = current): string => (lang === 'en' ? 'en-GB' : lang === 'de' ? 'de-DE' : 'tr-TR')