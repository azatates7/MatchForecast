import { teamLogo } from './Absences'
import { analysisClosed, isLive, liveScore, type AnalysisClosed } from './components/MatchStatus'
import type { AccuracyDay, AccuracySummary, FeaturedOutcome, ForecastResult, ListOutcome, MatchSettlement, MatchSummary, Prediction, SettledOutcome, SettledPick } from './types'

/*
 * Ana sayfa sağ paneli (maç seçilmemişken): öne çıkan maç kartlarının seçimi ve isabet şeridi. Saf mantık; React ve Angular aynı dosyayı kullanır (frontend/src/Home.ts = frontend-angular/src/app/core/home.ts, ilk 2 satır import).
 */
export const FEATURED_COUNT = 8

export interface FeaturedCard {
  match: MatchSummary
  outcome: FeaturedOutcome
  live: boolean
  // Canlı maçın skoru [ev, deplasman]; başlamamış maçta null (kartta saat gösterilir).
  score: [number, number] | null
  homeLogo: string | null
  awayLogo: string | null
}

/*
 * Tahmini hazır, başlamamış ya da devam eden popüler maçlar. Popüler takımlar listesindeki (PopularTeams) bir takımın maçı her zaman önce seçilir (popular), sonra büyüklüğe göre (backend'in verdiği importance; araştırmadaki küresel ilgi puanı, yoksa lig; eşitse erken başlayan), en fazla FEATURED_COUNT; seçilenler başlama saatine göre gösterilir (sol üstten sağ alta artan, eşitse büyük maç önce). Yalnızca biten ya da oynanmayacak (ertelenen, iptal edilen, yarıda kalan) maç karttan düşer; 60. dakikayı geçen ya da kesilen maç skoruyla kalır (analiz kapandığı için tıklanınca maç olayları ve kapalı notu görünür).
 */
// Kartlardan düşüren kapanma nedenleri: bitti (ya da başlama saatinden 3 saat sonra hâlâ başlamadı) ve ertelendi / iptal / yarıda kaldı.
const REMOVED_FROM_CARDS = new Set<AnalysisClosed | null>(['finished', 'cancelled'])

export function featuredCards(matches: MatchSummary[], outcomes: FeaturedOutcome[], nowMs: number): FeaturedCard[] {
  const byId = new Map(outcomes.map(o => [o.fixtureId, o]))

  return matches
    .filter(m => byId.has(m.id) && !REMOVED_FROM_CARDS.has(analysisClosed(m, nowMs)))
    .sort((a, b) => Number(byId.get(b.id)!.popular ?? false) - Number(byId.get(a.id)!.popular ?? false)
      || byId.get(b.id)!.importance - byId.get(a.id)!.importance || Date.parse(a.kickoff) - Date.parse(b.kickoff))
    .slice(0, FEATURED_COUNT)
    .sort((a, b) => Date.parse(a.kickoff) - Date.parse(b.kickoff) || byId.get(b.id)!.importance - byId.get(a.id)!.importance)
    .map(m => ({
      match: m,
      outcome: byId.get(m.id)!,
      live: isLive(m),
      score: liveScore(m),
      homeLogo: teamLogo(m.homeTeamId),
      awayLogo: teamLogo(m.awayTeamId),
    }))
}

/*
 * "Günün en güçlü tahmini": henüz başlamamış maçlar içinde güveni en yüksek öne çıkan tahmin; eşitse popüler takımın maçı, sonra büyük maç, sonra erken başlayan. Uygun maç yoksa null.
 */
