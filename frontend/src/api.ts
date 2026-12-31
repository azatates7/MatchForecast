import type {
  AskResponse,
  AccuracyReport,
  AccuracyRecentPage,
  AccuracySummary,
  AiUsageReport,
  RefereeRecord, MarketOdds,
  AuthConfigResponse, LoginShowcase, CacheClearResponse, FootballGap, FootballSource, CreatePermissionRequest, CreateUserRequest, ForecastResult, GroupRequest, GroupResponse,
  DlqTestResult, KafkaDlqPurgeResult, KafkaDlqReplayResult, KafkaDlqReport, DailyForecastJobStatus, FeaturedOutcome,
  TwoFactorChallenge, TwoFactorRecoveryCodes, TwoFactorSetup, TwoFactorStatus, PhoneCodeSent, PhoneStatus,
  LeagueStandings, MatchCoaches, MatchEvent, MatchInfo, MatchPlayerRatings, MatchRecentForm, MatchSettlement, MatchStatistics, MatchSummary, MeResponse, NotificationSettings, PasswordResponse, PendingFavorite, PermissionResponse, PopularTeam, RegistrationPending, RoleRequest, RoleResponse, TokenResponse, UpdatePermissionRequest,
  UpdateUserRequest, UserResponse
} from './types'
import { getLang, t } from './i18n/i18n'
import { apiUrl } from './apiBase'

/*
 * Oturum:
 * - Access token yalnızca bellekte tutulur (kısa ömürlü; XSS ile kalıcı olarak ele geçirilemez).
 * - Refresh token localStorage'da tutulur ki sayfa yenilenince tekrar giriş gerekmesin. Bedeli: XSS olursa okunabilir.
 *   Daha güvenli seçenek httpOnly cookie'dir (backend değişikliği gerekir).
 * - Access token yoksa veya 401 alınırsa refresh token ile yenisi alınır; o da başarısız olursa oturum kapanır ve onSessionExpired ile uygulamaya haber verilir (login ekranı gösterilir).
 */
const REFRESH_KEY = 'matchforecast.refreshToken'

// Her istekte seçili dil gönderilir; API hata mesajlarını (ProblemDetails.detail) bu dilde döner.
const apiFetch = (url: string, init: RequestInit = {}) =>
  fetch(apiUrl(url), { ...init, headers: { ...(init.headers as Record<string, string> | undefined), 'Accept-Language': getLang() } })

let accessToken: string | null = null
// Aynı anda 401 alan istekler TEK bir refresh çağrısını paylaşır. Refresh token tek kullanımlık olduğu için iki kez gönderilirse backend bunu "çalınmış token" sayar ve kullanıcının tüm oturumlarını kapatır.
let refreshing: Promise<string | null> | null = null
let sessionExpiredHandler: (() => void) | null = null

export const onSessionExpired = (handler: () => void) => { sessionExpiredHandler = handler }

// localStorage gizli pencerede/engellendiğinde hata fırlatabilir; bu durumda oturum yalnızca sayfa açıkken sürer.
const readRefreshToken = (): string | null => {
  try { return localStorage.getItem(REFRESH_KEY) } catch { return null }
}

const saveSession = (t: TokenResponse) => {
  accessToken = t.accessToken
  try { localStorage.setItem(REFRESH_KEY, t.refreshToken) } catch { /* yalnızca bellekte kalır */ }
}

const clearSession = () => {
  accessToken = null
  try { localStorage.removeItem(REFRESH_KEY) } catch { /* yok say */ }
}

export const hasSession = () => accessToken !== null || readRefreshToken() !== null

/**
 * API hatası: mesaj ProblemDetails'in "detail" alanı; status ve ek alanlar (ör. silinmiş hesapta accountDeleted, userName, email) çağıranın özel durumları ayırt etmesi için.
 */
export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly problem: Record<string, unknown> | null) {
    super(message)
  }
}

