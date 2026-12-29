import { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState, type MouseEvent } from 'react'
import { ApiError, addFavoriteLeague, addFavoriteMatch, getAuthConfig, getAnalyzed, getFavoriteLeagues, getFavoriteMatches, getFeatured, getForecast, getMatch, getMatches, getMe, getPicked, hasSession, logout, onSessionExpired, removeFavoriteLeague, removeFavoriteMatch, renewSession } from './api'
import { PERMISSION_REFUSED, PUSH_NOTES, enablePush, loadPushKey, resetPush, type PushSetup } from './Push'
import PushNote from './components/PushNote'
import InstallPrompt from './components/InstallPrompt'
import GuestFavoriteNote from './components/GuestFavoriteNote'
import NotifySettings from './components/NotifySettings'
import AskPanel from './components/AskPanel'
import { hasPermission, type MeResponse } from './types'
import type { FeaturedOutcome, ForecastResult, ListOutcome, MatchSummary } from './types'
import { analysisClosed, isLive } from './components/MatchStatus'
import TabBar from './components/TabBar'
import MatchList from './components/MatchList'
import HomePanel from './components/HomePanel'
import AuthPanel from './components/AuthPanel'
import SiteFooter from './components/SiteFooter'
import AccountPanel from './components/AccountPanel'
import LeagueFilter from './components/LeagueFilter'
import ThemeToggle from './components/ThemeToggle'
import BrandLogo from './components/BrandLogo'
import LanguageToggle from './components/LanguageToggle'
// Yönetim paneli ayrı bir parça olarak yalnızca açıldığında indirilir: paneli görmeyen kullanıcılar bu kodu yüklemez.
const AdminPanel = lazy(() => import('./components/AdminPanel'))
// Maç ayrıntısı ve puan durumu da ayrı parçalardır: ana sayfada yalnızca liste görünürken indirilmez, maç seçilince yüklenir.
const ForecastPanel = lazy(() => import('./components/ForecastPanel'))
const LeagueTable = lazy(() => import('./components/LeagueTable'))
import OfflineBanner from './components/OfflineBanner'
import ScoreAnnouncer from './components/ScoreAnnouncer'
import SecurityTab from './components/admin/SecurityTab'
import { ADMIN_PANEL } from './apiBase'
import { ACCOUNT_HASH, canOpenAdmin, clearRoute, parseAdminHash } from './AdminView'
import { activeTab, dayLabel, forgetCollapsedLeagues, guestLeagueName, listOutcome, shownUserName, userInitials, type Tab } from './Home'
import { MATCH_DAYS_BACK, addDays, clampMatchDate, isPlainClick, isSelectableDate, istanbulDate, currentRoute, matchPath, navigate, parseMatchPath, replaceRoute } from './MatchRoute'
import { useI18n } from './i18n/useI18n'
import { applyDefaultLang } from './i18n/i18n'
import { visibleInterval } from './Visibility'
import { LINEUP_REFRESH_MS, WIDE_ASIDE_QUERY, lineupRefreshDue, lineupRefreshed } from './Absences'
import { useMediaQuery } from './components/UseMediaQuery'
import { useSwipe } from './components/UseSwipe'

// Canlı maç varken listenin arka planda yenilenme aralığı. Sunucu canlı listeyi 1 dakika ortak önbellekte tutar: kullanıcı sayısı API-Football kotasını etkilemez. Aradaki dakikalar matchStatus.minuteLabel içinde yerelde ilerletilir.
const LIVE_REFRESH_MS = 60_000
// Ekrandaki dakika etiketinin güncellenme aralığı (ağ isteği yapmaz)
const CLOCK_TICK_MS = 30_000
// Listede olmayan seçili maçın (bitince listeden düşen / başka günden açılan) canlıyken yenilenme aralığı.
// Sunucu tek maçı canlıda 1 dk önbellekte tutar; maç başına dakikada en fazla bir API-Football isteği olur.
const CURRENT_REFRESH_MS = 60_000

const toIsoDate = (d: Date) => {
  const local = new Date(d.getTime() - d.getTimezoneOffset() * 60000)

  return local.toISOString().slice(0, 10)
}

// "Bugün" tarayıcının saat diliminden bağımsız olarak İstanbul'a göre (API ve fikstürler bu saat diliminde) YYYY-MM-DD
const todayInIstanbul = () => istanbulDate(new Date())

const shiftDate = (iso: string, days: number) => {
  const d = new Date(`${iso}T12:00:00`)
  d.setDate(d.getDate() + days)

  return toIsoDate(d)
}

const leagueKey = (m: MatchSummary) => `${m.country} / ${m.league}`

