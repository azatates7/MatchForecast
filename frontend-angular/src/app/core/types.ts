import type { LocalizedText } from './i18n/i18n'

export type { LocalizedText }

export interface MatchSummary {
  id: number
  kickoff: string
  league: string
  country: string
  homeTeam: string
  awayTeam: string
  status: string
  /** Devam eden maçta oynanan dakika; başlamamış maçta null */
  elapsed?: number | null
  /** Uzatma dakikası (45+2 için 2); yoksa null */
  elapsedExtra?: number | null
  /** Skor (API-Football goals); maç başlamadıysa null. Liste yenilendikçe güncellenir. */
  homeGoals?: number | null
  awayGoals?: number | null
  /** API-Football takım id'leri (logo için); eski önbellekte veya diğer sağlayıcılarda yok */
  homeTeamId?: number | null
  awayTeamId?: number | null
  /** İlk yarı skoru; ilk yarı bitmediyse yok */
  halftimeHome?: number | null
  halftimeAway?: number | null
  // Stat (fixture.venue); hava durumu stat şehri için alınır. Eski önbellekte yok.
  venueName?: string | null
  venueCity?: string | null
  /** Hakemin ülkesinin bayrak kodu ("tr", "gb-eng"); bilinmiyorsa null */
  refereeCountry?: string | null
  /** API-Football lig numarası ve sezon (puan durumu için); eski önbellekte yok */
  leagueId?: number | null
  season?: number | null
  /** Turnuva aşaması ("Final", "Round of 16"); eski önbellekte yok */
  round?: string | null
}

/**
 * Maç olayı (canlı veya bitmiş maç). player: golü atan / kartı gören / değişiklikte GİREN; related: asist yapan / değişiklikte ÇIKAN. detail: kart gerekçesi ("Foul") veya VAR kararı ("Goal cancelled"). score: gollerde o anki skor.
 */
export interface MatchEvent {
  minute: number
  extra: number | null
  side: 'home' | 'away'
  type: MatchEventType
  player: string | null
  playerId: number | null
  related: string | null
  relatedId: number | null
  detail: string | null
  score: string | null
}

export type MatchEventType =
  | 'Goal' | 'OwnGoal' | 'PenaltyGoal' | 'MissedPenalty' | 'YellowCard' | 'RedCard' | 'SecondYellow' | 'Substitution' | 'Var'

export interface Prediction {
  rank: number
  /** İki dilli etiket, ör. { tr: "KG Var", en: "BTTS Yes" } */
  label: LocalizedText
  market: string
  selection: string
  /** Hesaplanan gerçekleşme olasılığı (0-100) */
  confidence: number
  reasoning: LocalizedText
}

export type StatMetric =
  | 'HomeGoals' | 'AwayGoals' | 'TotalGoals' | 'FirstHalfGoals'
  | 'Corners' | 'YellowCards' | 'RedCards'
  | 'SecondHalfGoals' | 'Penalties'

/** Bir Alt/Üst çizgisi; over + under = 100 */
export interface LineProbability {
  line: number
  over: number
  under: number
}

export interface StatProjection {
  metric: StatMetric
  label: LocalizedText
  /** Beklenen değer (ör. 2.6 gol) */
  expected: number
  /** Olası aralık: dağılımın ortadaki %80'i */
  rangeMin: number
  rangeMax: number
  /** Korner için her zaman boş */
  lines: LineProbability[]
  reasoning: LocalizedText
}

/** Yüzde; home + draw + away = 100. İlk yarı alanları model ilk yarı beklentisi vermediyse null */
export interface OutcomeProbabilities {
  home: number
  draw: number
  away: number
  bttsYes: number
  firstHalfHome: number | null
  firstHalfDraw: number | null
  firstHalfAway: number | null
  /** Maçta en az bir penaltı olasılığı; model vermediyse veya eski kayıtsa yok */
  penaltyYes?: number | null
  /** En olası 3 maç sonu / ilk yarı skoru (olasılığa göre azalan); eski kayıtta yok */
  likelyScores?: ScoreChance[] | null
  likelyFirstHalfScores?: ScoreChance[] | null
  /** Turu belirleyen kupa maçında turu geçme (finalde kupayı kazanma) olasılığı, uzatma ve penaltılar dahil; diğer maçlarda yok */
  qualifyHome?: number | null
  qualifyAway?: number | null
}

export interface ScoreChance {
  home: number
  away: number
  percent: number
}

/** Teknik direktörler (API-Football); bulunamayan null */
export interface MatchCoaches {
  home: string | null
  away: string | null
}

/** İlk 11: Official = resmi (API-Football, maçtan ~30 dk önce), Probable = basının muhtemel 11'i (arama) */
export interface TeamLineup {
  team: string
  formation: string | null
  players: LineupPlayer[]
  kind: 'Official' | 'Probable'
  coach?: string | null
  /** Resmi maç kadrosundaki yedekler (resmi kadroda 11 + yedek dışındaki oyuncu oynamaz); muhtemel 11'de son maçların kadrolarından muhtemel yedekler. Yoksa boş. */
  substitutes?: LineupPlayer[] | null
}

export interface LineupPlayer {
  name: string
  number?: number | null
  position?: PlayerPosition | null
  playerId?: number | null
  photo?: string | null
  /** Takımıyla bu sezonki maç başına ortalama puanı (10 üzerinden); puanı bilinmeyen oyuncuda yok */
  rating?: number | null
}