export function strongestPick(matches: MatchSummary[], outcomes: FeaturedOutcome[], nowMs: number): { match: MatchSummary; outcome: FeaturedOutcome; pick: NonNullable<FeaturedOutcome['topPick']> } | null {
  const byId = new Map(outcomes.map(o => [o.fixtureId, o]))
  const candidates = matches.flatMap(match => {
    const outcome = byId.get(match.id)

    return outcome?.topPick && match.status === 'NS' && Date.parse(match.kickoff) > nowMs ? [{ match, outcome, pick: outcome.topPick }] : []
  })
  candidates.sort((a, b) => b.pick.confidence - a.pick.confidence || Number(b.outcome.popular) - Number(a.outcome.popular)
    || b.outcome.importance - a.outcome.importance || Date.parse(a.match.kickoff) - Date.parse(b.match.kickoff))

  return candidates[0] ?? null
}

// Açılan maçın tahmininden liste satırı özeti (öne çıkanlar listesinde olmayan maçta da görünsün).
export const listOutcome = (f: ForecastResult): ListOutcome =>
  ({ home: f.outcomes.home, draw: f.outcomes.draw, away: f.outcomes.away, topPick: f.predictions[0] ?? null })

/*
 * Maç listesinin hızlı süzgeçleri: canlı, 2 saat içinde başlayan, en güçlü tahmini en az STRONG_PICK olan (bitmemiş) maçlar. Aynı anda tek süzgeç seçilir; hiç maçı olmayan süzgeç gösterilmez.
 */
export const STRONG_PICK = 65
export const SOON_MS = 2 * 60 * 60_000
export const QUICK_FILTERS = ['live', 'soon', 'strong'] as const
export type QuickFilter = (typeof QUICK_FILTERS)[number]

export function quickMatches(filter: QuickFilter, matches: MatchSummary[], outcomes: ReadonlyMap<number, ListOutcome>, nowMs: number): MatchSummary[] {
  return matches.filter(m => {
    if (filter === 'live')
      return isLive(m)

    if (filter === 'soon') {
      const left = Date.parse(m.kickoff) - nowMs

      return m.status === 'NS' && left > 0 && left <= SOON_MS
    }

    return (outcomes.get(m.id)?.topPick?.confidence ?? 0) >= STRONG_PICK && !REMOVED_FROM_CARDS.has(analysisClosed(m, nowMs))
  })
}

/*
 * Tahmin kartlarının grupları: gol tahminleri ve diğerleri (sonuç, yarılar, kart). Tahminler olasılığa göre sıralı geldiği için en güçlü tahminin grubu önce gelir; boş grup dönmez.
 */
const GOAL_MARKETS = new Set(['Goals Over/Under', 'Both Teams Score', 'Home Team Goals', 'Away Team Goals'])
export type PickGroup = 'goals' | 'other'

export function pickGroups(predictions: Prediction[]): { key: PickGroup; items: Prediction[] }[] {
  const groups = new Map<PickGroup, Prediction[]>()
  for (const p of predictions) {
    const key = GOAL_MARKETS.has(p.market) ? 'goals' : 'other'
    groups.set(key, [...(groups.get(key) ?? []), p])
  }

  return [...groups].map(([key, items]) => ({ key, items }))
}

// Telefondaki alt menünün sekmeleri ve o an seçili görüneni (yönetimde ve maç sayfasında hiçbiri).
export const TABS = ['home', 'matches', 'ask', 'favorites', 'account'] as const
export type Tab = (typeof TABS)[number]
export const TAB_ICONS: Record<Tab, string> = {
  home: 'M4 11l8-7 8 7v9h-5v-6H9v6H4z',
  matches: 'M4 6h16M4 12h16M4 18h16',
  ask: 'M20 11.5a7.5 7.5 0 0 1-11 6.6L4 19.5l1.4-4.6A7.5 7.5 0 1 1 20 11.5Z',
  favorites: 'm12 3.2 2.7 5.5 6 .9-4.35 4.25 1.03 6L12 17l-5.38 2.85 1.03-6L3.3 9.6l6-.9z',
  account: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM5 20c1-4 4-5 7-5s6 1 7 5',
}