async function readJson<T>(res: Response): Promise<T> {
  if (!res.ok) {
    // API ProblemDetails döner; "detail" alanı kullanıcıya gösterilebilir mesajdır.
    const problem = await res.json().catch(() => null)
    // Model doğrulama hataları (400) "detail" yerine "errors" alanında gelir; ilk mesaj gösterilir.
    const validation = problem?.errors ? Object.values(problem.errors as Record<string, string[]>).flat()[0] : undefined
    throw new ApiError(problem?.detail ?? validation ?? t('api.failed', { status: res.status }), res.status, problem)
  }

  // 204 No Content (PUT/DELETE) gövde içermez
  if (res.status === 204)
    return undefined as T

  return res.json() as Promise<T>
}

const postJson = (url: string, body: unknown) =>
  apiFetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) })

// Token gelirse oturum açılır ve null döner; hesapta iki adımlı doğrulama açıksa challenge döner (kod completeTwoFactor ile).
async function finishLogin(res: Response): Promise<TwoFactorChallenge | null> {
  const body = await readJson<TokenResponse | TwoFactorChallenge>(res)
  if ('twoFactorRequired' in body && body.twoFactorRequired)
    return body

  saveSession(body as TokenResponse)

  return null
}

export async function login(username: string, password: string): Promise<TwoFactorChallenge | null> {
  return finishLogin(await postJson('/api/auth/token', { username, password }))
}

// Giriş ikinci adımı: authenticator kodu veya kurtarma kodu.
export async function completeTwoFactor(twoFactorToken: string, code: string): Promise<void> {
  saveSession(await readJson<TokenResponse>(await postJson('/api/auth/2fa', { twoFactorToken, code })))
}

// Giriş ekranı ayarları (Google Client ID). Token gerektirmez.
export const getAuthConfig = async (): Promise<AuthConfigResponse> =>
  readJson<AuthConfigResponse>(await apiFetch('/api/auth/config'))

// Giriş ekranının sol bölümü: 30 günlük isabet ve son değerlendirilen maçın tahmin sonucu. Token gerektirmez.
export const getLoginShowcase = async (): Promise<LoginShowcase> =>
  readJson<LoginShowcase>(await apiFetch('/api/accuracy/summary/showcase'))

// Kayıt iki adımlı: register e-postaya 6 haneli kod gönderir (hesap henüz açılmaz); verifyRegistration kod doğruysa hesabı açar ve doğrudan giriş yapılmış olur. Kod 3 dakika geçerlidir; aynı bilgilerle register yeniden çağrılırsa yeni kod gider.
export async function register(userName: string, email: string, password: string, displayName: string): Promise<RegistrationPending> {
  const body = { userName, email, password, displayName: displayName || null }

  return readJson<RegistrationPending>(await postJson('/api/auth/register', body))
}

export async function verifyRegistration(email: string, code: string): Promise<void> {
  saveSession(await readJson<TokenResponse>(await postJson('/api/auth/register/verify', { email, code })))
}

export async function loginWithGoogle(idToken: string): Promise<TwoFactorChallenge | null> {
  return finishLogin(await postJson('/api/auth/google', { idToken }))
}

// Şifresiz misafir girişi: yalnızca bugünün Süper Lig (Türkiye dışından Premier League) maçları görülür (kısıtlar API'de).
export async function loginAsGuest(): Promise<void> {
  saveSession(await readJson<TokenResponse>(await postJson('/api/auth/guest', {})))
}

// E-posta kayıtlı olmasa da başarılı döner (hangi e-postaların kayıtlı olduğu anlaşılmasın).
export async function forgotPassword(email: string): Promise<void> {
  const res = await postJson('/api/auth/forgot-password', { email })
  if (!res.ok)
    await readJson(res)
}

// SMS ile şifre kurtarma (yalnızca kurtarma telefonu doğrulanmış yöneticiler). 1. adım: bilgiler eşleşmese de aynı yanıt döner (hangi hesabın yönetici olduğu anlaşılmasın).
export async function startPhoneRecovery(email: string, phone: string): Promise<PhoneCodeSent> {
  return readJson<PhoneCodeSent>(await postJson('/api/auth/phone-recovery', { email, phone }))
}