export interface ForecastResult {
  match: MatchSummary
  summary: LocalizedText
  outcomes: OutcomeProbabilities
  stats: StatProjection[]
  predictions: Prediction[]
  generatedAt: string
  /** Eksik oyuncu raporu; eski kayıtlarda yok */
  absences?: AbsenceReport | null
  /** Model ile bahis piyasasının karşılaştırması; misafire gelmez (forecast.market yetkisi verilmediyse) */
  market?: MarketComparison | null
  coaches?: MatchCoaches | null
  /** Resmi ilk 11'ler (maça yakın açıklandıysa); muhtemel 11'ler absences.lineups'ta */
  lineups?: TeamLineup[] | null
  /** true: resmi 11 tahminden sonra açıklandı, tahmin henüz onunla yenilenmedi */
  lineupsAfterForecast?: boolean
  /** Maç öncesi otomatik yeniden analizin planlandığı zaman; yoksa planlı yenileme yok veya zamanı geçti */
  preMatchRefreshAt?: string | null
  // Başlama saatindeki hava (tahmin üretilirken alınır ve prompt'a girer); alınamadıysa null.
  weather?: MatchWeather | null
  // İkinci yarı analizi: devre arasında bir kez üretilir, sonra değişmez; yoksa (veya erişim yoksa) null.
  secondHalf?: SecondHalfForecast | null
  /** Maç öncesi yenilemeden (resmi 11'le) önceki tahmin; yalnızca o yenilemede doludur ("tahmin değişti" notu). */
  previous?: { generatedAt: string; outcomes: OutcomeProbabilities } | null
  /** Gol atma ihtimalleri, yapay zekaların skorları, maçın önemi gibi ek bilgiler; eski kayıtlarda yok */
  insights?: MatchInsights | null
}

export type InsightLevel = 'Low' | 'Medium' | 'High'

/** 1 / X / 2 yüzdeleri */
export interface OutcomePercents {
  home: number
  draw: number
  away: number
}

/** Tahminin yanındaki ek bilgiler (backend: MatchInsights); verisi olmayan bölüm boş liste ya da null'dır. */
export interface MatchInsights {
  scorers: { team: string; playerId: number; player: string; goals: number; appearances: number; probability: number; doubtful: boolean }[]
  impacts: { team: string; playerId: number; player: string; contributionShare: number; doubtful: boolean; with: OutcomePercents; without: OutcomePercents }[]
  /** source / url: skor modelin kendisinden değil, bir haberden alındıysa sitesi ve adresi */
  aiScores: { provider: 'GPT' | 'Gemini' | 'Claude' | 'Grok' | 'Kumru'; home: number; away: number; source?: string | null; url?: string | null }[]
  /** Ulusal kupada yedek kadro ihtimali; lig maçında boş */
  rotation: { team: string; level: InsightLevel; reasons: RotationReason[]; rested?: number | null }[]
  /** Maçın takımlar için önemi; yalnızca lig maçında */
  stakes: TeamStakes[]
  setPieces: { team: string; cornersFor: number | null; cornersAgainst: number | null; matches: number; penaltyGoals: number; level: InsightLevel | null; penaltiesMissed?: number | null; goalTypes?: { matches: number; foot: number; header: number; penalty: number } | null }[]
  range: { low: OutcomePercents; high: OutcomePercents; level: InsightLevel; reasons: RangeReason[] } | null
}

export type RotationReason = 'LowerLeagueOpponent' | 'NextMatchSoon' | 'EuropeanNext' | 'Busy' | 'EarlyRound' | 'OfficialLineup' | 'ProbableLineup'
/** Takımın puan durumundaki konumu; puan farkları eski kayıtlarda yok (backend TeamStakes). */
export interface TeamStakes {
  team: string
  kind: StakesKind
  level: InsightLevel
  rank: number
  matchesLeft: number
  leaderGap?: number | null
  topZone?: 'Europe' | 'Promotion' | null
  inTop?: boolean | null
  topGap?: number | null
  dropGap?: number | null
}

export type StakesKind = 'Title' | 'TopPlaces' | 'Relegation' | 'Nothing' | 'Champion' | 'Relegated' | 'MidTable' | 'Early'
export type RangeReason = 'NoOfficialLineup' | 'CupEstimate' | 'NoSeasonData'

/** Takımın maç istatistikleri (devre arasında alındığında ilk yarınınkiler); sağlayıcının vermediği alan null. */
export interface TeamMatchStats {
  shots: number | null
  shotsOnTarget: number | null
  possession: number | null
  corners: number | null
  yellowCards: number | null
  redCards: number | null
  fouls: number | null
  expectedGoals: number | null
}

/**
 * Takımın oynanmış resmi maçı (backend: TeamRecentMatch; API-Football). result takımın gözünden W/D/L; goalsFor/Against uzatma dahil. opponent / isHome / goals eski önbellek kayıtlarında null olabilir.
 */
export interface TeamRecentMatch {
  kickoff: string
  competition: string
  result: 'W' | 'D' | 'L'
  fixtureId: number
  opponent: string | null
  isHome: boolean | null
  goalsFor: number | null
  goalsAgainst: number | null
  venueCity?: string | null
  /** Yolculuk: 'home' iç saha, 'bus' aynı / yakın şehirde deplasman (≤ 300 km), 'plane' uzak deplasman; bilinmiyorsa null. */
  travel?: 'home' | 'bus' | 'plane' | null
}

/** Bir takımın bu maçtan önceki son 5 resmi maçı, en yeni önce. */
export interface TeamRecentForm {
  team: string
  last: TeamRecentMatch[]
}

/** GET /api/matches/{id}/recent-form: herkese açık (misafir yalnızca bugünün izinli maçlarında). */
export interface MatchRecentForm {
  home: TeamRecentForm
  away: TeamRecentForm
}

export interface MatchStatistics {
  home: TeamMatchStats
  away: TeamMatchStats
}

// Bitmiş maçta oyuncu puanı (API-Football); takım içinde puana göre büyükten küçüğe. position: kadrodaki mevki adı.
export interface PlayerRating {
  playerId: number | null
  name: string
  photo: string | null
  position: PlayerPosition | null
  number: number | null
  minutes: number | null
  // Oynadığı hâlde puanlanmamışsa null (rozet "–")
  rating: number | null
  substitute: boolean
  captain: boolean
  goals: number
  assists: number
  /** Oyundan çıktığı / oyuna girdiği dakika; kırmızı kartla atıldıysa sentOff (maç olaylarından) */
  subbedOff?: number | null
  subbedOn?: number | null
  sentOff?: boolean
}

/*
 * Takım içinde sıra: ilk 11 kaleciden hücuma, ardından oyuna girenler (giriş sırasıyla). homeFormation / awayFormation: ilk 11 resmi kadro sırasıyla dizildiyse diziliş (saha görünümü için), yoksa null (liste görünümü).
 */