export default function App() {
  // Kayıtlı refresh token varsa giriş yapılmış sayılır; geçersizse ilk istekte login ekranına dönülür.
  const [loggedIn, setLoggedIn] = useState(hasSession)
  const { t, lang, locale, leagueName } = useI18n()
  // Puan durumu genişte maç sayfasının sağ sütununda, dar ekranda maç ayrıntılarının içinde.
  const wideAside = useMediaQuery(WIDE_ASIDE_QUERY, true)

  const [date, setDate] = useState(todayInIstanbul)
  const [query, setQuery] = useState('')
  // Dar ekranda (≤ 760 px) maç listesi soldan açılan çekmecedir; geniş ekranda sınıf etkisizdir.
  const [listOpen, setListOpen] = useState(false)
  // Telefonda soldan açılan maç listesi sola kaydırınca kapanır (liste üzerinde ya da yanındaki karartmada).
  const closeListOnSwipe = (dir: 'left' | 'right') => {
    if (dir !== 'left' || !listOpen)
      return false

    setListOpen(false)

    return true
  }
  const listSwipe = useSwipe<HTMLElement>(closeListOnSwipe)
  const backdropSwipe = useSwipe<HTMLButtonElement>(closeListOnSwipe)
  // Seçili lig anahtarları ("Ülke / Lig"); boş dizi = "Tümü", yani lig filtresi yok.
  const [leagues, setLeagues] = useState<string[]>([])
  // Kullanıcının favori ligleri (API'de kullanıcıya özgü saklanır)
  const [favorites, setFavorites] = useState<string[]>([])
  // Favori maçlar (yıldız) ve yıldıza dokununca gösterilen bildirim notu (açıldı / iPhone / izin kapalı...).
  const [favoriteMatches, setFavoriteMatches] = useState<ReadonlySet<number>>(() => new Set())
  const [pushNote, setPushNote] = useState<PushSetup | null>(null)
  const shownPushNotes = useRef(new Set<PushSetup>())
  // Favori kaydedilemediğinde sunucunun mesajı (ör. listede hâlâ 90+' görünen maç sunucuda bitmiş).
  const [favoriteError, setFavoriteError] = useState<string | null>(null)
  // Misafir yıldıza dokununca üyelik notu; "Ücretsiz kayıt ol" ile çıkış yapılınca giriş ekranı kayıt formuyla açılır.
  const [guestFavNote, setGuestFavNote] = useState(false)
  // Telefondaki hesap menüsü (üst bar); Esc ile de kapanır.
  const [menuOpen, setMenuOpen] = useState(false)
  // Üst barın yüksekliği --topbar-h olarak yazılır: sabit üst barın altındaki sticky liste / yan panel onun altından başlar.
  const topbarRef = useRef<HTMLElement>(null)
  // Dil seçilmemişse bağlanılan ülkenin dili (VPN dahil; Türkiye => tr, Almanya => de, diğer => en); giriş yapmış kullanıcıda da aynı kural (i18n.applyDefaultLang).
  useEffect(() => {
    getAuthConfig().then(c => { if (c.defaultLang) applyDefaultLang(c.defaultLang) }).catch(() => undefined)
  }, [])
  useEffect(() => {
    const el = topbarRef.current
    if (!el || typeof ResizeObserver === 'undefined')
      return

    const ro = new ResizeObserver(() => document.documentElement.style.setProperty('--topbar-h', `${el.offsetHeight}px`))
    ro.observe(el)

    return () => ro.disconnect()
  }, [loggedIn])
  useEffect(() => {
    if (!menuOpen)
      return

    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setMenuOpen(false) }
    document.addEventListener('keydown', onKey)

    return () => document.removeEventListener('keydown', onKey)
  }, [menuOpen])
  const [signUpNext, setSignUpNext] = useState(false)
  const [matches, setMatches] = useState<MatchSummary[]>([])
  const [fetchedAt, setFetchedAt] = useState(() => Date.now())
  const [now, setNow] = useState(() => Date.now())
  const [matchesState, setMatchesState] = useState<{ loading: boolean; error?: string }>({ loading: true })

  const [selectedId, setSelectedId] = useState<number | null>(null)
  // Maç listesinin hızlı süzgeci (canlı / 2 saat içinde / güçlü tahmin); null = tümü.
  const [liveOnly, setLiveOnly] = useState(false)
  const [askOpen, setAskOpen] = useState(false)
  const [forecast, setForecast] = useState<ForecastResult | null>(null)
  const [forecastState, setForecastState] = useState<{ loading: boolean; error?: string }>({ loading: false })
  const [me, setMe] = useState<MeResponse | null>(null)
  // /api/me başarısız olursa kısıtlı görünümde takılı kalınmasın diye (API kısıtları yine uygular)
  const [meFailed, setMeFailed] = useState(false)

  // Misafir: yalnızca bugünün Süper Lig (Türkiye dışından Premier League) maçları, tarih seçimi ve cache temizleme yok (API de aynı kuralları uygular).
  const isGuest = me?.roles.includes('Guest') ?? false
  // "Tüm ligler" seçimi yalnızca Admin'e görünür; diğer kullanıcılarda liste hep tüm ligleri gösterir.
  const isAdmin = me?.roles.includes('Admin') ?? false
  // Rol bilgisi gelene kadar misafire kapalı alanlar (tarih okları, cache, lig filtresi) gösterilmez; misafir onları bir an bile görmesin.
  const restricted = isGuest || (me === null && !meFailed)
  // Fikstür ID'leri yalnızca Admin'e gösterilir (API-Football'da maçı sorgulamak, log ve Redis anahtarlarını bulmak için).
  // Tarih seçimi: matches.any-date yetkisi (Admin dahil) yoksa yalnızca bugün ve yarın (API de aynı kuralı uygular).
  const anyDate = hasPermission(me, 'matches.any-date')
  // Tahmini önbellekte hazır olan maçlar (listede işaretlenir); liste her yüklendiğinde yenilenir.
  const [analyzed, setAnalyzed] = useState<ReadonlySet<number>>(() => new Set())
  // "Günün seçilen maçları": yalnızca analizi hazır (✓) maçlar; arama ve lig filtresiyle birlikte uygulanır.
  // "Günün popüler maçları" filtresi açık başlar (ana sayfa önce popüler maçları gösterir); düğmeyle tüm maçlara geçilir.
  const [onlyPicked, setOnlyPicked] = useState(true)
  // "Favorilerim": yalnızca yıldızlı maçlar. Popüler filtresiyle birlikte açık olmaz (biri seçilince diğeri kapanır).
  const [onlyFavorites, setOnlyFavorites] = useState(false)
  // Katlanmış ligler (maç listesi); tarayıcıda hatırlanır.
  // Başlığına tıklanıp varsayılanın tersine çevrilen ligler; yalnızca sayfa açıkken (leagueOpen).
  const [collapsedLeagues, setCollapsedLeagues] = useState<ReadonlySet<string>>(() => { forgetCollapsedLeagues(); return new Set() })
  // Hazır tahminlerin 1/X/2 olasılıkları (popüler maçlar, GET /api/matches/featured): ana sayfa kartları ve listedeki şerit.
  // null: yükleniyor. Açılan maçın olasılıkları da eklenir (opened).
  const [featured, setFeatured] = useState<FeaturedOutcome[] | null>(null)
  // Ana sayfadayken logoya / site adına basınca artar: maç listesi, öne çıkanlar ve isabet özeti yeniden alınır.
  const [homeRefresh, setHomeRefresh] = useState(0)
  const [openedOutcomes, setOpenedOutcomes] = useState<ReadonlyMap<number, ForecastResult>>(() => new Map())
  // "Günün popüler maçları": son gece analizi çalışmasının maçları. ✓ (analyzed) ise önbellekte hazır olan tüm maçlar.
  const [picked, setPicked] = useState<ReadonlySet<number>>(() => new Set())
  // Yetki bilgisi gelince (veya değişince) seçili tarih izin verilen aralığa çekilir.
  useEffect(() => { setDate(d => clampMatchDate(d, anyDate)) }, [anyDate])
  // Çekmece açıkken Esc kapatır.
  useEffect(() => {
    if (!listOpen)
      return

    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setListOpen(false) }
    window.addEventListener('keydown', onKey)

    return () => window.removeEventListener('keydown', onKey)
  }, [listOpen])

  // Yönetim görünümü adresteki #admin[/sekme] ile açılır; yönetim yetkisi olmayan maç ekranında kalır.
  const [route, setRoute] = useState(currentRoute)
  useEffect(() => {
    const onRouteChange = () => setRoute(currentRoute())
    window.addEventListener('popstate', onRouteChange)
    window.addEventListener('hashchange', onRouteChange)

    return () => {
      window.removeEventListener('popstate', onRouteChange)
      window.removeEventListener('hashchange', onRouteChange)
    }
  }, [])
  const adminRoute = parseAdminHash(route)
  const canAdmin = ADMIN_PANEL && canOpenAdmin(me)
  const showAdmin = adminRoute.admin && canAdmin
  // "Hesabım" (#account): yalnızca üyeye (misafir ortak hesaptır, silinemez).
  const showAccount = route === ACCOUNT_HASH && !!me && !isGuest

  const openAdmin = () => navigate('/#admin')
  const openAccount = () => navigate(`/${ACCOUNT_HASH}`)
  // Adresi temizler (maç seçimi de kalkar); logo ve çıkışta kullanılır.
  const resetRoute = () => { clearRoute(); setRoute('') }

  // Adresteki maç (/match/<id>): paylaşılan bağlantı ve tarayıcının geri/ileri tuşu buradan çalışır.
  const routeMatchId = parseMatchPath(route)
  // Listeden seçim adrese yazılır; seçimi adresteki değişiklik açar. Aynı maça tekrar tıklanırsa yeniden yüklenir.
  const selectMatch = (id: number) => {
    setListOpen(false)
    if (parseMatchPath(currentRoute()) === id)
      analyze(id)
    else
      navigate(matchPath(id))
  }
  // Yönetimden dönüşte açık maç varsa onun adresine dönülür, yoksa adres temizlenir.
  const backToMatches = () => {
    if (selectedId !== null)
      navigate(matchPath(selectedId))
    else
      resetRoute()
  }

  // silent=true: arka plan yenilemesi; listeyi "yükleniyor" durumuna sokmaz, hata olursa eski listeyi korur.
  const loadMatches = useCallback((silent: boolean, isCancelled: () => boolean = () => false) => {
    if (!silent)
      setMatchesState({ loading: true })

    // Popüler maç listesi maçlarla birlikte beklenir: filtre varsayılan açık olduğu için ayrı gelirse liste bir an "bu gün için maç yok" görünürdü. Alınamazsa (null) önceki liste korunur.
    Promise.all([getMatches(date), getPicked(date).catch(() => null)])
      .then(([data, pickedIds]) => {
        if (isCancelled())
          return

        setMatches(data)
        if (pickedIds)
          setPicked(new Set(pickedIds))

        setFetchedAt(Date.now())
        setNow(Date.now())
        setMatchesState({ loading: false })
        // İşaret yalnızca görünüm içindir; alınamazsa liste işaretsiz kalır.
        getAnalyzed(date).then(ids => { if (!isCancelled()) setAnalyzed(new Set(ids)) }).catch(() => {})
      })
      .catch((e: Error) => {
        if (isCancelled() || silent)
          return

        setMatchesState({ loading: false, error: e.message })
      })
  }, [date])

  // Refresh token da geçersizse (süresi doldu, iptal edildi) api.ts haber verir: login ekranına dön.
  useEffect(() => {
    onSessionExpired(() => setLoggedIn(false))
  }, [])

  // Giriş yapılınca üst barda gösterilecek ad ve roller alınır
  useEffect(() => {
    if (!loggedIn)
      return

    let cancelled = false
    getMe().then(data => { if (!cancelled) setMe(data) }).catch(() => { if (!cancelled) setMeFailed(true) })

    return () => { cancelled = true }
  }, [loggedIn])

  // Favori ligler kullanıcıya özgüdür; misafirde (paylaşılan hesap) yoktur. Yüklenemezse filtre favorisiz çalışır.
  useEffect(() => {
    if (!me || isGuest)
      return

    let cancelled = false
    getFavoriteLeagues().then(data => { if (!cancelled) setFavorites(data) }).catch(() => {})
    getFavoriteMatches().then(data => { if (!cancelled) setFavoriteMatches(new Set(data)) }).catch(() => {})
    // Bildirim anahtarı önceden alınır: yıldıza dokununca izin penceresi beklemeden açılsın.
    void loadPushKey()

    return () => { cancelled = true }
  }, [me, isGuest])

  // Misafir her zaman bugünü görür (önceki oturumda başka bir tarih seçilmiş olabilir)
  useEffect(() => {
    if (isGuest)
      setDate(todayInIstanbul())
  }, [isGuest])

  // Tarih değişince (veya giriş yapılınca) listeyi yükle ve lig filtresini sıfırla (yeni tarihte o lig olmayabilir)
  useEffect(() => {
    if (!loggedIn)
      return

    let cancelled = false
    setLeagues([])
    loadMatches(false, () => cancelled)

    return () => { cancelled = true }
  }, [loadMatches, loggedIn])

  // Listede olmayan seçili maçın güncel durumu; at: alındığı an (dakika etiketi buradan ilerletilir).
  const [current, setCurrent] = useState<{ match: MatchSummary; at: number } | null>(null)
  // Listeden en son görülen kopya: maç bitip listeden düştüğünde güncel durum gelene kadar saat yerine skor kalsın.
  const lastListed = useRef<MatchSummary | null>(null)

  /*
   * Canlı ya da başlama saati gelmiş ama listede hâlâ "NS" görünen maç varsa liste yenilenir. Önceden yalnızca canlı maç aranıyordu: liste maçlar başlamadan yüklendiyse hiç canlı maç görünmüyor, yenileme hiç başlamıyordu (sayfa yenilenene kadar saat, skor ve dakika eski kalıyordu).
   */
  const hasLive = useMemo(
    () => matches.some(m => isLive(m) || (m.status === 'NS' && Date.parse(m.kickoff) <= now)) || (current !== null && isLive(current.match)),
    [matches, current, now])

  // Sıradaki başlama saatinde liste bir kez yenilenir; maç hâlâ "NS" görünüyorsa yukarıdaki yenileme devralır.
  useEffect(() => {
    if (!loggedIn)
      return

    const nowMs = Date.now()
    const next = Math.min(...matches.filter(m => m.status === 'NS').map(m => Date.parse(m.kickoff)).filter(t => t > nowMs))
    if (!Number.isFinite(next))
      return

    let cancelled = false
    const timer = setTimeout(() => { setNow(Date.now()); loadMatches(true, () => cancelled) }, Math.min(next - nowMs + 5_000, 2 ** 31 - 1))

    return () => { cancelled = true; clearTimeout(timer) }
  }, [matches, loadMatches, loggedIn])

  // Canlı (ya da başlaması gereken) maç varsa: listeyi periyodik yenile ve dakika etiketini ilerlet
  useEffect(() => {
    if (!loggedIn || !hasLive)
      return

    let cancelled = false
    const stopRefresh = visibleInterval(() => loadMatches(true, () => cancelled), LIVE_REFRESH_MS)
    const stopTick = visibleInterval(() => setNow(Date.now()), CLOCK_TICK_MS)

    return () => { cancelled = true; stopRefresh(); stopTick() }
  }, [hasLive, loadMatches, loggedIn])

  // Arama metnine uyan maçlar. Lig filtresindeki sayılar da bunlardan hesaplanır ki aramayla tutarlı olsun.
  const searched = useMemo(() => {
    const q = query.trim().toLocaleLowerCase('tr')
    if (!q)
      return matches

    return matches.filter(m => [m.homeTeam, m.awayTeam, m.league, leagueName(m.league, m.country), m.country].some(s => s.toLocaleLowerCase('tr').includes(q)))
  }, [matches, query, leagueName])

  // Lig seçenekleri: aramaya uyan maçlardan, maç sayısıyla birlikte; önce favoriler, sonra alfabetik.
  // Seçili ligler aramada hiç maç içermese de listede (0) olarak kalır; yoksa seçim görünmez olurdu.
  const leagueOptions = useMemo(() => {
    const counts = new Map<string, number>()
    for (const m of searched) counts.set(leagueKey(m), (counts.get(leagueKey(m)) ?? 0) + 1)
    for (const l of leagues) if (!counts.has(l)) counts.set(l, 0)
    const fav = (k: string) => (favorites.includes(k) ? 0 : 1)

    return [...counts].sort(([a], [b]) => fav(a) - fav(b) || a.localeCompare(b, lang))
  }, [searched, leagues, favorites, lang])

  const filtered = useMemo(
    () => (leagues.length > 0 ? searched.filter(m => leagues.includes(leagueKey(m))) : searched),
    [searched, leagues])

  const pickedCount = useMemo(() => filtered.filter(m => picked.has(m.id)).length, [filtered, picked])
  // Misafir popüler maç filtresini görmez (listesi zaten bugünün tek liginin maçları; popüler seçimi diğer kullanıcılarınkinden farklı ve kafa karıştırıcı olurdu): her zaman tüm listesini görür.
  const favoritesFilter = onlyFavorites && !restricted
  // Admin dışındaki üyeler tüm maç listesini açamaz: Favorilerim seçili değilse liste her zaman popüler maçlardır.
  // Admin popüler filtresini kapatıp günün bütün maçlarını görebilir.
  // Geçmiş gün (üyede dün): API zaten yalnızca analizi olan maçları döner; popüler süzgeci uygulanmaz (açılmış diğer analizler de görünsün).
  const pastDay = date < todayInIstanbul()
  const pickedFilter = !isGuest && !favoritesFilter && (onlyPicked || !isAdmin) && !(pastDay && !anyDate)
  const favoritesCount = useMemo(() => filtered.filter(m => favoriteMatches.has(m.id)).length, [filtered, favoriteMatches])
  // Popüler filtresinde favori maçlar da görünür (kullanıcı yıldızladığı maçı listede bulabilsin).
  const shown = useMemo(
    () => (favoritesFilter ? filtered.filter(m => favoriteMatches.has(m.id))
      : pickedFilter ? filtered.filter(m => picked.has(m.id) || favoriteMatches.has(m.id)) : filtered),
    [filtered, picked, pickedFilter, favoritesFilter, favoriteMatches])
  const toggleLeagueOpen = (league: string) => setCollapsedLeagues(prev => {
    const next = new Set(prev)
    if (!next.delete(league))
      next.add(league)

    return next
  })

  // Misafir de alır (API yalnızca bugünün izinli ligindeki maçları döner): listedeki sonuç şeritleri sayfa yenilenince de görünsün. Ana sayfa kartları misafirde yine gizli (HomePanel showFeatured).
  useEffect(() => {
    if (!loggedIn) {
      setFeatured([])

      return
    }

    setFeatured(null)
    let cancelled = false
    getFeatured(date).then(data => { if (!cancelled) setFeatured(data) }).catch(() => { if (!cancelled) setFeatured([]) })

    return () => { cancelled = true }
  }, [date, loggedIn, homeRefresh])

  // Liste yenilendikçe kartlar da sessizce yenilenir: tahmin resmi 11'lerle güncellenince açık duran ana sayfada da görünsün. İlk yükleme yukarıda yapılır.
  const featuredCount = useRef(0)
  useEffect(() => { featuredCount.current = featured?.length ?? 0 }, [featured])
  useEffect(() => {
    if (!loggedIn || featuredCount.current === 0)
      return

    let cancelled = false
    getFeatured(date).then(data => { if (!cancelled) setFeatured(data) }).catch(() => undefined)

    return () => { cancelled = true }
  }, [fetchedAt, date, loggedIn])

  // Açılan maçın olasılıkları listeye de yansır (popüler olmasa da, yeni analiz edilse de).
  useEffect(() => {
    if (forecast)
      setOpenedOutcomes(prev => (prev.get(forecast.match.id) === forecast ? prev : new Map(prev).set(forecast.match.id, forecast)))
  }, [forecast])

  const outcomeMap = useMemo(() => {
    const map = new Map<number, ListOutcome>()
    for (const o of featured ?? []) map.set(o.fixtureId, o)
    for (const [id, f] of openedOutcomes) map.set(id, listOutcome(f))

    return map
  }, [featured, openedOutcomes])

  // Üst bardaki "Canlı" kısayolu: listede görünen canlı maçlar; canlı maç kalmayınca süzgeç kendiliğinden kalkar.
  const liveMatches = useMemo(() => shown.filter(isLive), [shown])
  const liveCount = liveMatches.length
  const liveFilter = liveOnly && liveCount > 0
  const listedMatches = liveFilter ? liveMatches : shown

  // Bir lig seçilince/kaldırılınca. Hiç lig kalmazsa veya listedeki tüm ligler seçilirse "Tümü"ye dönülür (filtre kalkar).
  const toggleLeague = (key: string) =>
    setLeagues(prev => {
      const next = prev.includes(key) ? prev.filter(l => l !== key) : [...prev, key]

      return leagueOptions.every(([k]) => next.includes(k)) ? [] : next
    })

  // Yıldız: ekranda hemen güncellenir; API hata verirse eski haline döner.
  const toggleFavorite = (key: string) => {
    const wasFavorite = favorites.includes(key)
    const undo = () => setFavorites(prev => (wasFavorite ? [...prev, key] : prev.filter(l => l !== key)))
    setFavorites(prev => (wasFavorite ? prev.filter(l => l !== key) : [...prev, key]))
    ;(wasFavorite ? removeFavoriteLeague(key) : addFavoriteLeague(key)).then(setFavorites).catch(undo)
  }

  /*
   * Favori maç yıldızı: ekranda hemen güncellenir, API hata verirse geri alınır. Eklemede bildirim açılır (ilk seferde tarayıcı izin ister; bu dokunuşun içinde çağrılmalı). İzin verilmezse favori geri alınır ve not bunu söyler. Sonuç notu yalnızca kullanıcıya söylenecek bir şey varsa gösterilir (sunucuda push kapalıysa not yok).
   */
  const toggleFavoriteMatch = (id: number) => {
    const wasFavorite = favoriteMatches.has(id)
    const flip = (set: ReadonlySet<number>, on: boolean) => {
      const next = new Set(set)
      if (on)
        next.add(id)
      else
        next.delete(id)

      return next
    }
    setFavoriteMatches(prev => flip(prev, !wasFavorite))
    const saved = wasFavorite ? removeFavoriteMatch(id) : addFavoriteMatch(id)
    saved
      .then(ids => setFavoriteMatches(new Set(ids)))
      .catch((e: unknown) => {
        setFavoriteMatches(prev => flip(prev, wasFavorite))
        setFavoriteError((e as Error).message)
        // Maç listesi 5 dakikada bir yenilenir; sunucu maçı bitmiş saydıysa (400) liste hemen yenilenir ki yıldız kalksın ve skor güncellensin.
        if (e instanceof ApiError && e.status === 400)
          loadMatches(true)
      })
    if (!wasFavorite)
      void enablePush(lang).then(result => {
        // İzin verilmedi (reddedildi / pencere kapatıldı): bildirimsiz favorinin anlamı yok, yıldız geri alınır. Ekleme isteği bitmeden silinirse sıra karışır; bu yüzden eklemenin sonucu beklenir (ekleme başarısızsa silinecek bir şey yok).
        if (PERMISSION_REFUSED.includes(result)) {
          setFavoriteMatches(prev => flip(prev, false))
          saved.then(() => removeFavoriteMatch(id)).then(ids => setFavoriteMatches(new Set(ids)), () => undefined)
        }

        // Her not oturumda bir kez (ör. iPhone notu her yıldızda tekrar çıkmasın).
        if (!PUSH_NOTES.includes(result) || shownPushNotes.current.has(result))
          return

        shownPushNotes.current.add(result)
        setPushNote(result)
      })
  }

  // Hızlı art arda tıklamalarda eski cevabın yenisini ezmemesi için
  const requestSeq = useRef(0)

  // Logo/site adı: admin panelinden çıkar, bugünün maçlarına döner, seçimi ve aramayı sıfırlar.
  // Lig filtresi ve favoriler korunur (kullanıcının kendi tercihi). Devam eden analiz cevabı yok sayılır.
  // Zaten ana sayfadaysa (bugün, maç / yönetim açık değil) sayfa yenilenir: maç listesi, öne çıkanlar ve isabet özeti yeniden alınır, sayfa başa kayar.
  // Ctrl / Cmd / Shift ile ya da orta tuşla tıklamada karışılmaz: tarayıcı ana sayfayı yeni sekmede / pencerede açar, bu sekme olduğu gibi kalır.
  const goHome = (e: MouseEvent) => {
    if (isPlainClick(e))
      showToday()
  }

  const showToday = () => {
    if (!showAdmin && selectedId === null && routeMatchId === null && date === todayInIstanbul()) {
      loadMatches(false)
      setHomeRefresh(n => n + 1)
      window.scrollTo({ top: 0, behavior: 'smooth' })
    }

    resetRoute()
    clearSelection()
    setDate(todayInIstanbul())
    setQuery('')
  }

  // Seçili maç kapatılır; devam eden analiz cevabı gelirse yok sayılır.
  const clearSelection = () => {
    requestSeq.current++
    setSelectedId(null)
    setForecast(null)
    setForecastState({ loading: false })
  }

  /*
   * Analizi kapalı maç (bitti, ertelendi, 60. dakika geçti; analysisClosed) için analiz istenmez: "analiz ediliyor" yazısı çıkmaz, Gemini / arama çalışmaz; panel yalnızca olayları ve notu gösterir. Maç listede yoksa (bağlantıyla açılan) durumu önce tek maç sorgusuyla öğrenilir (önbellekli, hızlı); sorgu başarısız olursa analiz istenir, backend yine 409 döner.
   */
  const analyze = async (id: number, refresh = false) => {
    const seq = ++requestSeq.current
    setSelectedId(id)
    setForecast(null)
    setForecastState({ loading: false })

    let known = matches.find(m => m.id === id) ?? (current?.match.id === id ? current.match : undefined)
    if (!known) {
      try {
        known = await getMatch(id)
        if (seq !== requestSeq.current)
          return

        setCurrent({ match: known, at: Date.now() })
      } catch {
        // Durum öğrenilemedi: analiz istenir.
      }
      // Bu sırada seçim değiştiyse (ör. misafir ana sayfaya yönlendirildi) eski istek ekranı "analiz ediliyor"a döndürmesin.
      if (seq !== requestSeq.current)
        return
    }

    if (known && analysisClosed(known, Date.now())) {
      const day = istanbulDate(new Date(known.kickoff))
      // Geçmiş günün listesine geçilmez: maç listesi bitmiş maçları göstermez, o gün boş görünürdü (bağlantıyla açılan eski maç).
      if (!refresh && day >= todayInIstanbul() && isSelectableDate(day, anyDate))
        setDate(prev => (prev === day ? prev : day))

      return
    }

    setForecastState({ loading: true })
    try {
      const result = await getForecast(id, refresh)
      if (seq !== requestSeq.current)
        return

      setForecast(result)
      setForecastState({ loading: false })
      setAnalyzed(prev => (prev.has(result.match.id) ? prev : new Set(prev).add(result.match.id)))
      // Bağlantı veya geri tuşuyla başka günün maçı açıldıysa liste o güne geçer (maç listede seçili görünsün).
      // O gün seçilebilir değilse (ör. normal kullanıcıya geçmiş bir maçın bağlantısı) maç açılır, liste olduğu günde kalır.
      if (!refresh) {
        const day = istanbulDate(new Date(result.match.kickoff))
        if (isSelectableDate(day, anyDate))
          setDate(prev => (prev === day ? prev : day))
      }
    } catch (e) {
      if (seq !== requestSeq.current)
        return

      setForecastState({ loading: false, error: (e as Error).message })
    }
  }

  /*
   * Misafir yalnızca bugünün listesindeki maçları açabilir. Başka bir maçın (ya da yönetim sayfasının) bağlantısıyla gelirse hata yerine ana sayfaya yönlendirilir; geri tuşu yasak adrese dönmesin diye adres değiştirilir (geçmişe eklenmez).
   * Yönlendirmeden sonra ana sayfa kalır: tek maç otomatik açılmaz (guestRedirected).
   */
  const guestRedirected = useRef(false)
  useEffect(() => {
    if (!isGuest || matchesState.loading || matchesState.error)
      return

    const foreign = adminRoute.admin || (routeMatchId !== null && !matches.some(m => m.id === routeMatchId))
    if (!foreign)
      return

    guestRedirected.current = true
    replaceRoute(`/${window.location.search}`)
    setRoute('')
    clearSelection()
    // clearSelection her çizimde yeni; adres ve liste değişince çalışması yeterli.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isGuest, matchesState, routeMatchId, adminRoute.admin, matches])

  // Misafirin bugün tek maçı varsa beklemeden o maçın tahmini açılır (listeden seçim gerekmez).
  // Yalnızca hiç maç seçilmemişken çalışır; arama sonucu tek maça düşünce tetiklenmesin diye tüm liste (matches) kullanılır.
  useEffect(() => {
    if (!isGuest || guestRedirected.current || matchesState.loading || matchesState.error || selectedId !== null || routeMatchId !== null || matches.length !== 1)
      return

    // Geçmişe kayıt eklenmez: geri tuşu kullanıcıyı boş ekrana değil, bir önceki sayfaya götürsün.
    replaceRoute(matchPath(matches[0].id))
    setRoute(currentRoute())
  }, [isGuest, matchesState, selectedId, routeMatchId, matches])

  // Adres değişince ekran ona uyar: /match/<id> o maçı açar; adres boşalırsa (geri tuşu) seçim kalkar.
  // Yönetim açıkken (#admin) seçim korunur ki geri dönüldüğünde aynı maç görünsün.
  // Misafir (ya da kim olduğu henüz bilinmeyen kullanıcı) için analiz, maç listesi yüklenip maç listede görülmeden başlamaz: listede olmayan maçın bağlantısında "analiz ediliyor" hiç görünmeden ana sayfaya yönlendirilir (yukarıdaki effect).
  const routeWaiting = routeMatchId !== null && restricted && (matchesState.loading || !matches.some(m => m.id === routeMatchId))
  useEffect(() => {
    if (!loggedIn || routeWaiting)
      return

    if (routeMatchId !== null) {
      if (routeMatchId !== selectedId)
        analyze(routeMatchId)
    } else if (!adminRoute.admin && selectedId !== null) {
      clearSelection()
    }

    // Yalnızca adres, giriş ve bekleme durumu değişince çalışır; selectedId/analyze eklenirse her seçimde tekrar tetiklenir.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [loggedIn, routeMatchId, adminRoute.admin, routeWaiting])

  // Admin 2FA'yı açtı: yeni token Admin rolünü ve yetkileri taşır; me yenilenince kutu kapanır, Yönetim düğmesi çıkar.
  const finishTwoFactor = async () => {
    await renewSession()
    getMe().then(setMe).catch(() => undefined)
  }

  // Ekrandaki veriler temizlenir; başka bir kullanıcı giriş yaparsa önceki oturumun verisini görmesin.
  const handleLogout = async () => {
    await logout()
    resetRoute()
    setLoggedIn(false)
    setMe(null)
    setMeFailed(false)
    setFavorites([])
    setFavoriteMatches(new Set())
    setPushNote(null)
    setFavoriteError(null)
    setGuestFavNote(false)
    shownPushNotes.current.clear()
    guestRedirected.current = false
    resetPush()
    setMatches([])
    setSelectedId(null)
    setForecast(null)
  }

  /*
   * Seçili maçın bilgisi, en güncelden başlayarak: güncel liste => tek maç sorgusu (listede yoksa) => listeden son görülen kopya => tahmindeki kopya (üretim anının durumu; ör. maç öncesi "NS"). Maç bitince liste onu çıkarır; o zaman tek maç sorgusu sonucu getirir ve başlıkta saat yerine skor + MS + İY görünür.
   */
  const listed = matches.find(m => m.id === selectedId)
  useEffect(() => { if (listed) lastListed.current = listed }, [listed])
  const fromCurrent = current?.match.id === selectedId ? current : null
  const fromLastList = !listed && lastListed.current?.id === selectedId ? lastListed.current : null
  const fromForecast = forecast?.match.id === selectedId ? forecast.match : null
  const selected = listed ?? fromCurrent?.match ?? fromLastList ?? fromForecast
  // Canlı skor/dakika yalnızca güncel kaynaktan (liste ya da tek maç sorgusu) gelen maç için gösterilir.
  const selectedFresh = listed !== undefined || fromCurrent !== null || fromLastList !== null
  const selectedFetchedAt = !listed && fromCurrent ? fromCurrent.at : fetchedAt

  // Listede olmayan maçın güncel durumu: başlama saati geçmişse ya da hiç bilinmiyorsa (bağlantıyla açılan, tahmini olmayan bitmiş maç: analiz 409 döner, başlık bu sorguyla çizilir) sorulur; canlıyken dakikada bir yinelenir, bitince durur.
  const unlistedId = !listed && selectedId != null ? selectedId : null
  const knownKickoff = (fromLastList ?? fromForecast)?.kickoff
  const kickoffPassed = knownKickoff === undefined || Date.parse(knownKickoff) <= Date.now()
  useEffect(() => {
    if (!loggedIn || unlistedId == null || !kickoffPassed)
      return

    let cancelled = false
    let timer: number | undefined
    const load = () => getMatch(unlistedId)
      .then(m => {
        if (cancelled)
          return

        setCurrent({ match: m, at: Date.now() })
        setNow(Date.now())
        if (isLive(m) || m.status === 'NS')
          timer = window.setTimeout(load, CURRENT_REFRESH_MS)
      })
      .catch(() => { /* bulunamadı / ağ hatası: tahmindeki bilgiyle kalınır */ })
    load()

    return () => { cancelled = true; window.clearTimeout(timer) }
  }, [unlistedId, kickoffPassed, loggedIn])

  // Açık analiz: maça 45 dakika kaladan (resmi 11 eksikse maç boyunca) resmi 11 ve onunla yenilenen tahmin, sayfa yenilenmeden gelir (kayıtlı tahmin okunur, AI çağrılmaz). Hata yok sayılır; sonraki turda yeniden denenir.
  useEffect(() => {
    if (!loggedIn || !forecast || forecast.match.id !== selectedId)
      return

    let cancelled = false
    const stop = visibleInterval(() => {
      if (!lineupRefreshDue(forecast, Date.now()))
        return

      getForecast(forecast.match.id)
        .then(next => { if (!cancelled && lineupRefreshed(forecast, next)) setForecast(next) })
        .catch(() => { /* ağ hatası: ekrandaki tahmin kalır */ })
    }, LINEUP_REFRESH_MS)

    return () => { cancelled = true; stop() }
  }, [forecast, selectedId, loggedIn])

  // Misafirin adı arayüz dilinde: "Misafir Kullanıcı" => MK, "Guest User" => GU.
  const userName = me ? shownUserName(me, t('guest.name')) : ''
  const initials = userInitials(userName) || '•'

  // Giriş, kayıt veya Google ile giriş başarılı olunca AuthPanel haber verir.
  if (!loggedIn) {
    return (
      <div className="app">
        <AuthPanel startWithRegister={signUpNext} onAuthenticated={() => { setSignUpNext(false); setLoggedIn(true) }} />
        <SiteFooter />
      </div>
    )
  }

  // Tarih seçimi yalnızca ana sayfada (maç bağlantısında liste tarihi değiştirilmez; ana sayfaya dönünce görünür). Zorunlu 2FA kutusu açıkken liste olmadığı için gösterilmez.
  // Masaüstünde üst barda, telefonda "Maçlar" çekmecesinin başında gösterilir (CSS: .topbar > .date-nav / .list-date).
  // Tarih seçici yalnızca "her tarihe bakabilir" yetkisinde (Admin). Üye oklarla dün ve bugün arasında geçer (dünün listesi yalnızca analizi olan, çoğu bitmiş maçlar; skorlarıyla). Misafir yalnızca günü görür.
  const today = todayInIstanbul()
  const yesterday = addDays(today, -MATCH_DAYS_BACK)
  const dateNav = me?.twoFactorRequired || showAdmin || showAccount || routeMatchId !== null ? null : restricted ? (
    <div className="date-nav">
      <span className="date-text" aria-label={t(isGuest ? 'date.guest' : 'date.label')}>{dayLabel(date, locale)}</span>
    </div>
  ) : !anyDate ? (
    <div className="date-nav">
      <button type="button" onClick={() => setDate(yesterday)} disabled={date <= yesterday} aria-label={t('date.prev')}>‹</button>
      <span className="date-text" aria-label={t('date.label')}>{dayLabel(date, locale)}</span>
      <button type="button" onClick={() => setDate(today)} disabled={date >= today} aria-label={t('date.next')}>›</button>
    </div>
  ) : (
    <div className="date-nav">
      <button type="button" onClick={() => setDate(d => clampMatchDate(shiftDate(d, -1), anyDate))} aria-label={t('date.prev')}>‹</button>
      <input type="date" value={date} onChange={e => e.target.value && setDate(clampMatchDate(e.target.value, anyDate))} aria-label={t('date.label')} />
      <button type="button" onClick={() => setDate(d => clampMatchDate(shiftDate(d, 1), anyDate))} aria-label={t('date.next')}>›</button>
    </div>
  )
  // Misafir ve o gün maç yok: arama gizlenir, telefonda liste paneli "Bir maç seçin" yerine doğrudan görünür (CSS .guest-empty).
  const guestEmpty = isGuest && !matchesState.loading && !matchesState.error && matches.length === 0

  // Telefondaki alt menü. Yönetim / hesap ekranında liste olmadığı için önce maç ekranına dönülür.
  const tab = activeTab({ ask: askOpen, list: listOpen, favorites: favoritesFilter, account: showAccount, admin: showAdmin, match: selectedId !== null || routeMatchId !== null })
  const openTab = (next: Tab) => {
    const wasOpen = tab === next
    const covered = listOpen || askOpen
    setMenuOpen(false)
    setAskOpen(false)
    setListOpen(false)
    if (next === 'home') {
      // Ana sayfanın üstünde yalnızca liste ya da sohbet açıksa onları kapatmak yeter; sayfa yenilenmez.
      if (covered && !showAdmin && !showAccount && selectedId === null && routeMatchId === null)
        return

      setLiveOnly(false)
      showToday()

      return
    }

    if (next === 'account') {
      if (isGuest)
        setMenuOpen(true)
      else
        openAccount()

      return
    }

    if (showAdmin || showAccount)
      backToMatches()

    if (next === 'ask') {
      setAskOpen(true)

      return
    }

    // Aynı sekmeye tekrar dokunmak listeyi kapatır.
    if (wasOpen)
      return

    // "Maçlar" ve "Favoriler" bütün listeyi açar; canlı süzgeci üst bardan yeniden seçilir.
    setLiveOnly(false)
    if (next === 'favorites' && isGuest)
      setGuestFavNote(true)
    else if (next === 'favorites') {
      setOnlyFavorites(true)
      setOnlyPicked(false)
    } else if (favoritesFilter) {
      setOnlyFavorites(false)
      setOnlyPicked(true)
    }

    // Misafirde o gün maç yoksa liste çekmece değil, sayfanın kendisidir.
    if (!guestEmpty)
      setListOpen(true)
  }

  return (
    <div className="app">
      <OfflineBanner />
      <ScoreAnnouncer matches={shown} />
      <header className="topbar" ref={topbarRef}>
        <h1 className="brand">
          <a href="/" className="brand-link" onClick={goHome} title={t('home')}>
            <BrandLogo />
            <span>{t('brand')}</span>
          </a>
        </h1>
        {dateNav}
        <div className="cache-actions">
          {/*
            Kısayollar: canlı maç varsa "Canlı n" (listeyi canlı maçlara süzer), favori maç varsa "★ n favori" (Favorilerim).
            Telefonda dokununca maç listesi çekmecesi de açılır; tekrar dokunmak süzgeci kaldırır.
          */}
          {/* Yapay zeka sohbeti: açık maç varsa sorular o maç içindir. Yönetim ve hesap ekranında gizli. */}
          {me && !me.twoFactorRequired && !showAdmin && !showAccount && <AskPanel matchId={routeMatchId ?? selectedId} match={selected ?? null} open={askOpen} onOpenChange={setAskOpen} />}
          {/* Açık maçta gizli: üstteki "Canlı" o maça aitmiş gibi yanıltıcı olur. İki adımlı doğrulama kurulana kadar Canlı / favori / bildirim de gizli (yönetici kısıtlı modda). */}
          {!me?.twoFactorRequired && !showAdmin && !showAccount && ((routeMatchId === null && selectedId === null) || liveFilter) && liveCount > 0 && (
            <button type="button" className={`top-chip live-chip${liveFilter ? ' is-active' : ''}`} aria-pressed={liveFilter}
              title={t('top.liveHint')} onClick={() => { setLiveOnly(!liveFilter); if (!liveFilter) setListOpen(true) }}>
              <i aria-hidden="true" />{t('top.live', { n: liveCount })}
            </button>
          )}
          {!me?.twoFactorRequired && !showAdmin && !showAccount && !restricted && favoritesCount > 0 && (
            <button type="button" className={`top-chip fav-chip${favoritesFilter ? ' is-active' : ''}`} aria-pressed={favoritesFilter}
              title={t('top.favoritesHint')} onClick={() => {
                setOnlyFavorites(!favoritesFilter)
                if (!favoritesFilter) { setOnlyPicked(false); setListOpen(true) }
              }}>
              <b aria-hidden="true">★</b>{favoritesCount}<span className="top-chip-label">{t('top.favorites')}</span>
            </button>
          )}
          {/* Bildirim tercihleri yalnızca üyelere (misafirde favori / bildirim yok). */}
          {me && !me.twoFactorRequired && !restricted && !showAdmin && (
            <NotifySettings favoriteIds={favoriteMatches} onOpenMatch={selectMatch}
              onRemoveFavorite={id => { if (favoriteMatches.has(id)) toggleFavoriteMatch(id) }} />
          )}
          {/*
            Hesap menüsü: baş harfli yuvarlak düğme; tıklanınca ad / e-posta, Yönetim, dil, tema ve Çıkış (masaüstünde düğmenin
            altında, telefonda alttan panel). Arka plana tıklamak, Esc ya da menüdeki bir eylem menüyü kapatır.
            Önbelleği silme Yönetim › Önbellek sekmesindedir.
          */}
          <button type="button" className="cache-btn profile-btn" aria-expanded={menuOpen} aria-controls="top-menu"
            aria-label={t('menu.open')} title={t('menu.open')} onClick={() => setMenuOpen(v => !v)}>
            {initials}
          </button>
          {menuOpen && <div className="top-menu-backdrop" onClick={() => setMenuOpen(false)} />}
          <div id="top-menu" className={`top-menu${menuOpen ? ' is-open' : ''}`}
            onClick={e => { if ((e.target as Element).closest('button') && !(e.target as Element).closest('.top-menu-prefs')) setMenuOpen(false) }}>
          {/* Üyede ad / e-posta "Hesabım"ı açar (Yönetim düğmesi gibi); misafirde yalnızca ad görünür. */}
          {me && (isGuest ? (
            <span className="user-info">
              <span className="user-name">{userName}</span>
            </span>
          ) : (
            <button type="button" className="user-info user-info-link" onClick={showAccount ? backToMatches : openAccount}
              aria-current={showAccount ? 'page' : undefined}>
              <span className="user-name">{userName}</span>
              {me.email && <span className="user-email" title={me.email}>{me.email}</span>}
              <span className="user-account">{t(showAccount ? 'admin.back' : 'account.open')}</span>
            </button>
          ))}
          {canAdmin && (
            <button type="button" className="cache-btn" onClick={showAdmin ? backToMatches : openAdmin}>
              {t(showAdmin ? 'admin.back' : 'admin.open')}
            </button>
          )}
          <div className="top-menu-prefs">
            <LanguageToggle />
            <ThemeToggle />
          </div>
          {/* Çıkış: masaüstünde yalnızca simge (metin title / aria-label'da), telefondaki panelde simge + "Çıkış". */}
          <button type="button" className="cache-btn icon-btn" onClick={handleLogout} title={t('logout')} aria-label={t('logout')}>
            <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
              <path d="M10 4H7a2 2 0 0 0-2 2v12a2 2 0 0 0 2 2h3" /><path d="M14 8l4 4-4 4" /><path d="M18 12H9" />
            </svg>
            <span className="menu-label" aria-hidden="true">{t('logout')}</span>
          </button>
          </div>
        </div>
      </header>

      {/* Admin için zorunlu 2FA: kurulum bitince token yenilenir, yönetim yetkileri gelir ve kutu kapanır. Kutu açıkken sayfada yalnızca o görünür (maç listesi, panel ve hesap ekranı kurulum bitene kadar gösterilmez). */}
      {me?.twoFactorRequired ? (
        <section className="tfa-required" aria-labelledby="tfa-required-title">
          <h2 id="tfa-required-title">{t('tfa.required.title')}</h2>
          <p>{t('tfa.required.text')}</p>
          <SecurityTab onDone={finishTwoFactor} />
        </section>
      ) : showAdmin && me ? <Suspense fallback={<p className="note">{t('admin.loading')}</p>}><AdminPanel me={me} tab={adminRoute.tab} onBack={backToMatches} /></Suspense>
        : showAccount && me ? <AccountPanel me={me} onDeleted={() => void handleLogout()} onBack={backToMatches} /> : (
        <main className={`layout${guestEmpty ? ' guest-empty' : ''}`}>
          <section id="match-list" ref={listSwipe} className={`fixtures${listOpen ? ' is-open' : ''}`} aria-label={t('matches.aria')}>
            <button type="button" className="cache-btn list-close" onClick={() => setListOpen(false)} aria-label={t('matches.closeList')}>✕</button>
            {dateNav && <div className="list-date">{dateNav}</div>}
            {isGuest && (
              <div className="guest-notice" role="note">
                <svg className="guest-notice-icon" viewBox="0 0 24 24" width="16" height="16" aria-hidden="true"><path fill="currentColor" d="M12 2a5 5 0 0 0-5 5v3H6a2 2 0 0 0-2 2v8a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-8a2 2 0 0 0-2-2h-1V7a5 5 0 0 0-5-5Zm-3 8V7a3 3 0 0 1 6 0v3H9Zm3 4a2 2 0 0 1 1 3.73V19h-2v-1.27A2 2 0 0 1 12 14Z"/></svg>
                <span>{t('guest.notice', { league: guestLeagueName(me?.guestLeague) })}</span>
                <button type="button" className="link-btn" onClick={handleLogout}>{t('guest.signIn')}</button>
              </div>
            )}
            {!guestEmpty && (
              <input
                className="search"
                type="search"
                placeholder={t('matches.search')}
                value={query}
                onChange={e => setQuery(e.target.value)}
              />
            )}
            {/* Lig seçimi yalnızca Admin'e (misafirde API zaten yalnızca tek lig döndürür). */}
            {!restricted && isAdmin && (
              <LeagueFilter
                options={leagueOptions}
                selected={leagues}
                total={searched.length}
                selectedCount={filtered.length}
                onSelectAll={() => setLeagues([])}
                onToggle={toggleLeague}
                favorites={favorites}
                onSelectFavorites={setLeagues}
                onToggleFavorite={toggleFavorite}
              />
            )}
            {!isGuest && (
              <button
                type="button"
                className={`picked-toggle${pickedFilter ? ' is-active' : ''}`}
                aria-pressed={pickedFilter}
                aria-label={`${t('matches.picked')} (${pickedCount})`}
                title={t('matches.pickedHint')}
                onClick={() => {
                  if (!isAdmin && pickedFilter)
                    return // Üyede popüler filtresi kapatılamaz (yalnızca Favorilerim'e geçilir)

                  setOnlyPicked(isAdmin ? !pickedFilter : true)
                  setOnlyFavorites(false)
                }}
              >
                <span className="match-analyzed" aria-hidden="true">✓</span>
                {t('matches.pickedShort')}
                <span className="picked-count">{pickedCount}</span>
              </button>
            )}
            {!restricted && (
              <button
                type="button"
                className={`picked-toggle favorites-toggle${favoritesFilter ? ' is-active' : ''}`}
                aria-pressed={favoritesFilter}
                aria-label={`${t('matches.favorites')} (${favoritesCount})`}
                title={t('matches.favoritesHint')}
                onClick={() => { setOnlyFavorites(!favoritesFilter); if (!favoritesFilter) setOnlyPicked(false) }}
              >
                <span className="fav-icon" aria-hidden="true">★</span>
                {t('matches.favoritesShort')}
                <span className="picked-count">{favoritesCount}</span>
              </button>
            )}
            {pushNote && <PushNote result={pushNote} onClose={() => setPushNote(null)} />}
            {favoriteError && (
              <div className="push-note" role="alert">
                <p>{favoriteError}</p>
                <button type="button" onClick={() => setFavoriteError(null)} aria-label={t('push.close')} title={t('push.close')}>✕</button>
              </div>
            )}
            {guestFavNote && <GuestFavoriteNote onClose={() => setGuestFavNote(false)} onSignUp={() => { setSignUpNext(true); void handleLogout() }} />}
            <MatchList
              day={date}
              matches={listedMatches}
              loading={matchesState.loading}
              error={matchesState.error}
              selectedId={selectedId}
              onSelect={selectMatch}
              fetchedAt={fetchedAt}
              now={now}
              emptyText={favoritesFilter ? t('matches.favoritesEmpty') : pickedFilter ? t('matches.pickedEmpty') : pastDay && !anyDate ? t('matches.pastEmpty') : isGuest ? t('guest.noMatches', { league: guestLeagueName(me?.guestLeague) }) : undefined}
              analyzedIds={isAdmin ? analyzed : undefined /* ✓ (analiz hazır) yalnızca Admin'e */}
              showTeamIds={isAdmin}
              favoriteIds={favoriteMatches}
              /* Misafirde favori yok: yıldız soluk görünür, dokununca üyelik notu çıkar. */
              onToggleFavorite={isGuest ? () => setGuestFavNote(true) : restricted ? undefined : toggleFavoriteMatch}
              favoriteGuest={isGuest}
              outcomes={outcomeMap}
              collapsedLeagues={collapsedLeagues}
              favoriteLeagues={isGuest ? [] : favorites}
              onToggleLeague={toggleLeagueOpen}
              expandAll={query.trim() !== '' || liveFilter}
            />
          </section>
          {listOpen && <button type="button" ref={backdropSwipe} className="fixtures-backdrop" aria-label={t('matches.closeList')} onClick={() => setListOpen(false)} />}
  
          <section className="analysis" aria-live="polite">
            {/* Maç seçilmemişken (ve açılmakta olan bir maç yokken) ana sayfa paneli; seçilince maç analizi. */}
            {!selected && routeMatchId === null && !forecastState.loading && !forecastState.error ? (
              <HomePanel key={homeRefresh} outcomes={featured} matches={matches} now={now} fetchedAt={fetchedAt} showFeatured={!isGuest} linkRecent={!isGuest} onSelect={selectMatch} />
            ) : (
              // Maç ayrıntısı + liginin puan durumu (geniş ekranda sağda, dar ekranda altta; lig usulü değilse görünmez)
              <div className="match-view">
              <Suspense fallback={<p className="note" role="status">{t('common.loading')}</p>}>
              <ForecastPanel
                match={selected}
                pending={routeMatchId !== null}
                forecast={forecast}
                loading={forecastState.loading}
                error={forecastState.error}
                onRetry={() => selectedId && analyze(selectedId, true)}
                canRetry={!isGuest}
                canReanalyze={isAdmin}
                canSeeSaved={hasPermission(me, 'accuracy.view') || (!restricted && pastDay)}
                live={selectedFresh}
                onForecastUpdate={setForecast}
                fetchedAt={selectedFetchedAt}
                now={now}
                standings={selected && !wideAside ? <LeagueTable match={selected} showSource={isAdmin} /> : undefined}
              />
              {/* Puan durumu genişte sağ sütunda; dar ekranda maç ayrıntılarının içinde bir bölüm (ForecastPanel standings). */}
              {selected && wideAside && <aside className="match-aside"><LeagueTable match={selected} showSource={isAdmin} /></aside>}
              </Suspense>
              </div>
            )}
          </section>
        </main>
      )}
      {me && !me.twoFactorRequired && <TabBar active={tab} favorites={restricted ? 0 : favoritesCount} onSelect={openTab} />}
      {loggedIn && <InstallPrompt />}
      <SiteFooter />
    </div>
  )
}