export function activeTab(s: { ask: boolean; list: boolean; favorites: boolean; account: boolean; admin: boolean; match: boolean }): Tab | null {
  if (s.ask)
    return 'ask'

  if (s.account)
    return 'account'

  if (s.admin)
    return null

  if (s.list)
    return s.favorites ? 'favorites' : 'matches'

  return s.match ? null : 'home'
}

// Kartta vurgulanan en olası sonuç; en yüksek olasılık birden fazla sonuçta eşitse vurgu yok (null).
export function favouriteOutcome(o: { home: number; draw: number; away: number }): 'home' | 'draw' | 'away' | null {
  const max = Math.max(o.home, o.draw, o.away)
  const tops = (['home', 'draw', 'away'] as const).filter(k => o[k] === max)

  return tops.length === 1 ? tops[0] : null
}

// Logo yoksa (eski kayıt) ya da yüklenemezse gösterilen baş harfler ("Real Madrid" => "RM").
export const teamInitials = (name: string): string =>
  name.split(/\s+/).filter(Boolean).map(w => w[0]).join('').slice(0, 2).toLocaleUpperCase('tr-TR')

// Baş harf rozetinin rengi (maç listesi, logo yokken): takım adından türetilir, aynı takım hep aynı renkte görünür.
export function initialsHue(name: string): number {
  let h = 0
  for (const ch of name) h = (h * 31 + ch.codePointAt(0)!) % 360

  return h
}

/*
 * Maç listesinde başlığına tıklanarak açılıp katlanan ligler artık hatırlanmaz (yalnızca sayfa açıkken geçerli): her açılışta kural aynı olsun (favori lig yoksa hepsi açık, varsa favoriler açık). Eski sürümün tarayıcıda bıraktığı kayıt silinir.
 */
export function forgetCollapsedLeagues(): void {
  try {
    localStorage.removeItem('matchforecast.collapsedLeagues')
  } catch {
    // Depolama kapalıysa silinecek kayıt da yoktur.
  }
}

/*
 * Ligin listede açık olup olmadığı: listede favori lig yoksa hepsi açık başlar; varsa favoriler açık, diğerleri katlı başlar.
 * favorites yalnızca listede görünen favori ligler olmalı (listedFavorites): o gün maçı olmayan favori lig yüzünden bütün ligler katlanmasın. Kullanıcının başlığa tıklayıp değiştirdiği lig (toggled) varsayılanın tersidir.
 */
export const listedFavorites = (favorites: readonly string[], leagues: readonly string[]) =>
  favorites.filter(f => leagues.includes(f))

export const leagueOpen = (league: string, favorites: readonly string[], toggled: ReadonlySet<string>) =>
  (favorites.length === 0 || favorites.includes(league)) !== toggled.has(league)

/** Lig gruplarının sırası: favori ligler önce (kendi aralarında ve diğerleri mevcut sırayı korur). */
export const favoriteLeaguesFirst = (favorites: readonly string[]) =>
  ([a]: [string, unknown], [b]: [string, unknown]) => Number(favorites.includes(b)) - Number(favorites.includes(a))

// İsabet şeridindeki oran (tam sayı); örnek azsa (backend null döner) şerit gösterilmez.
export const accuracyRate = (s: AccuracySummary | null): number | null =>
  s?.pickHitRate == null ? null : Math.round(s.pickHitRate)

/*
 * Ana sayfadaki isabet kartının çizgisi (SVG path, width × height kutusunda). Gün sırası x, günlük oran y; oranı olmayan (az tahminli) günde çizgi kesilir. Dikey ölçek verinin aralığına göre (en az 20 puanlık pencere) seçilir ki günlük dalgalanma görünsün; kesin değerler aria etiketinde. Oranlı gün 2'den azsa null (çizgi gösterilmez).
 * Her parçanın başında "h0": tek günlük parça da yuvarlak uçla nokta olarak görünür.
 */