/** Hakem istatistiğindeki maç türü, iki takımın gücünden (güçlü / orta / zayıf); BigMatch: iki güçlü takım. */
export type RefereeCategory =
  | 'All' | 'BigMatch' | 'StrongVsAverage' | 'StrongVsWeak' | 'AverageVsAverage' | 'AverageVsWeak' | 'WeakVsWeak'

/** Hakemin bir maç türündeki maçları; "üst" daha güçlü ya da puan durumunda yukarıdaki takım. Kart / penaltı olay yoksa null. */
export interface RefereeCategoryStats {
  category: RefereeCategory
  matches: number
  goalsPerMatch: number | null
  yellowPerMatch: number | null
  redPerMatch: number | null
  penaltiesPerMatch: number | null
  strongerWins: number
  strongerDraws: number
  strongerLosses: number
  strongerYellowPerMatch: number | null
  weakerYellowPerMatch: number | null
  strongerPenalties: number | null
  weakerPenalties: number | null
  /** Ev sahibi / deplasman dağılımı (güçten bağımsız); eski önbellek kayıtlarında yok. */
  homeWins?: number
  homeDraws?: number
  homeLosses?: number
  homeYellowPerMatch?: number | null
  awayYellowPerMatch?: number | null
  homePenalties?: number | null
  awayPenalties?: number | null
}

/** Hakemin bu sezon bu ligdeki maçlarının türe göre özeti (API-Football). matchCategory: bu maçın türü; bilinmiyorsa null. */
export interface RefereeRecord {
  referee: string
  league: string
  matchCategory: RefereeCategory | null
  categories: RefereeCategoryStats[]
}

export interface MatchPlayerRatings {
  home: PlayerRating[]
  away: PlayerRating[]
  homeFormation?: string | null
  awayFormation?: string | null
}

// Puan durumu satırı (API-Football /standings). form: son maçlar en eskiden en yeniye ("WWDLW").
export interface StandingRow {
  rank: number
  teamId: number | null
  team: string
  logo: string | null
  played: number
  win: number
  draw: number
  lose: number
  goalsFor: number
  goalsAgainst: number
  goalsDiff: number
  points: number
  form: string | null
  description: string | null
  /** Canlı maçın anlık skoru, takımın golü önce ("2-1" = önde); rakip ve dakika. Canlı maçı yoksa null. */
  liveScore?: string | null
  liveVs?: string | null
  liveMinute?: number | null
  /** Canlı skorlarla sıra değişimi (+ yükseldi, − düştü) */
  rankChange?: number | null
}

// Maçın liginin puan durumu (maçın grubu; group yalnızca lig adından farklıysa)
export interface LeagueStandings {
  league: string
  group: string | null
  rows: StandingRow[]
  /** Oynanan maçların anlık skorları tabloya işlendi (canlı puan durumu) */
  live?: boolean
}

/** İkinci yarı analizi (backend SecondHalfForecast). Yüzdeler 0-100. */
export interface SecondHalfForecast {
  generatedAt: string
  halftimeHome: number
  halftimeAway: number
  expectedHomeGoals: number
  expectedAwayGoals: number
  goalYes: number
  over15: number
  finalHome: number
  finalDraw: number
  finalAway: number
  bothTeamsScore: number
  likelyFinalScores: ScoreChance[]
  nextGoalHome: number
  nextGoalAway: number
  noMoreGoals: number
  expectedCorners: number
  cornersLine: number
  cornersOver: number
  expectedYellowCards: number
  yellowCardsLine: number
  yellowCardsOver: number
  summary: LocalizedText
  firstHalf: MatchStatistics | null
}

export type MarketKey = 'home' | 'draw' | 'away' | 'over25' | 'bttsYes' | 'fhHome' | 'fhDraw' | 'fhAway'

/** Bir seçenek için model, piyasa (marjı çıkarılmış, bahis şirketlerinin ortalaması) ve harman olasılıkları (%) */
export interface MarketLine {
  key: MarketKey
  model: number
  market: number
  blended: number
  averageOdd: number
}

export interface MarketComparison {
  bookmakers: number
  /** Harmanda piyasanın payı (%) */
  marketWeightPercent: number
  lines: MarketLine[]
  /** Resmi 11 sonrası yenilemede ortalama oranın ilk tahmindeki orandan hareketi; yoksa alan gelmez. */
  movement?: OddsMove[] | null
}

export interface OddsMove {
  key: MarketKey
  from: number
  to: number
  fromAt: string
}

/** Bir seçeneğin piyasa fiyatı (bahis şirketlerinin ortalaması). */
export interface MarketPrice {
  /** Marjı çıkarılmış olasılık (0-1) */
  probability: number
  averageOdd: number
}

/** Bahis şirketlerinin ortalama maç öncesi oranları; şirket adı verilmez. Oranı olmayan seçenek null. */
export interface MarketOdds {
  bookmakers: number
  home: MarketPrice | null
  draw: MarketPrice | null
  away: MarketPrice | null
  over25: MarketPrice | null
  under25: MarketPrice | null
  bttsYes: MarketPrice | null
  bttsNo: MarketPrice | null
  firstHalfHome: MarketPrice | null
  firstHalfDraw: MarketPrice | null
  firstHalfAway: MarketPrice | null
  updatedAt: string | null
}

export interface AuthConfigResponse {
  googleClientId: string | null
  guestLoginEnabled: boolean
  /** Dil seçilmemişse açılacak dil, bağlanılan ülkeye göre (TR => tr, DE => de, diğer => en); ülke bilinmiyorsa null */
  defaultLang?: 'tr' | 'en' | 'de' | null
  /** Misafirin göreceği lig ("Ülke / Lig"), giriş ekranındaki "Bugünün ... maçları" notu için */
  guestLeague?: string | null
}

export interface TokenResponse {
  accessToken: string
  tokenType: string
  expiresAt: string
  refreshToken: string
  refreshTokenExpiresAt: string
}