// 2. adım: kod doğruysa şifre sıfırlama token'ı döner; e-postadaki bağlantıyla aynı resetPassword akışında kullanılır.
export async function verifyPhoneRecovery(email: string, code: string): Promise<string> {
  return (await readJson<{ resetToken: string }>(await postJson('/api/auth/phone-recovery/verify', { email, code }))).resetToken
}

export async function resetPassword(token: string, password: string): Promise<void> {
  const res = await postJson('/api/auth/reset-password', { token, password })
  if (!res.ok)
    await readJson(res)
}

// Sunucudaki refresh token iptal edilir; istek başarısız olsa bile yerel oturum kapanır.
export async function logout(): Promise<void> {
  const refreshToken = readRefreshToken()
  clearSession()
  if (refreshToken)
    await postJson('/api/auth/revoke', { refreshToken }).catch(() => undefined)
}

// Yetkiler değişince (ör. Admin 2FA'yı açtı) yeni token alınır; mevcut access token yetkileri eski haliyle taşır.
export const renewSession = async (): Promise<boolean> => {
  accessToken = null

  return (await refreshAccessToken()) !== null
}

function refreshAccessToken(): Promise<string | null> {
  if (!refreshing) {
    refreshing = (async () => {
      const refreshToken = readRefreshToken()
      if (!refreshToken)
        return null

      const res = await postJson('/api/auth/refresh', { refreshToken }).catch(() => null)
      if (!res?.ok) {
        // 401: refresh token geçersiz/süresi dolmuş -> oturum biter. Ağ hatasında oturum korunur, sonra tekrar denenir.
        if (res?.status === 401)
          clearSession()

        return null
      }

      const tokens = await res.json() as TokenResponse
      saveSession(tokens)

      return tokens.accessToken
    })().finally(() => { refreshing = null })
  }

  return refreshing
}

function sessionExpired(): never {
  clearSession()
  sessionExpiredHandler?.()
  throw new Error(t('api.sessionExpired'))
}