export function trendPath(daily: AccuracyDay[] | null | undefined, width: number, height: number): string | null {
  const days = daily ?? []
  const scale = trendScale(days, width)
  if (!scale)
    return null

  let path = ''
  let pen = false
  days.forEach((d, i) => {
    if (d.hitRate == null) {
      pen = false

      return
    }

    const x = Math.round(i * scale.step * 10) / 10
    const y = trendY(d.hitRate, scale, height)
    path += pen ? `L${x} ${y}` : `M${x} ${y}h0`
    pen = true
  })

  return path
}

// Çizginin ortak ölçeği: dikey pencere (lo–hi) verinin aralığından, yatay adım gün sayısından gelir. Oranlı gün 2'den azsa null.
interface TrendScale { lo: number; hi: number; step: number }

function trendScale(days: AccuracyDay[], width: number): TrendScale | null {
  const values = days.map(d => d.hitRate).filter((v): v is number => v != null)
  if (values.length < 2 || days.length < 2)
    return null

  const pad = Math.max(0, 20 - (Math.max(...values) - Math.min(...values))) / 2 + 2

  return { lo: Math.max(0, Math.min(...values) - pad), hi: Math.min(100, Math.max(...values) + pad), step: width / (days.length - 1) }
}

const trendY = (hitRate: number, scale: TrendScale, height: number) =>
  Math.round((height - ((hitRate - scale.lo) / (scale.hi - scale.lo)) * height) * 10) / 10

/** Çizgi üzerindeki bir günün noktası (isabet kartındaki ipucu ve işaret için); y: oranı olmayan (az tahminli) günde null. */
export interface TrendPoint { index: number; x: number; y: number | null; day: AccuracyDay }

/* trendPath ile aynı ölçek ve koordinatlar (SVG kutusunda): fareyle gezilen gün, çizgideki noktasıyla birebir eşleşir. Çizgi gösterilmiyorsa (trendPath null) boş dizi. */
export function trendPoints(daily: AccuracyDay[] | null | undefined, width: number, height: number): TrendPoint[] {
  const days = daily ?? []
  const scale = trendScale(days, width)
  if (!scale)
    return []

  return days.map((day, index) => ({
    index,
    x: Math.round(index * scale.step * 10) / 10,
    y: day.hitRate == null ? null : trendY(day.hitRate, scale, height),
    day
  }))
}

// Tek ondalıklı oran: 72.6 => "%72,6" (tr) / "72.6%" (en); ipucunda yuvarlanmamış günlük değer görünsün diye.
export function rateText(value: number, locale: string, lang: string): string {
  const n = value.toLocaleString(locale, { maximumFractionDigits: 1 })

  return lang === 'en' ? `${n}%` : `%${n}`
}

// Bitmiş maç kartındaki halka: tutan / değerlendirilen oranı kadar dolu çevre (stroke-dasharray, r yarıçaplı daire).
export function ringDash(hits: number, total: number, r: number): string {
  const circumference = 2 * Math.PI * r
  const filled = total > 0 ? (hits / total) * circumference : 0

  return `${filled.toFixed(1)} ${circumference.toFixed(1)}`
}

// Bitmiş maç kartında sonuç rozeti: tuttu / tutmadı / karar verilemedi (ör. kart istatistiği henüz yok).
export const pickState = (p: Pick<SettledPick, 'hit'>): 'hit' | 'miss' | 'pending' => (p.hit == null ? 'pending' : p.hit ? 'hit' : 'miss')

/*
 * "Tahmin nasıl sonuçlandı ?" tablosunun üstündeki beklenen sonuç satırları: "İlk Yarı Beraberlik · Beklenen Skor 1-1" ve "Maç Sonucu Fenerbahçe · Beklenen Skor 2-1"; olasılık Olasılık sütununda.
 * Olmayan dönem atlanır; skor yoksa yalnızca sonuç.
 */