// Giriş yapmış kullanıcı (üst bardaki ad ve misafir kısıtları için)
export interface MeResponse {
  userName: string
  displayName: string | null
  roles: string[]
  /** Etkin yetki anahtarları (ör. "cache.clear"); token yenilenince güncellenir */
  permissions: string[]
  /** Üst barda adın altında gösterilir; misafirde ve e-postası olmayan hesapta null */
  email?: string | null
  /** Admin ama 2FA kapalı: yönetim yetkileri 2FA açılana kadar verilmez, kurulum kutusu gösterilir */
  twoFactorRequired?: boolean
  /** Misafirin görebileceği lig ("Turkey / Süper Lig", Türkiye dışından "England / Premier League"); misafir değilse null */
  guestLeague?: string | null
  /** "Hesabım": bu hesap döneminin açılış anı (yeniden kayıtta güncellenir) ve ilk kayıt anı; misafirde null */
  createdAt?: string | null
  // Şifresi var mı (yoksa yalnızca Google ile giriş; "Şifreyi değiştir" mevcut şifre sormaz)
  hasPassword?: boolean
}

/** API ile aynı kural: Admin her yetkiye sahiptir. Yalnızca görünüm içindir; asıl kontrol API'dedir. */
export const hasPermission = (me: MeResponse | null, key: string): boolean =>
  !!me && (me.roles.includes('Admin') || (me.permissions ?? []).includes(key))

/** Sistem yetki anahtarları (backend: PermissionKeys) */
export const PERMISSIONS = {
  usersView: 'users.view',
  usersManage: 'users.manage',
  rolesManage: 'roles.manage',
  permissionsManage: 'permissions.manage',
  groupsManage: 'groups.manage',
  cacheClear: 'cache.clear',
  forecastRefresh: 'forecast.refresh',
  appSettingsManage: 'app-settings.manage',
  aiUsageView: 'ai-usage.view',
  accuracyView: 'accuracy.view',
  matchesAnyDate: 'matches.any-date',
  kafkaManage: 'kafka.manage',
  jobsManage: 'jobs.manage',
  matchesManage: 'matches.manage'
} as const

// ---- Admin paneli (kullanıcı / rol / grup / yetki yönetimi) ----

export interface UserResponse {
  id: number
  userName: string
  email: string
  displayName: string | null
  isActive: boolean
  emailConfirmed: boolean
  createdAt: string
  updatedAt: string | null
  lastLoginAt: string | null
  /** Doğrudan atanmış rol adları */
  roles: string[]
  /** Üyesi olduğu grup adları */
  groups: string[]
  /** Etkin yetkiler (doğrudan + grup rolleri; Admin => tümü), salt okunur */
  permissions: string[]
  /** Kullanıcı hesabını silmiş (yumuşak silme; aynı e-postayla yeniden kayıtta geri açılır) */
  isDeleted?: boolean
}

export interface CreateUserRequest {
  userName: string
  email: string
  displayName: string | null
  password: string
}

export interface UpdateUserRequest {
  email: string
  displayName: string | null
  isActive: boolean
}

export interface RoleResponse {
  id: number
  name: string
  description: string | null
  /** Admin, User, Guest: adı değiştirilemez, silinemez */
  isSystem: boolean
  /** Admin: tüm yetkilere örtük olarak sahip; permissionIds boş ve düzenlenemez */
  hasAllPermissions: boolean
  permissionIds: number[]
  userCount: number
  groupCount: number
}

export interface RoleRequest {
  name: string
  description: string | null
}

export interface GroupResponse {
  id: number
  name: string
  description: string | null
  roleIds: number[]
  memberIds: number[]
}

export interface GroupRequest {
  name: string
  description: string | null
}

export interface PermissionResponse {
  id: number
  /** "alan.işlem" (ör. users.view); JWT'deki perm claim'i */
  key: string
  name: string
  nameEn: string
  description: string | null
  /** Kodun kontrol ettiği yetki: anahtarı değişmez, silinemez */
  isSystem: boolean
  roleIds: number[]
}

export interface CreatePermissionRequest {
  key: string
  name: string
  nameEn: string
  description: string | null
}

/** key null ise anahtar değişmez (sistem yetkilerinde değiştirilemez) */
export interface UpdatePermissionRequest {
  key: string | null
  name: string
  nameEn: string
  description: string | null
}

export type FootballSourceName = 'ApiFootball' | 'Bzzoiro'

/** Futbol verisi kaynağı seçimi ve durumu (yönetim paneli). Anahtar hiçbir zaman dönmez, yalnızca kayıtlı olup olmadığı bilinir. */
export interface FootballSource {
  matches: FootballSourceName
  players: FootballSourceName
  odds: FootballSourceName
  hasBzzoiroKey: boolean
  linkedFixtures: number
  linkedTeams: number
  quotaLimit: number | null
  quotaRemaining: number | null
}

/** Bzzoiro'da olmayıp API-Football'dan eklenen seçili takım maçları. */
export interface FootballGap {
  active: boolean
  days: {
    date: string
    checkedAt: string | null
    failed: boolean
    matches: { id: number; homeTeam: string; awayTeam: string; league: string; kickoff: string; hasOdds: boolean; hasLineups: boolean }[]
  }[]
}

export interface CacheClearResponse {
  deletedKeys: number
}

export interface PasswordResponse {
  password: string
  length: number
}

// ---- AI kullanım raporu (GET /api/ai-usage, ai-usage.view) ----

export interface AiUsageTotals {
  calls: number
  failures: number
  inputTokens: number
  outputTokens: number
  estimatedCostUsd: number
  averageDurationMs: number
  /** Google araması (eksik oyuncu araştırması) sorgu sayısı */
  searchQueries: number
  /** Tahmini üretilen maç; aynı maçın birkaç tahmini tek sayılır */
  forecastFixtures: number
}

export interface AiUsageDaily {
  /** İstanbul tarihi, "yyyy-MM-dd" */
  date: string
  /** "Forecast" tahmin üretimi | "Absences" eksik oyuncu araması */
  purpose: AiUsagePurpose
  provider: string
  model: string
  calls: number
  failures: number
  inputTokens: number
  outputTokens: number
  searchQueries: number
  estimatedCostUsd: number
  /** Maç sayısı; tahminde maç yalnızca son tahmininin satırında sayılır */
  fixtures: number
}