// body verilirse JSON olarak gönderilir (POST/PUT)
const send = (url: string, token: string, method: string, body?: unknown) =>
  apiFetch(url, {
    method,
    headers: body === undefined
      ? { Authorization: `Bearer ${token}` }
      : { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  })

async function request<T>(url: string, method = 'GET', body?: unknown): Promise<T> {
  let token = accessToken ?? await refreshAccessToken()
  if (!token)
    sessionExpired()

  let res = await send(url, token, method, body)

  if (res.status === 401) {
    // Access token süresi dolmuş: bir kez yenileyip tekrar dene. Başka bir istek zaten yenilediyse onu kullan.
    if (accessToken === token)
      accessToken = null

    token = accessToken ?? await refreshAccessToken()
    if (!token)
      sessionExpired()

    res = await send(url, token, method, body)
    if (res.status === 401)
      sessionExpired()
  }

  return readJson<T>(res)
}

export const getMatches = (date: string) =>
  request<MatchSummary[]>(`/api/matches?date=${date}`)

// Tahmini önbellekte hazır (anında açılan) maçların ID'leri; listede işaretlenir.
export const getAnalyzed = (date: string) =>
  request<number[]>(`/api/matches/analyzed?date=${date}`)

// "Günün popüler maçları": o günün son gece analizi çalışmasının hazırladığı maçlar (✓ olan diğer maçlar dahil değil).
export const getPicked = (date: string) =>
  request<number[]>(`/api/matches/picked?date=${date}`)

// Ana sayfa (maç seçilmemişken): popüler maçların hazır 1/X/2 olasılıkları (AI çağrılmaz) ve son 30 günün isabet özeti.
export const getFeatured = (date: string) =>
  request<FeaturedOutcome[]>(`/api/matches/featured?date=${date}`)
// Yapay zekaya soru: kayıtlı analizlerden cevap. fixtureId: açık (ya da sohbette son konuşulan) maç.
export const askAi = (question: string, fixtureId: number | null) =>
  request<AskResponse>('/api/ask', 'POST', { question, fixtureId })
export const getAccuracySummary = () => request<AccuracySummary>('/api/accuracy/summary')
// "Son değerlendirilen maçlar": imleçten (önceki sayfanın son satırı) sonraki sayfa; imleç yoksa ilk sayfa.
export const getAccuracyRecent = (before: string | null) =>
  request<AccuracyRecentPage>(`/api/accuracy/summary/recent${before ? `?before=${encodeURIComponent(before)}` : ''}`)

export const getForecast = (id: number, refresh = false) =>
  request<ForecastResult>(`/api/matches/${id}/forecast${refresh ? '?refresh=true' : ''}`)

// İkinci yarı analizini üretir (yalnızca devre arasında, maç başına bir kez); üretilmişse aynısı döner.
export const createSecondHalf = (id: number) =>
  request<ForecastResult>(`/api/matches/${id}/second-half`, 'POST')

// Canlı / bitmiş maçın olayları (gol, kart, değişiklik, penaltı, VAR); başlamamış maçta boş liste.
// Tek maçın güncel durumu (skor, dakika, İY); listede olmayan seçili maç için.
export const getMatch = (id: number) =>
  request<MatchSummary>(`/api/matches/${id}`)

export const getMatchEvents = (id: number) =>
  request<MatchEvent[]>(`/api/matches/${id}/events`)

// Canlı / bitmiş maçın takım istatistikleri; bitmiş maçta herkese, canlıda yalnızca Admin (diğerlerine 403). Başlamamış maçta 204 => undefined.
export const getMatchStatistics = (id: number) =>
  request<MatchStatistics | undefined>(`/api/matches/${id}/statistics`)

// İki takımın maç öncesi son 5 maçı (API-Football); herkese açık (misafir yalnızca bugünün izinli maçlarında). Takım numarası yoksa 204 => undefined.
export const getRecentForm = (id: number) =>
  request<MatchRecentForm | undefined>(`/api/matches/${id}/recent-form`)

// Bitmiş maçta oyuncu puanları (herkese açık); maç bitmediyse ya da puan henüz yoksa 204 => undefined.
export const getMatchRatings = (id: number) =>
  request<MatchPlayerRatings | undefined>(`/api/matches/${id}/ratings`)

// Hakemin bu sezonki maçlarının türe göre özeti (büyük maç, güçlü – zayıf, orta – zayıf ...). Hakem yoksa 204 => undefined.
export const getRefereeRecord = (id: number) =>
  request<RefereeRecord | undefined>(`/api/matches/${id}/referee-record`)

// İki takımın teknik direktörü (herkese açık; tahminden bağımsız): maça 90 dk kala ve sonrasında resmi 11'deki ad, yoksa API-Football kaydı. Bulunamazsa 204 => undefined.
export const getMatchCoaches = (id: number) =>
  request<MatchCoaches | undefined>(`/api/matches/${id}/coaches`)

// Analizi kapalı maçta (bitti, 60. dk geçti…) kayıtlı son tahmin; bitmiş ya da 60. dakikayı geçmiş maçta herkese açık. Kayıt yoksa 204 => undefined.
export const getSavedForecast = (id: number) =>
  request<ForecastResult | undefined>(`/api/matches/${id}/forecast/saved`)

// Ortalama piyasa oranları; bu maça oran yoksa 204 => undefined.
export const getMarketOdds = (id: number) =>
  request<MarketOdds | undefined>(`/api/matches/${id}/market-odds`)

// Bitmiş maçta kayıtlı tahminin sonucu (seçenek seçenek tuttu / tutmadı); tahmin ya da skor yoksa 204 => undefined.
export const getMatchSettlement = (id: number) =>
  request<MatchSettlement | undefined>(`/api/matches/${id}/settlement`)

// Maçın liginin puan durumu (herkese açık); lig usulü olmayan turnuvada ya da veri yoksa 204 => undefined.
export const getMatchStandings = (id: number) =>
  request<LeagueStandings | undefined>(`/api/matches/${id}/standings`)

export const getMe = () =>
  request<MeResponse>('/api/me')

// "Hesabım" › Hesabı sil: yumuşak silme, tüm oturumlar kapanır (aynı e-postayla kayıt hesabı geri açar).
export const deleteAccount = () => request<void>('/api/me', 'DELETE')

// "Hesabım" › Şifreyi değiştir: sunucu diğer oturumları kapatır ve bu oturum için yeni token döner.
// Şifresi olmayan (yalnızca Google ile giren) hesapta currentPassword boş gönderilir.
export async function changePassword(currentPassword: string | null, newPassword: string): Promise<void> {
  saveSession(await request<TokenResponse>('/api/me/password', 'POST', { currentPassword, newPassword }))
}

// Silinmiş hesaba doğru bilgilerle giriş (410): kayıt formunu dolduracak ad ve e-posta; başka hata ise null.
export const deletedAccountOf = (e: unknown): { userName: string; email: string } | null =>
  e instanceof ApiError && e.status === 410 && e.problem?.['accountDeleted'] === true
    ? { userName: String(e.problem['userName'] ?? ''), email: String(e.problem['email'] ?? '') }
    : null

export const clearCache = () =>
  request<CacheClearResponse>('/api/cache', 'DELETE')

export const getFootballSource = () => request<FootballSource>('/api/football-source')

export const updateFootballSource = (body: Pick<FootballSource, 'matches' | 'players' | 'odds'> & { bzzoiroKey: string | null }) =>
  request<FootballSource>('/api/football-source', 'PUT', body)

export const getFootballGap = () => request<FootballGap>('/api/football-source/gap')

// Gece saatini beklemeden API-Football'da arar.
export const checkFootballGap = () => request<FootballGap>('/api/football-source/gap', 'POST')

// Kullanıcının favori ligleri ("Ülke / Lig" anahtarları). Ekleme/silme güncel listeyi döner.
const favoriteLeaguesUrl = (league: string) => `/api/me/favorite-leagues?league=${encodeURIComponent(league)}`

export const getFavoriteLeagues = () =>
  request<string[]>('/api/me/favorite-leagues')

export const addFavoriteLeague = (league: string) =>
  request<string[]>(favoriteLeaguesUrl(league), 'PUT')

export const removeFavoriteLeague = (league: string) =>
  request<string[]>(favoriteLeaguesUrl(league), 'DELETE')

// Favori maçlar (maç listesindeki yıldız; misafire kapalı). Ekleme/silme güncel fikstür id listesini döner.
export const getFavoriteMatches = () =>
  request<number[]>('/api/me/favorite-matches')

// Bildirimi hâlâ beklenen favoriler (zil paneli ve rozet): takımlar, saat, kadro / başlama bildirim durumu.
export const getPendingFavorites = () =>
  request<PendingFavorite[]>('/api/me/favorite-matches/pending')

export const addFavoriteMatch = (id: number) =>
  request<number[]>(`/api/me/favorite-matches/${id}`, 'PUT')

export const removeFavoriteMatch = (id: number) =>
  request<number[]>(`/api/me/favorite-matches/${id}`, 'DELETE')

// Favori maç bildirim tercihleri (kadrolar açıklanınca / maç başlayınca); misafire kapalı.
export const getNotificationSettings = () =>
  request<NotificationSettings>('/api/me/notification-settings')

export const saveNotificationSettings = (body: NotificationSettings) =>
  request<NotificationSettings>('/api/me/notification-settings', 'PUT', body)

// Web Push: VAPID açık anahtarı (push kapalıysa 204 => undefined), tarayıcı aboneliğinin kaydı / silinmesi, deneme bildirimi.
export const getPushPublicKey = () =>
  request<{ publicKey: string } | undefined>('/api/push/public-key')

export const savePushSubscription = (body: { endpoint: string; p256dh: string; auth: string; language: string }) =>
  request<void>('/api/push/subscription', 'PUT', body)

export const deletePushSubscription = (endpoint: string) =>
  request<void>(`/api/push/subscription?endpoint=${encodeURIComponent(endpoint)}`, 'DELETE')

export const sendTestPush = () =>
  request<{ sent: number }>('/api/push/test', 'POST')

/*
 * Admin paneli. Yetkiler API'de kontrol edilir (users.view / users.manage / roles.manage / groups.manage / permissions.manage); yetkisiz istek 403 ve ProblemDetails mesajıyla hata fırlatır.
 * Atama uçları (…/roles, …/groups, …/users, …/permissions) listeyi verilen id'lerle değiştirir.
 */
export const getUsers = () => request<UserResponse[]>('/api/users')
export const createUser = (body: CreateUserRequest) => request<UserResponse>('/api/users', 'POST', body)
export const updateUser = (id: number, body: UpdateUserRequest) => request<void>(`/api/users/${id}`, 'PUT', body)
// Kullanıcının tüm açık oturumlarını kapatır
export const setUserPassword = (id: number, password: string) => request<void>(`/api/users/${id}/password`, 'PUT', { password })
export const deleteUser = (id: number) => request<void>(`/api/users/${id}`, 'DELETE')
export const setUserRoles = (id: number, roleIds: number[]) => request<void>(`/api/users/${id}/roles`, 'PUT', { roleIds })
export const setUserGroups = (id: number, groupIds: number[]) => request<void>(`/api/users/${id}/groups`, 'PUT', { groupIds })

export const getRoles = () => request<RoleResponse[]>('/api/roles')
export const createRole = (body: RoleRequest) => request<RoleResponse>('/api/roles', 'POST', body)
export const updateRole = (id: number, body: RoleRequest) => request<void>(`/api/roles/${id}`, 'PUT', body)
// force=false iken role atanmış kullanıcı/grup varsa API 409 döner
export const deleteRole = (id: number, force = false) => request<void>(`/api/roles/${id}${force ? '?force=true' : ''}`, 'DELETE')
export const setRolePermissions = (id: number, permissionIds: number[]) => request<void>(`/api/roles/${id}/permissions`, 'PUT', { permissionIds })

export const getGroups = () => request<GroupResponse[]>('/api/groups')
export const createGroup = (body: GroupRequest) => request<GroupResponse>('/api/groups', 'POST', body)
export const updateGroup = (id: number, body: GroupRequest) => request<void>(`/api/groups/${id}`, 'PUT', body)
export const deleteGroup = (id: number) => request<void>(`/api/groups/${id}`, 'DELETE')
export const setGroupRoles = (id: number, roleIds: number[]) => request<void>(`/api/groups/${id}/roles`, 'PUT', { roleIds })
export const setGroupUsers = (id: number, userIds: number[]) => request<void>(`/api/groups/${id}/users`, 'PUT', { userIds })

export const getPermissions = () => request<PermissionResponse[]>('/api/permissions')
export const createPermission = (body: CreatePermissionRequest) => request<PermissionResponse>('/api/permissions', 'POST', body)
export const updatePermission = (id: number, body: UpdatePermissionRequest) => request<void>(`/api/permissions/${id}`, 'PUT', body)
export const deletePermission = (id: number) => request<void>(`/api/permissions/${id}`, 'DELETE')

// Kayıt ekranında, giriş yapılmadan kullanılır; token gerektirmez.
export const generatePassword = async (length = 16): Promise<PasswordResponse> =>
  readJson<PasswordResponse>(await apiFetch(`/api/password?length=${length}`))

// AI kullanım raporu (yalnızca ai-usage.view; Admin örtük olarak sahip)
export const getAiUsage = (days: number) => request<AiUsageReport>(`/api/ai-usage?days=${days}`)

// Tahmin isabet raporu (yalnızca accuracy.view; Admin örtük olarak sahip)
export const getAccuracy = (days: number) => request<AccuracyReport>(`/api/accuracy?days=${days}`)

// Kafka DLQ (kafka.manage): listeleme ve yeniden işleme.
export const getKafkaDlq = () => request<KafkaDlqReport>('/api/admin/kafka/dlq')
export const replayKafkaDlq = (partition: number, offset: number) =>
  request<KafkaDlqReplayResult>(`/api/admin/kafka/dlq/${partition}/${offset}/replay`, 'POST')
export const replayAllKafkaDlq = () => request<KafkaDlqReplayResult>('/api/admin/kafka/dlq/replay-all', 'POST')
// Tek kayıt listeden kaldırılır (Kafka tek mesaj silmez); "tümünü sil" DLQ'yu Kafka'dan kalıcı olarak boşaltır.
export const dismissKafkaDlq = (partition: number, offset: number) =>
  request<void>(`/api/admin/kafka/dlq/${partition}/${offset}`, 'DELETE')
export const purgeKafkaDlq = () => request<KafkaDlqPurgeResult>('/api/admin/kafka/dlq', 'DELETE')
// Bilerek bozuk test mesajı ana kuyruğa; tüketici onu hata nedeniyle DLQ'ya taşır.
export const sendDlqTest = () => request<DlqTestResult>('/api/admin/kafka/dlq/test', 'POST')

// Zamanlanmış işler (jobs.manage): gece maç analizinin durumu ve elle çalıştırma (tahminleri yeniden üretir).
export const getDailyForecastJob = () => request<DailyForecastJobStatus>('/api/admin/jobs/daily-forecasts')
// force=true: hepsini yeniden üret ("Şimdi çalıştır"); false: hedefleri yeniden seç, yalnızca tahmini olmayanları üret
export const runDailyForecastJob = (force = true) =>
  request<{ jobId: string }>(`/api/admin/jobs/daily-forecasts/run?force=${force}`, 'POST')
// İkinci yarı analizi işi zamanlanmaz; devre arasındaki (analizi olan) maçlar için elle başlatılır.
export const runHalfTimeJob = () => request<{ jobId: string }>('/api/admin/jobs/half-time/run', 'POST')
export const updateDailyForecastSchedule = (times: string[]) =>
  request<void>('/api/admin/jobs/daily-forecasts/schedule', 'PUT', { times })
// Gece analizine her zaman alınan takımlar (API-Football takım numarası + ad).
export const getPopularTeams = () => request<PopularTeam[]>('/api/admin/jobs/popular-teams')
export const addPopularTeam = (teamId: number, name: string) =>
  request<PopularTeam>('/api/admin/jobs/popular-teams', 'POST', { teamId, name })
export const removePopularTeam = (teamId: number) => request<void>(`/api/admin/jobs/popular-teams/${teamId}`, 'DELETE')

// Maç bilgilerini elle düzeltme (yayıncı kanalı). Boş broadcast ile kaydetmek düzeltmeyi kaldırır.
export const getMatchInfos = () => request<MatchInfo[]>('/api/admin/match-info')
export const getMatchInfo = (fixtureId: number) => request<MatchInfo>(`/api/admin/match-info/${fixtureId}`)
export const saveMatchInfo = (fixtureId: number, broadcast: string) =>
  request<MatchInfo>(`/api/admin/match-info/${fixtureId}`, 'PUT', { broadcast })
export const removeMatchInfo = (fixtureId: number) => request<void>(`/api/admin/match-info/${fixtureId}`, 'DELETE')

// Kendi hesabının iki adımlı doğrulaması (yönetim paneli => Güvenlik).
export const getTwoFactor = () => request<TwoFactorStatus>('/api/me/2fa')
export const setupTwoFactor = () => request<TwoFactorSetup>('/api/me/2fa/setup', 'POST')
export const enableTwoFactor = (code: string) => request<TwoFactorRecoveryCodes>('/api/me/2fa/enable', 'POST', { code })
export const disableTwoFactor = (code: string) => request<void>('/api/me/2fa/disable', 'POST', { code })
export const regenerateRecoveryCodes = (code: string) =>
  request<TwoFactorRecoveryCodes>('/api/me/2fa/recovery-codes', 'POST', { code })

// Yöneticinin kendi kurtarma telefonu (yönetim paneli => Güvenlik). Yönetici değilse 403. Numara SMS koduyla doğrulanınca kaydedilir; silme yok.
export const getPhone = () => request<PhoneStatus>('/api/me/phone')
export const startPhoneChange = (phone: string) => request<PhoneCodeSent>('/api/me/phone', 'POST', { phone })
export const verifyPhoneChange = (code: string) => request<PhoneStatus>('/api/me/phone/verify', 'POST', { code })