export function settledOutcomeRows(s: MatchSettlement, homeTeam: string, awayTeam: string, draw: string) {
  const name = (o: SettledOutcome['outcome']) => (o === 'home' ? homeTeam : o === 'away' ? awayTeam : draw)
  const rows: { key: 'highlight.firstHalf' | 'highlight.fullTime'; name: string; probability: number; score: string | null; hit: boolean | null }[] = []
  for (const [key, o] of [['highlight.firstHalf', s.firstHalf], ['highlight.fullTime', s.fullTime]] as const)
    if (o)
      rows.push({ key, name: name(o.outcome), probability: o.probability, score: o.score ?? null, hit: o.hit })

  return rows
}

// Üst bar hesap düğmesinin baş harfleri (telefon): "Azat Ateş" => "AA", "karma" => "K"; ad yoksa boş (düğmede simge yok, metin aria-label'da). Türkçe büyük harf ("i" => "İ").
/*
 * Misafirin görebileceği ligin adı (API /api/me guestLeague: "Turkey / Süper Lig", Türkiye dışından "England / Premier League").
 * Eski API alanı göndermezse Süper Lig. Mesajlarda {league} olarak kullanılır.
 */
export const guestLeagueName = (guestLeague?: string | null) => (guestLeague ?? 'Turkey / Süper Lig').split(' / ').pop() as string

export const userInitials = (name?: string | null) =>
  (name ?? '').trim().split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toLocaleUpperCase('tr')

// Yalnızca gösterilen gün (tarih seçme yetkisi olmayanlar: üye ve misafir): "2026-12-09" => "9 Aralık 2026 Çarşamba".
// Gün İstanbul takvimindedir; UTC öğlen alınır ki hiçbir saat diliminde bir önceki / sonraki güne kaymasın.
export const dayLabel = (day: string, locale: string) =>
  new Date(`${day}T12:00:00Z`).toLocaleDateString(locale, { day: 'numeric', month: 'long', year: 'numeric', weekday: 'long', timeZone: 'UTC' })

/*
 * Saat dilimi: maç saatleri tarayıcının saat diliminde gösterilir (toLocaleTimeString; ülke / bölge tarayıcıdan, ek izin yok).
 * Kullanıcı İstanbul'dan farklı ofsetteyse listenin üstünde not: "Berlin (GMT+1)". Aynı ofsette (Türkiye vb.) not yok.
 * Gün seçimi ve "bugün" İstanbul takvimine göredir (maç listesi API'de İstanbul gününe göre alınır).
 */
export const ISTANBUL_TZ = 'Europe/Istanbul'

export function timeZoneNote(now = new Date()): string | null {
  try {
    const tz = Intl.DateTimeFormat().resolvedOptions().timeZone
    if (!tz)
      return null

    const offset = (zone: string) => new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'shortOffset' })
      .formatToParts(now).find(p => p.type === 'timeZoneName')?.value ?? ''
    const user = offset(tz)
    if (!user || user === offset(ISTANBUL_TZ))
      return null

    return `${tz.split('/').pop()!.replace(/_/g, ' ')} (${user})`
  } catch {
    return null // shortOffset desteklenmiyorsa (çok eski tarayıcı) not gösterilmez; saatler yine yerel
  }
}

// Uygulama sürümü (alt bilgide "v2.0"). package.json "version" ve backend/Directory.Build.props ile birlikte artırılır.
export const APP_VERSION = '2.0.0'
export const appVersionShort = APP_VERSION.split('.').slice(0, 2).join('.')

/*
 * "Ana ekrana ekle" önerisi: uygulama ana ekrandan açılmamışsa (standalone değil) gösterilir. Android / masaüstü Chrome'da tarayıcının kurulum penceresi (beforeinstallprompt) açılır; iOS Safari'de bu olay olmadığı için Paylaş => Ana Ekrana Ekle adımı yazılır. "Şimdi değil" ya da kurulum sonrası INSTALL_SNOOZE_DAYS gün gösterilmez (yalnızca bu cihaz). Sayfa açılır açılmaz değil, INSTALL_DELAY_MS sonra çıkar (ilk izlenimi bölmesin).
 */