export type AiUsagePurpose = 'Forecast' | 'Absences' | 'SecondHalf' | 'Ask'

/**
 * Art arda yapılan AI çağrılarının tek satırı (aynı tür + sağlayıcı + model; çağrılar arası en çok 10 dk). calls 1 ise tekil, birden çoksa toplu çalışma.
 * start: ilk çağrının başladığı, end: son çağrının bittiği an (ISO, İstanbul ofsetli); elapsedMs = end − start; fixtures: maç sayısı; tahminde maç yalnızca son tahmininin satırında sayılır.
 */
export interface AiUsageRun {
  start: string
  end: string
  purpose: AiUsagePurpose
  provider: string
  model: string
  calls: number
  failures: number
  fixtures: number
  inputTokens: number
  outputTokens: number
  searchQueries: number
  estimatedCostUsd: number
  elapsedMs: number
}

/** Bu ayın Google araması sayacı (dönemden bağımsız). limit 0 = sınırsız; used >= limit iken eksik oyuncu araması durur. */
export interface AiUsageSearchMonth {
  used: number
  limit: number
  freeQuota: number
}

/** API-Football günlük istek kotası (son API-Football cevabının başlıklarından); updatedAt sonrası istekler sayılmamıştır. */
export interface ApiFootballQuota {
  limit: number
  remaining: number
  updatedAt: string
}

export interface AiUsageReport {
  from: string
  to: string
  totals: AiUsageTotals
  daily: AiUsageDaily[]
  /** Zaman aralıklı çalışmalar (en yeni önce, en çok 300); eski API'de yok */
  runs?: AiUsageRun[] | null
  searchMonth: AiUsageSearchMonth
  /** Henüz API-Football isteği yapılmadıysa null */
  apiFootball: ApiFootballQuota | null
  /** Seçilen dönemin API-Football istekleri (kayıtlar 30 gün tutulur) */
  apiFootballRequests?: ApiFootballRequests | null
  /** İkinci futbol verisi kaynağı (Bzzoiro); hiç kullanılmadıysa null */
  bzzoiro?: ApiFootballQuota | null
  bzzoiroRequests?: ApiFootballRequests | null
}

export interface ApiFootballRequests {
  requests: number
  failures: number
  averageDurationMs: number
  endpoints: { endpoint: string; requests: number; failures: number; averageDurationMs: number }[]
  daily: { date: string; requests: number; failures: number }[]
  recent: ApiFootballRequestLog[]
}

export interface ApiFootballRequestLog {
  at: string
  endpoint: string
  query: string | null
  statusCode: number
  success: boolean
  error: string | null
  durationMs: number
  remaining: number | null
}

// ---- Kafka DLQ (yönetim paneli; kafka.manage) ----

/** DLQ'daki tek mesaj. match/kickoff gövdeden okunur (bozuksa null, preview gövdenin başı). replayedAt: panelden yeniden işlendiği an. */
export interface KafkaDlqMessage {
  partition: number
  offset: number
  timestamp: string
  fixtureId: number
  match: string | null
  kickoff: string | null
  error: string | null
  preview: string | null
  replayedAt: string | null
}

/** enabled=false: Kafka kapalı. truncated=true: yalnızca en yeni kayıtlar listede. */
export interface KafkaDlqReport {
  enabled: boolean
  topic: string
  total: number
  pending: number
  truncated: boolean
  messages: KafkaDlqMessage[]
  /** Açık mesaj kuyruğu: "Kafka" ya da "RabbitMQ". RabbitMQ'da partition 0, offset DLQ kaydının kimliği. */
  broker: string
}

/** Test hatası: bozuk test mesajının yazıldığı kuyruk / topic. */
export interface DlqTestResult {
  broker: string
  destination: string
}

export interface KafkaDlqPurgeResult {
  deleted: number
}

// ---- Zamanlanmış işler: gece maç analizi (jobs.manage) ----

export interface DailyForecastRun {
  startedAt: string
  finishedAt: string
  /** true: elle başlatıldı, tahminler yeniden üretildi */
  force: boolean
  /** Elle başlatanın kullanıcı adı; zamanlanmış çalışmada null */
  triggeredBy: string | null
  total: number
  generated: number
  alreadyCached: number
  failed: string[]
}

export interface DailyForecastProgress {
  startedAt: string
  force: boolean
  triggeredBy: string | null
  total: number
  done: number
  current: string | null
}

/** Gece analizine her zaman alınan takım (GET /api/admin/jobs/popular-teams). createdBy: ekleyen; ilk listede null. */
export interface PopularTeam {
  teamId: number
  name: string
  createdAt: string
  createdBy: string | null
}

/**
 * Maç bilgisi düzeltmesi (yönetim paneli => Maç bilgileri; GET/PUT /api/admin/match-info). broadcast: elle girilen yayıncı (null = düzeltme yok); detectedBroadcast: araştırmanın bulduğu (yalnızca tek maç sorgusunda). updatedAt/By: düzeltme yoksa null.
 */
export interface MatchInfo {
  fixtureId: number
  matchLabel: string
  league: string | null
  kickoff: string | null
  broadcast: string | null
  detectedBroadcast: string | null
  updatedAt: string | null
  updatedBy: string | null
}

export interface DailyForecastJobStatus {
  enabled: boolean
  /** Her gün çalışma saatleri, sıralı ("00:15", "12:15") */
  times: string[]
  /** Yalnızca saat listesine çevrilemeyen eski bir cron kullanılıyorsa dolu */
  cron: string | null
  timeZone: string
  nextRun: string | null
  /** Saatleri panelden en son değiştiren ve zamanı; hiç değiştirilmediyse null */
  scheduleUpdatedBy: string | null
  scheduleUpdatedAt: string | null
  running: DailyForecastProgress | null
  /** Son çalışmalar, en yeni önce (en fazla 3) */
  recentRuns: DailyForecastRun[]
  /** Maç öncesi tekil yenileme: açık mı, kaç dk kala ve son çalışmaları (en fazla 5) */
  preMatchEnabled?: boolean
  preMatchMinutes?: number
  recentPreMatchRuns?: DailyForecastRun[] | null
}

export interface KafkaDlqReplayResult {
  replayed: number
  skipped: number
  failed: number
}

// Eksik oyuncu raporu (maç günü resmi açıklamalardan; backend: AbsenceReport).
// state: "Preliminary" maç günü değil, şu ana kadar açıklananlar tarandı (ön bilgi; günde bir ve maç günü yeniden taranır) | "Ready" maç günü tarandı | "Pending" ön bilgi kapalı (eksikler maç günü netleşir) | "Unavailable" alınamadı
export interface AbsenceReport {
  state: 'Pending' | 'Preliminary' | 'Ready' | 'Unavailable'
  players: TeamAbsence[]
  sources: AbsenceSource[]
  checkedAt: string | null
  /** Aynı maç günü aramasında bulunan hakem; bulunamadıysa null (bölüm gösterilmez). */
  referee?: RefereeInfo | null
  /** Aynı aramada bulunan takım formu ve son maç tarihi (maç bağlamı kartı); bulunamayan takım listede yok. */
  form?: TeamForm[] | null
  /** Aynı aramada bulunan muhtemel 11'ler */
  lineups?: TeamLineup[] | null
  /** Maçı Türkiye'de yayınlayan kanal ("beIN SPORTS 1"); bulunamazsa null (başlıkta gösterilmez). */
  broadcast?: string | null
}

/**
 * Takımın bu sezonki formu (backend: TeamForm; API-Football). Bulunamayan alanlar null. last5: en yeni önce W/D/L.
 * leaguePosition ve venue*: puan durumundan; venue* bu maçtaki sahaya göre (ev sahibi iç saha, deplasman takımı deplasman).
 * lastMatchDate (YYYY-MM-DD) / lastMatchCompetition: bu maçtan önceki son resmi maç (dinlenme süresi buradan).
 */
export interface TeamForm {
  team: string
  last5: string | null
  leaguePosition: number | null
  venueMatches: number | null
  venueGoalsFor: number | null
  venueGoalsAgainst: number | null
  lastMatchDate?: string | null
  lastMatchCompetition?: string | null
  /** Kadronun toplam piyasa değeri (euro, backend'deki statik liste); takım listede yoksa null. */
  squadValueEur?: number | null
  /** Bu maçtaki sahaya göre (ev sahibi iç saha, deplasman takımı deplasman) maç öncesi son en çok 5 LİG maçının sonucu, en yeni önce; kupa ve Avrupa maçları sayılmaz. */
  venueForm?: string | null
  /** Maç öncesi seriler (üst üste); son 10 maçla sınırlı. */
  streaks?: FormStreaks | null
  /** Bu sezonun öne çıkan oyuncuları (ilk 11'de en çok başlayanlar ve golcüler). */
  keyPlayers?: KeyPlayer[] | null
  /** last5'in maçları (rakip, saha, skor), en yeni önce; eski kayıtlarda ve yapay zekanın bulduğu formda yok. */
  recent?: TeamRecentMatch[] | null
  /** Bu maçtan sonraki ilk resmi maç (maçın önceliği); bilinmiyorsa yok. */
  nextMatch?: TeamNextMatch | null
  /**
   * Resmi ilk 11'de olmayan düzenli oyuncular (sakat / cezalı değil, dinlendirilmiş olabilir). Resmi 11 açıklanmadıysa yok; boş dizi "rotasyon yok" demektir.
   */
  restedRegulars?: string[] | null
  /** Son 5 resmi maçın xG ortalaması: atılan / rakibe verilen ve kaç maçın verisi olduğu (API-Football expected_goals; yeterli veri yoksa yok). */
  xgFor?: number | null
  xgAgainst?: number | null
  xgMatches?: number | null
}

/** Takımın bu maçtan sonraki ilk resmi maçı (API-Football). */
export interface TeamNextMatch {
  kickoff: string
  competition: string
  fixtureId: number
  opponent: string | null
  isHome: boolean | null
}

export interface FormStreaks {
  wins: number
  unbeaten: number
  scoring: number
  cleanSheets: number
  winless: number
  conceding: number
}

/** Takımın öne çıkan oyuncusu; teamMatches takımın sezondaki en yüksek maç sayısı (ilk 11 oranı için). */
export interface KeyPlayer {
  playerId: number
  name: string
  starts: number
  teamMatches: number
  goals: number
  assists: number
  rating: number | null
  /** Takımda lider olduğu alanlar; değeri 0 olan alanda lider yoktur. */
  roles?: KeyPlayerRole[] | null
}

export type KeyPlayerRole = 'topScorer' | 'topAssister' | 'topTackler' | 'topInterceptor' | 'topDribbler'

/**
 * Hakem ve kart eğilimi; bulunamayan alanlar null (gösterilmez). Ortalamalar maç başına, matches dayandıkları maç sayısı.
 * strictness backend'de sarı kart ortalamasından hesaplanır: Strict >= 5, Lenient < 3.5, arası Balanced.
 */
export interface RefereeInfo {
  name: string
  matches: number | null
  yellowPerMatch: number | null
  redPerMatch: number | null
  penaltiesPerMatch: number | null
  foulsPerMatch: number | null
  style: LocalizedText | null
  strictness: 'Strict' | 'Balanced' | 'Lenient' | null
  /** Maça atanan VAR ve yardımcı VAR (AVAR) hakemi; açıklanmadıysa null (gösterilmez). */
  var?: string | null
  avar?: string | null
  /** Hakem fotoğrafı (Wikimedia Commons) ve atıf / lisans sayfası; bulunamazsa null (gösterilmez). */
  photo?: string | null
  photoSource?: string | null
  /** Hakemin ülkesinin bayrak kodu (web aramasından); API-Football ülke vermezse kullanılır. */
  country?: string | null
}

// status: "Suspended" cezalı | "NotInSquad" kadroda yok (UEFA listesi, kontenjan, teknik karar) | "Injured" sakat | "Doubtful" şüpheli playerId/position/number/photo: takım kadrosunda (API-Football) eşleşen oyuncu; eşleşmediyse null (ekranda baş harfler).
export interface TeamAbsence {
  team: string
  player: string
  status: 'Suspended' | 'NotInSquad' | 'Injured' | 'Doubtful'
  reason: LocalizedText
  playerId?: number | null
  position?: PlayerPosition | null
  number?: number | null
  photo?: string | null
}