const INSTALL_SNOOZED_KEY = 'matchforecast.installSnoozedAt'
export const INSTALL_SNOOZE_DAYS = 30
export const INSTALL_DELAY_MS = 20_000

export const isStandalone = () =>
  globalThis.matchMedia?.('(display-mode: standalone)').matches === true
  || (globalThis.navigator as { standalone?: boolean } | undefined)?.standalone === true

/*
 * iPhone / iPad tarayıcısı: iOS sitelerin kurulum penceresini açmasına izin vermez (beforeinstallprompt yok), kart adımları yazar. Safari her sürümde ekler; Chrome, Edge, Firefox ve diğerleri iOS 16.4'ten beri Paylaş menüsünden ekleyebilir, daha eski iOS'ta onlarda öneri gösterilmez (null). iPad masaüstü kimliği gönderir ("Macintosh" + dokunmatik).
 * 'chrome': Paylaş simgesi adres çubuğunda; 'menu': Edge, Firefox ve diğerleri (menü => Paylaş).
 */
export type IosBrowser = 'safari' | 'chrome' | 'menu'

export function iosBrowser(ua = globalThis.navigator?.userAgent ?? '', touchPoints = globalThis.navigator?.maxTouchPoints ?? 0): IosBrowser | null {
  const ios = /iphone|ipad|ipod/i.test(ua) || (/macintosh/i.test(ua) && touchPoints > 1)
  if (!ios)
    return null

  if (/crios/i.test(ua))
    return supportsThirdParty(ua) ? 'chrome' : null

  if (/fxios|edgios|opios|opt\/|yabrowser|duckduckgo|gsa\//i.test(ua) || !/safari/i.test(ua))
    return supportsThirdParty(ua) ? 'menu' : null

  return 'safari'
}

// "OS 17_2" => 17.2 ≥ 16.4; sürüm okunamazsa (iPad masaüstü kimliği) destekli sayılır.
function supportsThirdParty(ua: string): boolean {
  const m = /OS (\d+)_(\d+)/.exec(ua)

  return !m || Number(m[1]) > 16 || (Number(m[1]) === 16 && Number(m[2]) >= 4)
}

/** Ekranda gösterilen kullanıcı adı: misafir hesabı arayüz dilinde ("Misafir Kullanıcı" / "Guest User"), diğerleri kayıtlı ad. */
export const shownUserName = (me: { roles: readonly string[]; displayName?: string | null; userName: string }, guestName: string) =>
  me.roles.includes('Guest') ? guestName : me.displayName || me.userName

export function installSnoozed(now = Date.now()): boolean {
  try {
    const at = Number(localStorage.getItem(INSTALL_SNOOZED_KEY) ?? 0)

    return at > 0 && now - at < INSTALL_SNOOZE_DAYS * 86_400_000
  } catch {
    return false
  }
}

export function snoozeInstall(now = Date.now()): void {
  try {
    localStorage.setItem(INSTALL_SNOOZED_KEY, String(now))
  } catch {
    // Depolama kapalıysa öneri bir sonraki açılışta yine çıkabilir.
  }
}

/** Tarayıcının kurulum olayı (Chrome / Edge / Samsung Internet); standart tiplerde yok. */
export interface InstallPromptEvent extends Event {
  prompt: () => Promise<void>
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>
}

/*
 * Doğrulama kodu alanının görünümü: her karakterin arasında ayraç, "1–2–3–4–5–6" (6 haneli e-posta / authenticator kodu) veya "A–B–C–D–E–F–G–H" (8 karakterlik 2FA kurtarma kodu). Yazılan / yapıştırılan metindeki harf ve rakam dışındaki her şey atılır, ayraç kendiliğinden eklenir. API'ye codeValue ile yalnızca harf ve rakamlar gönderilir (backend kurtarma kodunu zaten bu şekilde normalleştirir). Uzun (kurtarma) kod alana sığsın diye daha küçük yazılır (isLongCode, .code-input.is-long).
 */
export const CODE_SEPARATOR = '–'

export function formatCode(raw: string, digitsOnly = false): string {
  const clean = raw.toUpperCase().replace(digitsOnly ? /\D/g : /[^0-9A-Z]/g, '')

  return clean.slice(0, /^\d*$/.test(clean) ? 6 : 8).split('').join(CODE_SEPARATOR)
}

export const codeValue = (formatted: string) => formatted.replace(/[^0-9A-Z]/gi, '')

/** 8 karakterlik kurtarma kodu mu: harf içeriyor ya da 6 karakterden uzun. */
export const isLongCode = (formatted: string) => /[A-Z]/i.test(formatted) || codeValue(formatted).length > 6

/**
 * Kod alanında henüz yazılmamış kısım: boş haneler ve aralarındaki tireler. Boş alanda " – – – – – " görünür, "2" yazılınca 2'den sonrası kalır.
 * Boş hane bölünmez boşluktur; alan eş genişlikli yazı tipi kullandığı için yazılan karakter tam yerine oturur (.code-box).
 */
export function codeRest(formatted: string): string {
  const slots = isLongCode(formatted) ? 8 : 6
  const typed = codeValue(formatted).length
  const separated = formatted.endsWith(CODE_SEPARATOR)

  return Array.from({ length: slots - typed }, (_, i) => (typed + i > 0 && !(i === 0 && separated) ? CODE_SEPARATOR : '') + '\u00a0').join('')
}

/**
 * Kod alanındaki bir yazma / silme / yapıştırma işleminin sonucu: yeni metin ve imlecin yeri.
 * - Kod tamamlanmadıysa metin ayraçla biter ("3–7–"); imleç böylece sıradaki boş haneye geçer. Ayraç silinirse yanındaki karakter silinmiş sayılır.
 * - Dolu kodda araya yazılan karakter sağındakinin yerine geçer.
 * @param raw Alanın işlemden sonraki ham metni.
 * @param caret Alandaki imleç yeri.
 * @param previous İşlemden önceki biçimli metin.
 * @param digitsOnly Yalnızca 6 haneli kod.
 * @param forward Delete tuşuyla (imlecin sağından) silindi.
 */
export function editCode(raw: string, caret: number, previous: string, digitsOnly = false, forward = false): { code: string; caret: number } {
  const clean = (text: string) => text.replace(digitsOnly ? /\D/g : /[^0-9A-Z]/gi, '')
  let chars = clean(raw)
  let before = clean(raw.slice(0, caret)).length
  const dropAt = (i: number) => { chars = chars.slice(0, i) + chars.slice(i + 1) }

  if (raw.length === previous.length - 1 && chars === codeValue(previous)) {
    if (forward)
      dropAt(before)
    else if (before > 0)
      dropAt(--before)
  } else if (before < chars.length && chars.length > (/^\d*$/.test(chars) ? 6 : 8))
    dropAt(before)

  const code = formatCode(chars, digitsOnly)
  const typed = codeValue(code).length
  const partial = typed > 0 && typed < (isLongCode(code) ? 8 : 6)
  const text = partial ? code + CODE_SEPARATOR : code

  return { code: text, caret: Math.min(before * 2, text.length) }
}

/** Kod dolu mu (6 hane ya da 8 karakterlik kurtarma kodu); doluyken alanın sonundaki imleç gizlenir. */
export const codeComplete = (formatted: string) => codeValue(formatted).length === (isLongCode(formatted) ? 8 : 6)

/** Sol / sağ ok tuşu: imleç ayraçta durmadan bir hane ilerler. */
export const codeCaretStep = (caret: number, length: number, direction: -1 | 1): number =>
  direction < 0 ? Math.max(0, caret - (caret % 2 === 1 ? 1 : 2)) : Math.min(length, caret - (caret % 2) + 2)

/*
 * Kurtarma telefonu için ülke kodları (ISO bölge kodu => arama kodu). Ülke adı dile göre Intl.DisplayNames ile yazılır; Türkiye varsayılandır.
 * Listede olmayan ülke için numara "+" ile ülke koduyla yazılabilir: o zaman seçili ülke kodu yok sayılır.
 */
export const PHONE_COUNTRIES: { region: string; dial: string }[] = [
  { region: 'TR', dial: '90' }, { region: 'DE', dial: '49' }, { region: 'GB', dial: '44' }, { region: 'NL', dial: '31' },
  { region: 'FR', dial: '33' }, { region: 'BE', dial: '32' }, { region: 'AT', dial: '43' }, { region: 'CH', dial: '41' },
  { region: 'IT', dial: '39' }, { region: 'ES', dial: '34' }, { region: 'SE', dial: '46' }, { region: 'NO', dial: '47' },
  { region: 'DK', dial: '45' }, { region: 'IE', dial: '353' }, { region: 'GR', dial: '30' }, { region: 'BG', dial: '359' },
  { region: 'CY', dial: '357' }, { region: 'AZ', dial: '994' }, { region: 'GE', dial: '995' }, { region: 'AE', dial: '971' },
  { region: 'QA', dial: '974' }, { region: 'SA', dial: '966' }, { region: 'US', dial: '1' }, { region: 'CA', dial: '1' }
]

export const DEFAULT_PHONE_REGION = 'TR'

/** Seçim listesindeki metin: "Türkiye (+90)" / "Germany (+49)"; ülke adı alınamazsa bölge kodu yazılır. */
export function phoneCountryLabel(region: string, locale: string): string {
  const country = PHONE_COUNTRIES.find(c => c.region === region)
  let name = region
  try {
    name = new Intl.DisplayNames([locale], { type: 'region' }).of(region) ?? region
  } catch {
    // Eski tarayıcı: bölge kodu kalır.
  }

  return `${name} (+${country?.dial ?? ''})`
}

/**
 * API'ye giden numara: "+" ya da "00" ile yazılmışsa olduğu gibi, değilse seçili ülkenin koduyla birleştirilir.
 * Yurt içi baştaki 0 atılır ("0532 123 45 67" + Türkiye => "+90 532 123 45 67"); boşsa boş metin.
 */
export function phoneWithCountry(region: string, number: string): string {
  const text = number.trim()
  if (!text || text.startsWith('+') || text.replace(/\D/g, '').startsWith('00'))
    return text

  const dial = PHONE_COUNTRIES.find(c => c.region === region)?.dial ?? '90'

  return `+${dial} ${text.replace(/^[\s(]*0+/, '')}`
}

/** "aşırı soğuk, sert rüzgâr" => "Aşırı Soğuk, Sert Rüzgâr" (uyarı rozetinde başlık yazımı; Türkçede i => İ). */
export const titleCase = (text: string, locale: string) =>
  text.replace(/(^|[\s,(])(\p{L})/gu, (_, sep: string, ch: string) => sep + ch.toLocaleUpperCase(locale))

/**
 * Gerçekleşme − ortalama güven (puan, bir ondalık); negatif = model fazla iddialı. 5 puandan büyük farklar renklenir (acc-neg / acc-pos). Değerlerden biri yoksa null. Ana sayfadaki "Ortalamalar" tablosu ve yönetimdeki kalibrasyon için.
 */
export function confidenceGap(hitRate: number | null, confidence: number | null): { gap: number; cls: '' | 'acc-neg' | 'acc-pos' } | null {
  if (hitRate === null || confidence === null)
    return null

  const gap = Math.round((hitRate - confidence) * 10) / 10

  return { gap, cls: Math.abs(gap) < 5 ? '' : gap < 0 ? 'acc-neg' : 'acc-pos' }
}