export type PlayerPosition = 'Goalkeeper' | 'Defender' | 'Midfielder' | 'Attacker'

export interface AbsenceSource {
  title: string
  url: string
}

// ---- Tahmin isabeti (GET /api/accuracy, accuracy.view) ----
// Oranlar yüzde (0-100, 1 ondalık); örnek yoksa null. Brier: 0 kusursuz, 0,667 tahminsiz, 2 en kötü.
export interface AccuracyTotals {
  forecasts: number
  evaluated: number
  pending: number
  void: number
  excluded: number
  resultHits: number
  resultAccuracy: number | null
  brierScore: number | null
  picks: number
  pickHits: number
  pickHitRate: number | null
  averageConfidence: number | null
  unsettledPicks: number
}

export interface AccuracyBucket {
  from: number
  to: number
  picks: number
  hits: number
  hitRate: number | null
  averageConfidence: number | null
}

export interface AccuracyMarket {
  market: string
  label: LocalizedText
  picks: number
  hits: number
  hitRate: number | null
  averageConfidence: number | null
  /** Brier skoru (0–1, küçük olan daha iyi); eski önbellekte yok */
  brier?: number | null
}

/** Aynı maçlarda model / piyasa / harman olasılıklarının Brier skoru (küçük olan daha iyi). key: result (1X2, 0–2), over25, bttsYes (0–1). */
export interface AccuracySource {
  key: 'result' | 'over25' | 'bttsYes'
  label: LocalizedText
  matches: number
  model: number
  market: number
  blended: number
}

/** Tahmin sürümüne göre seçilmiş tahmin isabeti (ör. "v2+cal+base"; sürümsüz eski kayıtlar "legacy"). */
export interface AccuracyVersion {
  version: string
  matches: number
  picks: number
  hits: number
  hitRate: number | null
  averageConfidence: number | null
  brier: number | null
}

export type AccuracyGroupKey = 'WithAbsences' | 'WithoutAbsences'

export interface AccuracyGroup {
  key: AccuracyGroupKey
  matches: number
  resultHits: number
  resultAccuracy: number | null
  picks: number
  pickHits: number
  pickHitRate: number | null
}

export type ResultOutcome = 'Home' | 'Draw' | 'Away'

export interface AccuracyMatch {
  fixtureId: number
  kickoff: string
  league: string
  homeTeam: string
  awayTeam: string
  score: string
  halfTimeScore: string | null
  predictedResult: ResultOutcome
  predictedProbability: number
  resultHit: boolean
  picks: number
  pickHits: number
  hadAbsences: boolean
  /** Öne çıkan (ilk sıradaki) tahmin ve sonucu; sonucu belirlenemiyorsa ya da API vermiyorsa yok */
  topPick?: { label: LocalizedText; confidence: number; hit: boolean } | null
}

export interface AccuracyReport {
  from: string
  to: string
  totals: AccuracyTotals
  calibration: AccuracyBucket[]
  markets: AccuracyMarket[]
  byAbsences: AccuracyGroup[]
  recent: AccuracyMatch[]
  sources?: AccuracySource[] | null
  versions?: AccuracyVersion[] | null
}

// ---- İki adımlı doğrulama (/api/auth/2fa, /api/me/2fa) ----

/** Şifre (veya Google) doğru ama 2FA açık: token yerine bu döner; kod completeTwoFactor ile gönderilir. */
/** POST /api/auth/register (202): kod e-postaya gönderildi; expiresAt'e kadar /register/verify ile girilmeli. */
export interface RegistrationPending {
  email: string
  expiresAt: string
  codeLength: number
}

export interface TwoFactorChallenge {
  twoFactorRequired: true
  twoFactorToken: string
  expiresAt: string
  /** Kodu girme süresi (sn). */
  expiresInSeconds?: number
}

export interface TwoFactorStatus {
  enabled: boolean
  recoveryCodesLeft: number
}

/** GET /api/me/phone: yöneticinin kurtarma telefonu. Numaranın kendisi sunucuda yalnızca hash olarak tutulur; burada yalnızca maskeli hali ("+90 5** *** ** 67") gelir. */
export interface PhoneStatus {
  hint: string | null
  verified: boolean
  /** Kodu gönderilmiş ama henüz doğrulanmamış yeni numara (maskeli) ve kodun son geçerlilik anı */
  pendingHint: string | null
  pendingExpiresAt: string | null
}

/** SMS kodu gönderildi (yönetici telefon değişikliği veya SMS ile şifre kurtarma). */
export interface PhoneCodeSent {
  hint: string
  expiresAt: string
  codeLength: number
}

export interface TwoFactorSetup {
  /** Elle girmek için Base32 anahtar (4'lü gruplar) */
  secret: string
  otpAuthUri: string
  /** img src'ye verilecek QR (data URI) */
  qrCodePng: string
}

export interface TwoFactorRecoveryCodes {
  recoveryCodes: string[]
}

// Başlama saatindeki hava (Open-Meteo). conditions: zorlu koşul kodları; doluysa tahmine etki etmiştir.
export type WeatherCondition = 'heavyRain' | 'snow' | 'storm' | 'wind' | 'heat' | 'cold'

export interface MatchWeather {
  city: string
  temperature: number
  precipitation: number
  windSpeed: number
  windGusts: number | null
  weatherCode: number
  conditions: WeatherCondition[]
  severe: boolean
}

/** Ana sayfa "Günün öne çıkan maçları" kartı: hazır tahminin maç sonucu olasılıkları (%). Backend: FeaturedOutcome */
export interface FeaturedOutcome {
  fixtureId: number
  home: number
  draw: number
  away: number
  /** Türkiye'deki yayıncı kanal (tahmin araştırmasından); bulunamadıysa null. */
  broadcast: string | null
  /** Maç büyüklüğü puanı (backend FeaturedImportance: Gemini'nin küresel ilgi puanı 0-100, yoksa lig); büyük olan önce. */
  importance: number
  /** Maçta Popüler takımlar listesindeki bir takım var: kartlarda büyüklükten önce seçilir (6 kartın içinde olur). */
  popular: boolean
  /** Tahmin resmi 11'lerle üretildi */
  withLineups?: boolean
  /** Tahmin listesinin ilki (maç sayfasındaki "Öne çıkan tahmin") */
  topPick?: { label: LocalizedText; confidence: number } | null
  /** En olası maç sonu skoru ("2-1") */
  likelyScore?: string | null
}

/** Maç listesi satırındaki 1/X/2 yüzdeleri ve en güçlü tahmin */
export type ListOutcome = Pick<FeaturedOutcome, 'home' | 'draw' | 'away' | 'topPick'>

export interface AccuracySummaryMarket {
  market: string
  label: LocalizedText
  picks: number
  hitRate: number | null
}

/** Ana sayfa isabet şeridi (son {days} gün, seçilmiş tahminler); örnek azsa pickHitRate null ve şerit gizlenir. */
export interface AccuracySummary {
  days: number
  picks: number
  pickHitRate: number | null
  markets: AccuracySummaryMarket[]
  /** Son değerlendirilen maçlar (en yeni önce, en fazla 5). */
  recent: AccuracyMatch[]
  /** Son 14 günün günlük isabeti (eskiden yeniye); az tahminli günde hitRate null (çizgide boşluk). */
  daily?: AccuracyDay[] | null
  /** "%70–79 dediklerimizin %72'si tuttu": en çok örneği olan %60+ güven aralığı; yeterli örnek yoksa null. */
  calibration?: AccuracyBucket | null
  /** Değerlendirilen maç sayısı ve maç sonucu (1X2) tahmininin isabeti; maç sayısı azsa resultAccuracy null. */
  resultMatches?: number
  resultAccuracy?: number | null
  /** Güven aralığına göre isabet (ana sayfadaki "Ortalamalar"); seçilmiş tahmin azsa yok. */
  buckets?: AccuracyBucket[] | null
  /** Tahmin türüne göre isabet, en çok tahmin yapılan önce; seçilmiş tahmin azsa yok. */
  marketStats?: AccuracyMarket[] | null
  /** recent'in sonraki sayfasının imleci (getAccuracyRecent); başka maç yoksa null, eski önbellekte yok. */
  recentNext?: string | null
}

/** "Son değerlendirilen maçlar" listesinin bir sayfası (en yeni önce); nextCursor son sayfada null. */
export interface AccuracyRecentPage {
  items: AccuracyMatch[]
  nextCursor: string | null
}

export interface AccuracyDay {
  date: string
  picks: number
  hits: number
  hitRate: number | null
}

/** Bitmiş maçta kayıtlı tahminin sonucu ("Tahmin nasıl sonuçlandı ?"). hit null: karar verilemedi (ör. sarı kart verisi yok). */
export interface SettledPick {
  rank: number
  label: LocalizedText
  market: string
  selection: string
  confidence: number
  hit: boolean | null
}

/** Giriş ekranının sol bölümü (GET /api/accuracy/summary/showcase, token istemez). */
export interface LoginShowcase {
  days: number
  picks: number
  /** Seçilmiş tahmin isabeti (%); örnek azsa null (kart gösterilmez) */
  pickHitRate: number | null
  /** Son değerlendirilen maç ve tahmininin sonucu */
  lastMatch: LoginShowcaseMatch | null
}

export interface LoginShowcaseMatch {
  fixtureId: number
  kickoff: string
  league: string
  homeTeam: string
  awayTeam: string
  settlement: MatchSettlement
}

export interface MatchSettlement {
  fixtureId: number
  homeGoals: number
  awayGoals: number
  halfTimeHomeGoals: number | null
  halfTimeAwayGoals: number | null
  generatedAt: string
  /** false: tahmin maç başladıktan sonra üretilmiş. */
  beforeKickoff: boolean
  withLineups: boolean
  expectedHome: number | null
  expectedAway: number | null
  picks: SettledPick[]
  hits: number
  settled: number
  /** Beklenen ilk yarı / maç sonucu (1-X-2'nin en olasısı) ve tuttu mu; halkadaki sayıma girmez. Eski kayıtta firstHalf yok. */
  firstHalf?: SettledOutcome | null
  fullTime?: SettledOutcome | null
}

export interface SettledOutcome {
  outcome: 'home' | 'draw' | 'away'
  probability: number
  /** null: karar verilemedi (ilk yarı skoru yok) */
  hit: boolean | null
  /** Beklenen skor ("2-1"): sonuçla uyumlu en olası skor; eski kayıtta yok */
  score?: string | null
}

/** Favori maç bildirim tercihleri (hesaba bağlı, tüm cihazlar); ikisi de varsayılan açık. */
export interface NotificationSettings {
  /** Kadrolar açıklanınca */
  lineups: boolean
  /** Maç başlayınca */
  kickoff: boolean
  goals: boolean
  redCards: boolean
  /** Varsayılan kapalı */
  halfTime: boolean
  /** Maç bitince, tahmin sonucuyla */
  fullTime: boolean
}

/** Favori maç bildiriminin durumu: gönderildi, bekliyor, kullanıcı o türü kapattı. */
export type NotifyStatus = 'sent' | 'pending' | 'off'

/** Bildirimi hâlâ beklenen favori maç (zil paneli; GET /api/me/favorite-matches/pending). */
export interface PendingFavorite {
  fixtureId: number
  homeTeam: string
  awayTeam: string
  /** Başlama (İstanbul saati, ofsetli) */
  kickoff: string
  lineupsStatus: NotifyStatus
  kickoffStatus: NotifyStatus
}

/** Yapay zeka sohbetinde cevabın dayandığı kayıt (backend: AskSource). */
export interface AskSource {
  /** 'cache' hazır tahmin, 'database' kayıtlı tahmin, 'similar' takımların geçmiş maçı, 'fixture' tahmini olmayan maç */
  kind: 'cache' | 'database' | 'similar' | 'fixture'
  fixtureId: number
  match: string
}

/** POST /api/ask */
export interface AskResponse {
  answer: string
  sources: AskSource[]
}
