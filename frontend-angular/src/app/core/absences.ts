import type {
  AbsenceReport, AbsenceSource, ForecastResult, LocalizedText, MatchPlayerRatings, MatchSummary, PlayerPosition, PlayerRating, RefereeCategory, RefereeInfo, RefereeRecord, StatProjection, TeamAbsence,
  TeamForm, TeamLineup, LineupPlayer, KeyPlayer, KeyPlayerRole, TeamRecentMatch, Prediction, AccuracySummary, ScoreChance
} from './types'
import type { MessageKey } from './i18n/messages'
import { apiUrl } from './apiBase'

/*
 * Lig / turnuva adı ekrandaki dilde. Adlar API'den tek dilde gelir; yalnızca Türkiye Kupası çevrilir ("Turkish Cup", "Türkischer Pokal"), diğer adlar olduğu gibi kalır.
 * Metnin içinde de tutar: "Turkey / Türkiye Kupası", "Ziraat Türkiye Kupası · Süper Lig". Yalın "Cup" ancak ülke Türkiye ise bu kupadır.
 */
const TURKISH_CUP = /(?:Ziraat )?(?:Türkiye Kupası|Turkiye Kupasi|Turkish Cup)/gi
export function leagueText(name: string, t: (key: MessageKey) => string, country?: string | null): string {
  if (/^cup$/i.test(name) && country === 'Turkey')
    return t('league.turkishCup')

  return name.replace(/^Turkey \/ Cup$/i, 'Turkey / Turkish Cup').replace(TURKISH_CUP, t('league.turkishCup'))
}

/*
 * Eksik oyuncuları ev/deplasman takımına göre gruplar ve etiketler. Saf mantık; React ve Angular aynı dosyayı kullanır (frontend/src/Absences.ts = frontend-angular/src/app/core/absences.ts).
 * Liste maç günü resmi açıklamalardan backend'de çıkarılır; durumlar: Cezalı, Kadroda yok, Sakat, Şüpheli.
 */
export type AbsenceKind = 'suspended' | 'not-in-squad' | 'injured' | 'doubtful'

export interface Absence {
  player: string
  kind: AbsenceKind
  reason: LocalizedText
  /** Kadrodan gelen fotoğraf adresi; yoksa (veya yüklenemezse) baş harfler gösterilir. */
  photo: string | null
  initials: string
  position: PlayerPosition | null
  number: number | null
  /** API-Football oyuncu numarası (Transfermarkt bağlantısı için); kadroyla eşleşmediyse null */
  playerId: number | null
  /** Takımın kilit oyuncusuysa alan liderliği (en golcü…) ya da 'key'; değilse ya da form bilgisi yoksa null. */
  key?: KeyPlayerRole | 'key' | null
}

// Mevki: kısa etiket (rozet) ve tam ad (ipucu).
export const POSITION_LABEL = {
  Goalkeeper: 'position.short.Goalkeeper',
  Defender: 'position.short.Defender',
  Midfielder: 'position.short.Midfielder',
  Attacker: 'position.short.Attacker'
} as const

export const POSITION_NAME = {
  Goalkeeper: 'position.name.Goalkeeper',
  Defender: 'position.name.Defender',
  Midfielder: 'position.name.Midfielder',
  Attacker: 'position.name.Attacker'
} as const

// Oyuncu puanının rengi (Sofascore benzeri ölçek): 8+ çok iyi, 7+ iyi, 6.5+ orta, altı zayıf.
export function ratingTone(rating: number | null): 'great' | 'good' | 'ok' | 'poor' | 'none' {
  return rating === null ? 'none' : rating >= 8 ? 'great' : rating >= 7 ? 'good' : rating >= 6.5 ? 'ok' : 'poor'
}

// Rozet metni: "7.4"; puanlanmamış oyuncuda "–".
export const ratingText = (rating: number | null): string => (rating === null ? '–' : rating.toFixed(1))

// Maçın oyuncusu: iki takımdaki en yüksek puan (eşitse ev sahibindeki ilk oyuncu); puan yoksa null.
export function bestRated(r: MatchPlayerRatings): PlayerRating | null {
  return [...r.home, ...r.away].reduce<PlayerRating | null>(
    (best, p) => (p.rating !== null && (best === null || p.rating > best.rating!) ? p : best), null)
}

/*
 * Oyuncu puanlarının takım görünümü: ilk 11 (kaleciden hücuma; diziliş varsa saha satırları) ve oyuna girenler.
 * Liste backend'de sıralı gelir (ilk 11, sonra oyuna girenler giriş sırasıyla); burada yalnızca ayrılır.
 */
export interface RatingsTeamView {
  team: string
  formation: string | null
  pitch: PlayerRating[][] | null
  starters: PlayerRating[]
  subs: PlayerRating[]
}

export function ratingsTeams(m: MatchSummary, r: MatchPlayerRatings): RatingsTeamView[] {
  const view = (team: string, players: PlayerRating[], formation: string | null | undefined): RatingsTeamView => {
    const starters = players.filter(p => !p.substitute)

    return { team, formation: formation ?? null, pitch: pitchRows(formation ?? null, starters), starters, subs: players.filter(p => p.substitute) }
  }

  return [view(m.homeTeam, r.home, r.homeFormation), view(m.awayTeam, r.away, r.awayFormation)]
}

/*
 * Puan durumunda satırın bölgesi (sol şerit rengi), API'nin açıklamasından: Şampiyonlar Ligi, Avrupa Ligi, Konferans Ligi, üst lig / play-off, küme düşme. Bilinmiyorsa null.
 */
export type StandingZone = 'cl' | 'el' | 'ecl' | 'promotion' | 'relegation'

// Canlı skor rozetinin rengi: takım önde / berabere / geride ("2-1" takımın golü önce).
export function liveScoreTone(score: string): 'win' | 'draw' | 'lose' {
  const [a, b] = score.split('-').map(Number)

  return a > b ? 'win' : a === b ? 'draw' : 'lose'
}

// Puan tablosu altındaki açıklama: tabloda geçen bölgeler, ilk göründükleri sırayla (üstten alta).
export const standingZones = (descriptions: (string | null)[]): StandingZone[] =>
  [...new Set(descriptions.map(standingZone).filter((z): z is StandingZone => z !== null))]

// Gol animasyonu: skoru bilinen maçın skor anahtarı ("1-0"); skor yoksa null.
export const goalKey = (m: MatchSummary): string | null =>
  m.homeGoals == null || m.awayGoals == null ? null : `${m.homeGoals}-${m.awayGoals}`

/*
 * Skoru değişen maçlar (listede ya da maç başlığında kısa süre parlar). Yalnızca önceki yenilemede de skoru bilinen maç sayılır: ilk yükleme ve başlama (skorsuz => 0-0) animasyon oynatmaz. next: sonraki karşılaştırma için skorlar.
 */
export function scoreChanges(prev: ReadonlyMap<number, string>, matches: MatchSummary[]): { next: Map<number, string>; changed: number[] } {
  const next = new Map<number, string>()
  const changed: number[] = []
  for (const m of matches) {
    const key = goalKey(m)
    if (key === null)
      continue

    const before = prev.get(m.id)
    if (before !== undefined && before !== key)
      changed.push(m.id)

    next.set(m.id, key)
  }

  return { next, changed }
}

export function standingZone(description: string | null): StandingZone | null {
  const d = description?.toLowerCase() ?? ''
  if (d.includes('relegation'))
    return 'relegation'

  if (d.includes('champions league'))
    return 'cl'

  if (d.includes('europa league'))
    return 'el'

  if (d.includes('conference league'))
    return 'ecl'

  if (d.includes('promotion') || d.includes('play-off') || d.includes('playoff'))
    return 'promotion'

  return null
}

// "Mauro Icardi" => "MI", "Talisca" => "TA"; nokta ve tire ayırıcıdır.
export function playerInitials(name: string): string {
  const parts = name.split(/[\s.\-]+/).filter(Boolean)
  if (parts.length === 0)
    return '?'

  if (parts.length === 1)
    return parts[0].slice(0, 2).toLocaleUpperCase('tr-TR')

  return (parts[0][0] + parts[parts.length - 1][0]).toLocaleUpperCase('tr-TR')
}

export const ABSENCE_LABEL = {
  suspended: 'absences.suspended',
  'not-in-squad': 'absences.notInSquad',
  injured: 'absences.injured',
  doubtful: 'absences.doubtful'
} as const

export function absenceKind(status: TeamAbsence['status']): AbsenceKind {
  switch (status) {
    case 'Suspended': return 'suspended'
    case 'NotInSquad': return 'not-in-squad'
    case 'Injured': return 'injured'
    default: return 'doubtful'
  }
}

/**
 * Eksikleri takıma göre gruplar. forms verilirse (maç günü formu) oyuncu takımın kilit oyuncularıyla (numara, yoksa soyadı) eşlenir ve key alanı dolar.
 * Sıra: kilit oyuncular önce (alan lideri önce), sonra listedeki sıra.
 */
export function groupAbsences(match: MatchSummary, players: TeamAbsence[], forms?: TeamForm[] | null): { team: string; absences: Absence[] }[] {
  return [match.homeTeam, match.awayTeam].map(team => {
    const keys = (forms?.find(x => x.team === team)?.keyPlayers ?? []).filter(isKeyPlayer)
    const keyOf = (p: TeamAbsence): Absence['key'] => {
      const k = keys.find(x => (p.playerId != null && x.playerId === p.playerId) || surnameKey(x.name) === surnameKey(p.player))

      return k ? mainRole(k) ?? 'key' : null
    }
    const rank = (a: Absence) => (a.key == null ? ROLE_ORDER.length + 1 : a.key === 'key' ? ROLE_ORDER.length : ROLE_ORDER.indexOf(a.key))

    return {
      team,
      absences: players
        .filter(p => p.team === team)
        .map((p): Absence => ({
          player: p.player,
          kind: absenceKind(p.status),
          reason: p.reason,
          photo: p.photo ?? null,
          initials: playerInitials(p.player),
          position: p.position ?? null,
          number: p.number ?? null,
          playerId: p.playerId ?? null,
          key: keyOf(p)
        }))
        .map((a, i) => ({ a, i }))
        .sort((x, y) => rank(x.a) - rank(y.a) || x.i - y.i)
        .map(x => x.a)
    }
  })
}

/** Kilit oyuncu etiketi: alan lideriyse rolü ("en golcü"), değilse "kilit"; kilit değilse null. */
export function absenceKeyLabel(a: Absence, t: Translate): string | null {
  if (!a.key)
    return null

  return a.key === 'key' ? t('absences.key') : t(ROLE_KEYS[a.key])
}

// Eksik listesi gösterilebilir mi: maç günü taraması veya maç öncesi ön bilgi.
export function hasAbsenceList(report: AbsenceReport | null | undefined): boolean {
  return report?.state === 'Ready' || report?.state === 'Preliminary'
}

// Dipnot: tahminin hangi eksik oyuncu (ve hakem) bilgisiyle üretildiğini söyler.
export function absenceFootnote(report: AbsenceReport | null | undefined) {
  if (report?.state === 'Preliminary')
    return 'forecast.footnotePreliminary' as const

  if (report?.state === 'Ready' && refereeUsedInForecast(report.referee))
    return 'forecast.footnoteReferee' as const

  if (report?.state === 'Ready')
    return 'forecast.footnote' as const

  if (report?.state === 'Pending')
    return 'forecast.footnotePending' as const

  return 'forecast.footnoteNoAbsences' as const
}

// ---- Bölüm gezinme çubuğu ----

/** Maç sayfasının bölümleri, sayfadaki sırayla; öğeler data-section özniteliğiyle işaretlidir. Puan durumu yalnızca dar ekranda bölümdür (genişte sağ sütunda). */
export const SECTION_KEYS = ['highlight', 'outcomes', 'picks', 'context', 'recent', 'referee', 'absences', 'lineups', 'standings', 'stats'] as const

/** Bu genişlikte ve üstünde puan durumu maç sayfasının sağ sütunundadır; altında "Maç ayrıntıları" içinde, İlk 11'in altında bir bölümdür (styles.css .match-view ile aynı eşik). */
export const WIDE_ASIDE_QUERY = '(min-width: 1500px)'
export type SectionKey = (typeof SECTION_KEYS)[number]

export const SECTION_LABEL: Record<SectionKey, MessageKey> = {
  highlight: 'nav.highlight',
  context: 'nav.context',
  recent: 'nav.recent',
  referee: 'nav.referee',
  absences: 'nav.absences',
  lineups: 'nav.lineups',
  outcomes: 'nav.outcomes',
  picks: 'nav.picks',
  stats: 'nav.stats',
  standings: 'nav.standings',
}

/**
 * Etkin bölüm: üst kenarı gezinme çubuğunun altına (line) en çok 40 px kala ulaşmış bölümlerden en aşağıdaki (çipe dokununca bölüm kaydırma payı kadar aşağıda durur). Hiçbiri ulaşmadıysa null (sayfanın başı).
 */
export function activeSection<K extends string>(tops: { key: K; top: number }[], line: number): K | null {
  return tops
    .filter(x => x.top <= line + 40)
    .reduce<{ key: K; top: number } | null>((best, x) => (best === null || x.top >= best.top ? x : best), null)?.key ?? null
}

// ---- Kaydırma (swipe) ----

/** Yatay kaydırma sayılması için en az yol (px), dikey yola göre en az oran ve en çok süre (ms). Daha kısa ya da eğik hareket sayfayı kaydırmaktır, dokunuştur. */
export const SWIPE_MIN_DISTANCE = 60
export const SWIPE_MIN_RATIO = 1.5
export const SWIPE_MAX_MS = 700
/** Takım sekmelerinin göründüğü (tek takımın gösterildiği) genişlik; styles.css .team-tabs ile aynı eşik. Genişte takım kaydırması yoktur. */
export const TEAM_TABS_QUERY = '(max-width: 560px)'
/** Ekran kenarından bu kadar içeride başlayan hareket sayılmaz (tarayıcının geri / ileri hareketiyle çakışmasın). */
export const SWIPE_EDGE = 24

/**
 * Dokunmanın başı ve sonundan yön: parmak sola gittiyse 'left' (sonraki), sağa gittiyse 'right' (önceki); yatay kaydırma değilse null.
 * width: ekran genişliği (kenar kontrolü için).
 */
export function swipeDirection(start: { x: number; y: number; t: number }, end: { x: number; y: number; t: number }, width: number): 'left' | 'right' | null {
  const dx = end.x - start.x
  const dy = end.y - start.y

  if (start.x < SWIPE_EDGE || start.x > width - SWIPE_EDGE)
    return null

  if (end.t - start.t > SWIPE_MAX_MS || Math.abs(dx) < SWIPE_MIN_DISTANCE || Math.abs(dx) < Math.abs(dy) * SWIPE_MIN_RATIO)
    return null

  return dx < 0 ? 'left' : 'right'
}

/**
 * Takım sekmesinde kaydırma: sola sonraki takım, sağa önceki. İlk / son takımda karşılık yoksa null (hareket dışarıdaki bölüm geçişine kalır).
 */
export function swipeTeam(active: number, count: number, dir: 'left' | 'right'): number | null {
  const next = dir === 'left' ? active + 1 : active - 1

  return next >= 0 && next < count ? next : null
}

/**
 * Bölüm çubuğunda kaydırma: sola sonraki bölüm, sağa önceki. Etkin bölüm yoksa (sayfanın başı) sola ilk bölüm; uçta null.
 */
export function swipeSection<K extends string>(keys: readonly K[], active: K | null, dir: 'left' | 'right'): K | null {
  const i = active === null ? -1 : keys.indexOf(active)
  const next = dir === 'left' ? i + 1 : i - 1

  return next >= 0 && next < keys.length ? keys[next] : null
}

// ---- Hakem ----

export const STRICTNESS_LABEL = {
  Strict: 'referee.strict',
  Balanced: 'referee.balanced',
  Lenient: 'referee.lenient'
} as const

export const STRICTNESS_CLASS = {
  Strict: 'referee-strict',
  Balanced: 'referee-balanced',
  Lenient: 'referee-lenient'
} as const

const STAT_LABEL = {
  yellowPerMatch: 'referee.yellow',
  redPerMatch: 'referee.red',
  penaltiesPerMatch: 'referee.penalties',
  foulsPerMatch: 'referee.fouls'
} as const

// Bulunan maç başı ortalamalar, gösterim sırasıyla (sarı, kırmızı, penaltı, faul); bulunmayanlar atlanır.
// Bayrak kodu (backend CountryCodes: "tr", "gb-eng") => API-Football bayrak görseli ve kısa etiket ("TR", "ENG").
export const flagUrl = (code: string) => `https://media.api-sports.io/flags/${code}.svg`
export const countryLabel = (code: string) => (code.startsWith('gb-') ? code.slice(3) : code).toUpperCase()

/** Hakem istatistiği tablosundaki maç türü etiketleri. */
export const REFEREE_CATEGORY_KEYS: Record<RefereeCategory, MessageKey> = {
  All: 'refereeRecord.cat.All',
  BigMatch: 'refereeRecord.cat.BigMatch',
  StrongVsAverage: 'refereeRecord.cat.StrongVsAverage',
  StrongVsWeak: 'refereeRecord.cat.StrongVsWeak',
  AverageVsAverage: 'refereeRecord.cat.AverageVsAverage',
  AverageVsWeak: 'refereeRecord.cat.AverageVsWeak',
  WeakVsWeak: 'refereeRecord.cat.WeakVsWeak',
}

/** Hakem özetindeki cümlede kullanılan maç türü adı ("Denk takımların maçlarında …"); tablo başlıkları kısa kalır. */
export const REFEREE_SUMMARY_CATEGORY_KEYS: Record<RefereeCategory, MessageKey> = {
  All: 'refereeRecord.cat.All',
  BigMatch: 'refereeSummary.cat.BigMatch',
  StrongVsAverage: 'refereeSummary.cat.StrongVsAverage',
  StrongVsWeak: 'refereeSummary.cat.StrongVsWeak',
  AverageVsAverage: 'refereeSummary.cat.AverageVsAverage',
  AverageVsWeak: 'refereeSummary.cat.AverageVsWeak',
  WeakVsWeak: 'refereeSummary.cat.WeakVsWeak',
}

export interface RefereeRecordRow {
  category: RefereeCategory
  /** Bu maçın türü (satır vurgulanır). */
  current: boolean
  matches: number
  /** Üst takımın (daha güçlü ya da puan durumunda yukarıdaki) galibiyet-beraberlik-mağlubiyeti ("4-1-0"); üst takım belli maç yoksa "–". */
  results: string
  /** Maç başı sarı kart ("4,2"); olay yoksa "–". */
  yellow: string
  /** Sarı kartın üst / alt takıma dağılımı, maç başı ("1,4 – 2,8"); bilinmiyorsa null. */
  yellowSplit: string | null
  /** Maç başı penaltı ("0,4"); olay yoksa "–". */
  penalties: string
  /** Üst / alt takıma verilen penaltı sayısı ("2 – 0"); bilinmiyorsa null. */
  penaltySplit: string | null
}

/**
 * Hakem istatistiği tablosunun satırları (React ve Angular aynı metni üretir). num: yerel ondalık biçimi.
 */
/** Hakem tablosunda sonuç ve dağılımın kimin gözünden yazıldığı: ev sahibi – deplasman ya da güçlü taraf – rakip. */
export type RefereeSplit = 'home' | 'stronger'

/** Kayıtta ev sahibi / deplasman dağılımı var mı (eski önbellek kayıtlarında yok; tablo güçlü taraf görünümüyle açılır). */
export const hasHomeSplit = (r: RefereeRecord) => r.categories.some(c => c.homeWins !== undefined)

export function refereeRecordRows(r: RefereeRecord, num: (n: number) => string, split: RefereeSplit = 'stronger'): RefereeRecordRow[] {
  return r.categories.map(c => {
    const pair = (a: number | null | undefined, b: number | null | undefined, f: (n: number) => string) => (a != null && b != null ? `${f(a)} – ${f(b)}` : null)
    const [w, d, l] = split === 'home'
      ? [c.homeWins ?? 0, c.homeDraws ?? 0, c.homeLosses ?? 0]
      : [c.strongerWins, c.strongerDraws, c.strongerLosses]

    return {
      category: c.category,
      current: c.category === r.matchCategory,
      matches: c.matches,
      results: w + d + l > 0 ? `${w}-${d}-${l}` : '–',
      yellow: c.yellowPerMatch == null ? '–' : num(c.yellowPerMatch),
      yellowSplit: split === 'home' ? pair(c.homeYellowPerMatch, c.awayYellowPerMatch, num) : pair(c.strongerYellowPerMatch, c.weakerYellowPerMatch, num),
      penalties: c.penaltiesPerMatch == null ? '–' : num(c.penaltiesPerMatch),
      penaltySplit: split === 'home' ? pair(c.homePenalties, c.awayPenalties, String) : pair(c.strongerPenalties, c.weakerPenalties, String),
    }
  })
}

/**
 * Telefondaki hakem özeti (3 kutu): bu maçın türünde ve sezonda maç başı sarı kart, ev sahibinin bu hakemle sonuçları.
 * Bilinmeyen kutu null; bu maçın türü bilinmiyorsa ya da "Tümü" ise ilk kutu null.
 */
export function refereeGlance(r: RefereeRecord): {
  current: { category: RefereeCategory; yellow: number; matches: number } | null
  season: { yellow: number; matches: number } | null
  home: { w: number; d: number; l: number } | null
} {
  const all = r.categories.find(c => c.category === 'All')
  const cur = r.matchCategory && r.matchCategory !== 'All' ? r.categories.find(c => c.category === r.matchCategory) : undefined
  const homeTotal = (all?.homeWins ?? 0) + (all?.homeDraws ?? 0) + (all?.homeLosses ?? 0)

  return {
    current: cur?.yellowPerMatch != null ? { category: cur.category, yellow: cur.yellowPerMatch, matches: cur.matches } : null,
    season: all?.yellowPerMatch != null ? { yellow: all.yellowPerMatch, matches: all.matches } : null,
    home: all && homeTotal > 0 ? { w: all.homeWins ?? 0, d: all.homeDraws ?? 0, l: all.homeLosses ?? 0 } : null,
  }
}

/**
 * Kartçılık etiketi web aramasından gelmediyse hakemin bu sezonki maç başı sarı kart ortalamasından (Tümü satırı) hesaplanır.
 * Eşikler backend ile aynı: 5 ve üstü kartçı, 3,5'in altı serbest bırakan; sarı kart bilinmiyorsa null.
 */
export function strictnessFromRecord(r: RefereeRecord): 'Strict' | 'Balanced' | 'Lenient' | null {
  const yellow = r.categories.find(c => c.category === 'All')?.yellowPerMatch

  if (yellow == null)
    return null

  return yellow >= 5 ? 'Strict' : yellow < 3.5 ? 'Lenient' : 'Balanced'
}

/**
 * Hakem kartındaki kısa yorum: web aramasından istatistik ve tarz bulunamadığında hakemin bu sezonki maçlarından (API-Football) üretilir.
 * 1. Sezon özeti: maç sayısı, maç başı sarı kart ve penaltı.
 * 2. Bu maçın türünde kart eğilimi: sezon ortalamasından en az %25 fazla ya da az ise belirtilir, maç sayısıyla birlikte (az maçta yanıltıcı olmasın diye).
 * 3. Bu maçın türünde güçlü tarafın sonuçları; sıfır olan sonuç yazılmaz.
 * 4. Sezonda ev sahibinin sonuçları ve sarı kartın ev sahibi – deplasman dağılımı (eski önbellek kaydında yoksa yazılmaz).
 */
export function refereeRecordSummary(r: RefereeRecord, t: Translate, num: (n: number) => string): string[] {
  const all = r.categories.find(c => c.category === 'All')
  const current = r.matchCategory && r.matchCategory !== 'All' ? r.categories.find(c => c.category === r.matchCategory) : undefined
  const lines: string[] = []

  if (all && all.matches > 0 && all.yellowPerMatch != null)
    lines.push(t('refereeSummary.season', { n: all.matches, yellow: num(all.yellowPerMatch), penalties: num(all.penaltiesPerMatch ?? 0) }))

  if (current && current.matches > 0 && current.yellowPerMatch != null && all?.yellowPerMatch) {
    const ratio = current.yellowPerMatch / all.yellowPerMatch
    const key = ratio >= 1.25 ? 'refereeSummary.moreCards' : ratio <= 0.8 ? 'refereeSummary.fewerCards' : 'refereeSummary.sameCards'
    lines.push(t(key, { category: t(REFEREE_SUMMARY_CATEGORY_KEYS[current.category]), n: current.matches, yellow: num(current.yellowPerMatch) }))
  }

  if (current && current.strongerWins + current.strongerDraws + current.strongerLosses > 0) {
    const results = [
      current.strongerWins > 0 ? t('reasons.tallyW', { n: current.strongerWins }) : null,
      current.strongerDraws > 0 ? t('reasons.tallyD', { n: current.strongerDraws }) : null,
      current.strongerLosses > 0 ? t('reasons.tallyL', { n: current.strongerLosses }) : null
    ].filter(Boolean).join(', ')
    lines.push(t('refereeSummary.strongerResults', { results }))
  }

  // Ev sahibi / deplasman: sezonun bütün maçlarında ev sahibinin sonuçları ve sarı kart dağılımı.
  const homeTotal = (all?.homeWins ?? 0) + (all?.homeDraws ?? 0) + (all?.homeLosses ?? 0)
  if (all && homeTotal > 0 && all.homeYellowPerMatch != null && all.awayYellowPerMatch != null) {
    const results = [
      all.homeWins ? t('reasons.tallyW', { n: all.homeWins }) : null,
      all.homeDraws ? t('reasons.tallyD', { n: all.homeDraws }) : null,
      all.homeLosses ? t('reasons.tallyL', { n: all.homeLosses }) : null
    ].filter(Boolean).join(', ')
    lines.push(t('refereeSummary.homeAway', { results, home: num(all.homeYellowPerMatch), away: num(all.awayYellowPerMatch) }))
  }

  return lines
}

export function refereeStats(r: RefereeInfo): { label: (typeof STAT_LABEL)[keyof typeof STAT_LABEL]; value: number }[] {
  return (Object.keys(STAT_LABEL) as (keyof typeof STAT_LABEL)[])
    .filter(k => r[k] !== null && r[k] !== undefined)
    .map(k => ({ label: STAT_LABEL[k], value: r[k] as number }))
}

// Backend yalnızca istatistik veya tarz bulunduysa hakemi prompt'a koyar; dipnot da buna göre değişir.
export function refereeUsedInForecast(r: RefereeInfo | null | undefined): boolean {
  return !!r && (refereeStats(r).length > 0 || !!r.style?.tr)
}

// Kaynak adı: başlık (genelde alan adı) yoksa URL'nin host'u.
export function sourceLabel(s: AbsenceSource): string {
  if (s.title)
    return s.title

  try { return new URL(s.url).hostname } catch { return s.url }
}

// ---- Maç bağlamı kartı (form ve dinlenme) ----

export type FormResult = 'W' | 'D' | 'L'

export const FORM_LABEL = { W: 'context.result.W', D: 'context.result.D', L: 'context.result.L' } as const
export const FORM_NAME = { W: 'context.resultName.W', D: 'context.resultName.D', L: 'context.resultName.L' } as const

// Bu kadar gün veya daha az dinlenen takım "yoğun fikstür" etiketi alır (backend prompt kuralıyla aynı eşik).
export const CONGESTED_DAYS = 3

export interface TeamContext {
  team: string
  home: boolean
  form: FormResult[]
  position: number | null
  venueMatches: number | null
  goalsFor: number | null
  goalsAgainst: number | null
  restDays: number | null
  previousCompetition: string | null
  /** Önceki maçın rakibi ve sahası (true: iç saha); maç bilgisi (recent) yoksa null. */
  previousMatch?: { opponent: string; home: boolean | null } | null
  congested: boolean
  /** Kadro piyasa değeri (euro); dosyada (squad-values.json) bulunan takımlarda. */
  squadValue: number | null
  /** Form rozetlerinin maçları, rozetlerle aynı sırada (en eski solda); maç bilgisi yoksa boş. */
  recent: TeamRecentMatch[]
  /** Sonraki resmi maça kalan gün, turnuvası ve rakibi; bilinmiyorsa null. */
  next: { days: number; competition: string; opponent: string | null } | null
  /** Resmi 11'de olmayan düzenli oyuncular; resmi 11 açıklanmadıysa null. */
  rested: string[] | null
  /** Son 5 resmi maçın xG ortalaması (atılan / rakibe verilen) ve kaç maçın verisi olduğu; sağlayıcı xG vermiyorsa ya da 3'ten az maçta varsa null. */
  xg: { for: number; against: number; matches: number } | null
}

/*
 * Dinlenme satırının alt yazısı: "(önceki maç: Süper Lig · Samsunspor · Deplasman)". Rakip bilinmiyorsa yalnızca turnuva; ikisi de yoksa null. Rakip ve saha kendi içinde bölünmez (dar sütunda "İç / saha" diye kırılmasın); satır " · " ayraçlarında kırılır.
 */
export function previousMatchText(c: TeamContext, t: Translate): string | null {
  const keep = (s: string | null | undefined) => s?.replace(/ /g, '\u00a0')
  const venue = c.previousMatch?.home == null ? null : t(c.previousMatch.home ? 'context.venueHomeShort' : 'context.venueAwayShort')
  const name = [c.previousCompetition && leagueText(c.previousCompetition, t), keep(c.previousMatch?.opponent), keep(venue)].filter(Boolean).join(' · ')

  return name ? t('context.previous', { name }) : null
}

// Kadro değeri kısa biçimde: "€312,5 Mn" / "€1,04 Mr" (tr), "€312.5M" / "€1.04B" (en). Milyarda iki basamak (1,04 => "1" olmasın).
export const squadValueText = (eur: number, locale: string) =>
  new Intl.NumberFormat(locale, {
    style: 'currency', currency: 'EUR', notation: 'compact', maximumFractionDigits: eur >= 1_000_000_000 ? 2 : 1
  }).format(eur)

// Maçın İstanbul takvim günü (YYYY-MM-DD); dinlenme süresi takvim günü farkıdır (backend ile aynı).
const istanbulDay = (iso: string) => {
  const parts = new Intl.DateTimeFormat('en-US', { timeZone: 'Europe/Istanbul', year: 'numeric', month: '2-digit', day: '2-digit' })
    .formatToParts(new Date(iso))
  const get = (type: string) => parts.find(p => p.type === type)?.value ?? ''

  return `${get('year')}-${get('month')}-${get('day')}`
}

const dayDiff = (from: string, to: string) =>
  Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000)

/*
 * Kartın satırları: ev sahibi önce. Hiç bilgisi olmayan takım listeye girmez; liste boşsa kart gösterilmez.
 * Dinlenme süresi maç günü ile son maç günü arasındaki takvim günü farkıdır (geçersiz/gelecek tarih yok sayılır).
 */
export function teamContexts(report: AbsenceReport | null | undefined, match: MatchSummary): TeamContext[] {
  const matchDay = istanbulDay(match.kickoff)

  return (report?.form ?? [])
    .map((f: TeamForm): TeamContext => {
      const rest = f.lastMatchDate ? dayDiff(f.lastMatchDate, matchDay) : null
      const restDays = rest !== null && rest > 0 ? rest : null
      // Backend "en yeni önce" verir; ekranda Maçkolik / FotMob gibi en eski solda, en son maç sağda gösterilir.
      // Önceki maç: son 5 maç içinden tarihi LastMatchDate ile aynı olan (backend ikisini aynı maçtan doldurur).
      const previous = restDays !== null ? (f.recent ?? []).find(m => istanbulDay(m.kickoff) === f.lastMatchDate) : undefined
      const form = (f.last5 ?? '').split('').filter((c): c is FormResult => c === 'W' || c === 'D' || c === 'L').reverse()

      return {
        team: f.team,
        home: f.team === match.homeTeam,
        form,
        // Maçlar harflerle birebir eşleşiyorsa rozet ipucunda kullanılır (aynı sıraya çevrilir).
        recent: f.recent && f.recent.length === form.length ? [...f.recent].reverse() : [],
        next: f.nextMatch ? { days: dayDiff(matchDay, istanbulDay(f.nextMatch.kickoff)), competition: f.nextMatch.competition, opponent: f.nextMatch.opponent } : null,
        rested: f.restedRegulars ?? null,
        position: f.leaguePosition,
        venueMatches: f.venueMatches,
        goalsFor: f.venueGoalsFor,
        goalsAgainst: f.venueGoalsAgainst,
        restDays,
        previousCompetition: restDays !== null ? f.lastMatchCompetition ?? null : null,
        previousMatch: previous?.opponent ? { opponent: previous.opponent, home: previous.isHome } : null,
        congested: restDays !== null && restDays <= CONGESTED_DAYS,
        squadValue: f.squadValueEur ?? null,
        xg: f.xgFor != null && f.xgAgainst != null && f.xgMatches ? { for: f.xgFor, against: f.xgAgainst, matches: f.xgMatches } : null
      }
    })
    .filter(c => c.form.length > 0 || c.position !== null || c.goalsFor !== null || c.goalsAgainst !== null || c.restDays !== null
      || c.squadValue !== null || c.xg !== null)
    .sort((a, b) => Number(b.home) - Number(a.home))
}

/** Bir takımın gösterilecek ilk 11'i: resmi açıklandıysa resmi, yoksa muhtemel; ikisi de yoksa kind null ve liste boş. */
export interface LineupView {
  team: string
  formation: string | null
  kind: TeamLineup['kind'] | null
  players: LineupViewPlayer[]
  /** Resmi kadronun yedekleri; muhtemel 11'de son maçların kadrolarından muhtemel yedekler (yoksa boş). */
  substitutes: LineupViewPlayer[]
}

export interface LineupViewPlayer { name: string; number: number | null; position: PlayerPosition | null; photo: string | null; initials: string; playerId: number | null; rating: number | null }

const lineupPlayer = (p: LineupPlayer): LineupViewPlayer => ({
  name: p.name,
  number: p.number ?? null,
  position: p.position ?? null,
  photo: p.photo ?? null,
  initials: playerInitials(p.name),
  playerId: p.playerId ?? null,
  rating: p.rating ?? null
})

/** Kadrolarda puanı bilinen oyuncu var mı (puanın ne olduğunu anlatan not için). */
export const hasRatings = (lineups: LineupView[]): boolean =>
  lineups.some(l => [...l.players, ...l.substitutes].some(p => p.rating !== null))

// Her zaman iki takım (ev sahibi önce); takım bazında resmi 11 muhtemelin yerine geçer. 11'i bulunamayan takım kind = null ile döner, ekranda "bulunamadı" yazılır.
export function matchLineups(f: ForecastResult): LineupView[] {
  const official = f.lineups ?? []
  const probable = f.absences?.lineups ?? []

  return [f.match.homeTeam, f.match.awayTeam]
    .map(team => official.find(l => l.team === team) ?? probable.find(l => l.team === team)
      ?? { team, formation: null, players: [], kind: null, substitutes: null })
    .map(l => ({
      team: l.team,
      formation: l.formation,
      kind: l.kind,
      players: l.players.map(lineupPlayer),
      substitutes: (l.substitutes ?? []).map(lineupPlayer)
    }))
}

/** Tek sahada gösterilen takım: ilk 11'i ve dizilişe göre hatları (kaleciden hücuma). */
export interface SharedSide { view: LineupView; rows: LineupViewPlayer[][] }

/**
 * İki takımın tek sahada gösterimi: ikisinin de dizilişi ve 11'i tamsa [ev sahibi, deplasman].
 * Birinin 11'i yoksa ya da dizilişi tutmuyorsa null (ekranda takım başına kart kullanılır).
 */
export function sharedPitch(lineups: LineupView[]): SharedSide[] | null {
  const sides = lineups.flatMap(view => {
    const rows = pitchRows(view.formation, view.players)

    return rows ? [{ view, rows }] : []
  })

  return sides.length === 2 ? sides : null
}

/** Tek sahadaki kısa ad: ilk ad ya da baş harf atılır ("E. Muçi" => "Muçi"); tam ad ipucundadır. */
export function lastName(name: string): string {
  const parts = name.trim().split(/\s+/)

  return parts.length < 2 ? name.trim() : parts.slice(1).join(' ')
}

/**
 * Saha görünümü için oyuncuları dizilişe göre satırlara böler: önce kaleci, sonra dizilişteki her hat (ör. 4-2-3-1 => [1, 4, 2, 3, 1]). Liste sırası kaleciden hücuma doğrudur (muhtemel 11 böyle istenir, resmi 11 API'de böyle gelir).
 * Diziliş yoksa veya oyuncu sayısı tutmuyorsa null (ekranda liste görünümü kullanılır).
 */
export function pitchRows<T>(formation: string | null, players: T[]): T[][] | null {
  const lines = formation?.split('-').map(Number)
  if (!lines || lines.some(n => !Number.isInteger(n) || n < 1) || 1 + lines.reduce((a, b) => a + b, 0) !== players.length)
    return null

  const rows: T[][] = [players.slice(0, 1)]
  let i = 1
  for (const n of lines) {
    rows.push(players.slice(i, i + n))
    i += n
  }

  return rows
}

/** Sahada gösterilecek kısa ad: "Carl Rushworth" => "C. Rushworth"; tek parçalı ad olduğu gibi. */
export function shortName(name: string): string {
  const parts = name.trim().split(/\s+/)

  return parts.length < 2 ? name.trim() : `${parts[0][0]}. ${parts.slice(1).join(' ')}`
}

/**
 * Öne çıkan tahmin kartındaki dönem kutusu: dönem başına en olası sonuç (takım adı veya beraberlik, yüzdesiyle) ve o sonuçla uyumlu skor. outcome: 'home' | 'draw' | 'away'; skor yoksa null.
 * Tek skorların en olasısı çoğu zaman sonuçla çelişir: ilk yarıda 0-0 tek başına en olası skordur (~%25-30) ama ev sahibinin kazanma olasılığı 1-0, 2-0, 2-1... skorlarına dağılır ve toplamda daha yüksektir ("Bayern %57 · en olası 0-0"). Bu yüzden en olası 3 skordan sonuçla uyumlu ilki gösterilir; en olası skorun kendisiyse scoreTop true ("en olası"), değilse false ("muhtemel skor"). İlk 3'te uyumlu skor yoksa en olası skor gösterilir.
 */
export interface PeriodSummary {
  period: 'firstHalf' | 'fullTime'
  outcome: 'home' | 'draw' | 'away'
  percent: number
  score: string | null
  scoreTop: boolean
}

/*
 * Maç öncesi yenilemede (resmi 11'le) tahmin değişti mi: maç sonu favorisi ya da uyumlu en olası skor (backend ForecastChange ile aynı kural). Önceki tahmin yoksa null. Metin: "Galatasaray %48 · 2-1 => Beraberlik %34 · 1-1".
 */
export function forecastChange(f: ForecastResult): { changed: boolean; before: PeriodSummary; after: PeriodSummary } | null {
  if (!f.previous)
    return null

  const fullTime = (x: ForecastResult) => periodSummaries(x).find(p => p.period === 'fullTime')!
  const before = fullTime({ ...f, outcomes: f.previous.outcomes })
  const after = fullTime(f)

  return { changed: before.outcome !== after.outcome || before.score !== after.score, before, after }
}

export interface ForecastSide { name: string; percent: string; score: string | null }
export interface ForecastShift { key: 'home' | 'draw' | 'away'; label: string; before: string; after: string; delta: number }

/** Tahmin değişikliği kartı: önceki ve şimdiki favori + muhtemel skor, altında 1 / X / 2 olasılıklarının kayması. Değişmediyse null (tek satırlık not yeter). */
export function forecastChangeCard(f: ForecastResult, t: Translate, pct: (n: number) => string): { before: ForecastSide; after: ForecastSide; shifts: ForecastShift[] } | null {
  const c = forecastChange(f)
  if (!c?.changed)
    return null

  const side = (p: PeriodSummary): ForecastSide =>
    ({ name: p.outcome === 'home' ? f.match.homeTeam : p.outcome === 'away' ? f.match.awayTeam : t('outcome.draw'), percent: pct(p.percent), score: p.score })
  const shift = (key: ForecastShift['key'], label: string): ForecastShift => {
    const before = f.previous!.outcomes[key]

    return { key, label, before: pct(before), after: pct(f.outcomes[key]), delta: f.outcomes[key] - before }
  }

  return { before: side(c.before), after: side(c.after), shifts: [shift('home', '1'), shift('draw', 'X'), shift('away', '2')] }
}

/** Tahmin değişikliği notunun metni (React ve Angular aynı). */
export function forecastChangeText(f: ForecastResult, t: Translate, pct: (n: number) => string): string | null {
  const c = forecastChange(f)
  if (!c)
    return null

  const side = (p: PeriodSummary) =>
    `${p.outcome === 'home' ? f.match.homeTeam : p.outcome === 'away' ? f.match.awayTeam : t('outcome.draw')} ${pct(p.percent)}${p.score ? ` · ${p.score}` : ''}`

  return c.changed
    ? t('forecast.changed', { before: side(c.before), after: side(c.after) })
    : t('forecast.unchanged', { after: side(c.after) })
}

type Outcome3 = 'home' | 'draw' | 'away'

const likeliestOutcome = (home: number, draw: number, away: number): { outcome: Outcome3; percent: number } =>
  home >= draw && home >= away ? { outcome: 'home', percent: home }
    : away > draw ? { outcome: 'away', percent: away }
      : { outcome: 'draw', percent: draw }

// En olası sonuçla uyumlu ilk skor; listede uyumlusu yoksa en olası skor.
const fittingScore = <T extends { home: number; away: number }>(scores: T[] | null | undefined, outcome: Outcome3): T | null =>
  scores?.find(s => (outcome === 'home' ? s.home > s.away : outcome === 'away' ? s.home < s.away : s.home === s.away)) ?? scores?.[0] ?? null

/** Olasılıklar kartının skorları: main öne çıkan kartla aynı skor, rest diğerleri; note: tek başına en olası skor başkaysa nedeni. */
export interface ResultScores { main: ScoreChance | null; top: boolean; rest: ScoreChance[]; note: string | null }

export function resultScores(f: ForecastResult, values: { home: number; draw: number; away: number }, scores: ScoreChance[] | null | undefined,
  t: Translate, pct: (n: number) => string): ResultScores {
  const { outcome, percent } = likeliestOutcome(values.home, values.draw, values.away)
  const main = fittingScore(scores, outcome)
  const top = scores?.[0] ?? null
  if (!main || !top || main === top)
    return { main, top: true, rest: scores?.slice(1) ?? [], note: null }

  const result = outcome === 'draw' ? t('outcome.draw') : t('outcome.winOf', { team: outcome === 'home' ? f.match.homeTeam : f.match.awayTeam })

  return {
    main, top: false, rest: scores!.filter(s => s !== main),
    note: t('outcome.scoreNote', { score: `${top.home}-${top.away}`, result, percent: pct(percent) })
  }
}

export function periodSummaries(f: ForecastResult): PeriodSummary[] {
  const o = f.outcomes
  const withScore = (p: { outcome: Outcome3; percent: number }, scores?: ScoreChance[] | null) => {
    const match = fittingScore(scores, p.outcome)

    return { ...p, score: match ? `${match.home}-${match.away}` : null, scoreTop: !!match && match === scores?.[0] }
  }
  const result: PeriodSummary[] = []
  if (o.firstHalfHome != null && o.firstHalfDraw != null && o.firstHalfAway != null)
    result.push({ period: 'firstHalf', ...withScore(likeliestOutcome(o.firstHalfHome, o.firstHalfDraw, o.firstHalfAway), o.likelyFirstHalfScores) })

  result.push({ period: 'fullTime', ...withScore(likeliestOutcome(o.home, o.draw, o.away), o.likelyScores) })

  return result
}

/**
 * Transfermarkt bağlantısı. API-Football numarası varsa backend yönlendirmesi (eşleşme varsa profil, yoksa arama); numara yoksa doğrudan Transfermarkt araması. İngilizce arayüzde transfermarkt.com, diğerlerinde .com.tr.
 * Kulüp ve teknik direktör her zaman backend'e gider: elle girilmiş karşılık (Data/manual-names.json) orada bulunur, yoksa arama.
 */
export function transfermarktUrl(kind: 'player' | 'team' | 'coach', apiId: number | null | undefined, name: string, locale: string): string {
  const lang = locale.startsWith('en') ? 'en' : 'tr'
  if (apiId || kind !== 'player')
    return apiUrl(`/api/links/transfermarkt/${kind}/${apiId ?? 0}?name=${encodeURIComponent(name)}&lang=${lang}`)

  const host = lang === 'en' ? 'www.transfermarkt.com' : 'www.transfermarkt.com.tr'

  return `https://${host}/schnellsuche/ergebnis/schnellsuche?query=${encodeURIComponent(name)}`
}

// Yalnızca Bzzoiro'da bulunan kayıtların numarası buradan başlar (backend: FootballIds.Offset).
const BZZOIRO_OFFSET = 1_000_000_000

/** Takım logosu (veri kaynağının görsel adresi); takım id'si yoksa null, ekranda baş harfler gösterilir. */
export const teamLogo = (teamId?: number | null): string | null =>
  !teamId ? null
    : teamId >= BZZOIRO_OFFSET ? `https://sports.bzzoiro.com/img/team/${teamId - BZZOIRO_OFFSET}/`
    : `https://media.api-sports.io/football/teams/${teamId}.png`

// Bzzoiro, görseli olmayan takım ve oyuncu için hata yerine 1x1 boş görsel döner; o da "görsel yok" sayılır.
export const isBlankImage = (image: EventTarget | null) => image instanceof HTMLImageElement && image.naturalWidth <= 1

/** Lig sırası rozeti: Türkçe "16.", İngilizce "16th" / "1st" / "2nd" / "3rd". */
export function rankLabel(n: number, locale: string): string {
  if (!locale.startsWith('en'))
    return `${n}.`

  const tens = n % 100
  const suffix = tens >= 11 && tens <= 13 ? 'th' : ({ 1: 'st', 2: 'nd', 3: 'rd' } as Record<number, string>)[n % 10] ?? 'th'

  return `${n}${suffix}`
}

/** Başlama gününün etiketi: bugün / yarın anahtarı ya da kısa tarih (ör. "3 Ara"). */
export function kickoffDay(iso: string, now: number, locale: string): { key: 'fixture.today' | 'fixture.tomorrow' } | { text: string } {
  const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime()
  const kickoff = new Date(iso)
  const diff = Math.round((day(kickoff) - day(new Date(now))) / 86_400_000)
  if (diff === 0)
    return { key: 'fixture.today' }

  if (diff === 1)
    return { key: 'fixture.tomorrow' }

  return { text: kickoff.toLocaleDateString(locale, { day: 'numeric', month: 'short' }) }
}

/** Maçın beklenen golü (xG): modelin ev ve deplasman gol beklentisi. Biri yoksa null. */
export function expectedGoals(stats: StatProjection[]): { home: number; away: number } | null {
  const home = stats.find(s => s.metric === 'HomeGoals')?.expected
  const away = stats.find(s => s.metric === 'AwayGoals')?.expected

  return home != null && away != null ? { home, away } : null
}

/**
 * Tahmin maç başlamadan en fazla bu kadar dakika önce üretildiyse "maç öncesi son durumla güncellendi" notu çıkar (maç öncesi yenileme varsayılan 60 dk; tarama 5 dk'da bir olduğundan pay bırakıldı).
 */
export const PRE_MATCH_UPDATED_MINUTES = 75

/**
 * Maç öncesi yenilemede tahmin resmi 11'le yeniden üretildiyse o an (ISO); yoksa null.
 * Resmi 11 tahminden sonra açıklandıysa (lineupsAfterForecast) tahmin henüz yenilenmemiştir: null. Yoksa gece üretilen tahmin "resmi 11 ile güncellendi 23:45" görünürdü.
 * Yenileme eksik oyuncu aramasını tekrarlamaz (maliyet; kadroda olmayan oyuncu zaten oynamaz), bu yüzden eksikler bölümündeki tarama saati gece aramasının saatinde kalır. Bu saat ayrıca gösterilir ki "güncellendi ama saat eski" gibi görünmesin.
 */
export function officialLineupUpdate(f: ForecastResult): string | null {
  const checked = f.absences?.checkedAt ? Date.parse(f.absences.checkedAt) : NaN
  const generated = Date.parse(f.generatedAt)

  return !f.lineupsAfterForecast && (f.lineups ?? []).some(l => l.kind === 'Official') && !Number.isNaN(checked) && generated > checked ? f.generatedAt : null
}

/** Açık sayfada kadronun yenilenmeye başladığı süre (maça kalan dakika); sunucu resmi 11'i de bundan önce sormaz (Forecast:PreMatchMinutes). */
export const LINEUP_REFRESH_MINUTES = 45

/** Açık sayfada kadronun yenilenme aralığı; sunucu açıklanmamış kadroyu da 5 dakikada bir sorar. */
export const LINEUP_REFRESH_MS = 5 * 60_000

const officialLineups = (f: ForecastResult) => (f.lineups ?? []).filter(l => l.kind === 'Official').length

/** Resmi 11 başlama saatinde hâlâ yoksa yenilemenin sürdüğü süre (maç başladıktan sonraki dakika; maç boyunca). */
export const LINEUP_REFRESH_AFTER_MINUTES = 130

/**
 * Açık sayfa kadroyu yenilemeli mi: maça 45 dakikadan az kaldı ve tahmin henüz iki takımın resmi 11'iyle üretilmedi.
 * Maç başladıktan sonra tahmin yenilenmez; yalnızca eksik resmi 11 için sorulur (kadro geç gelebilir).
 */
export function lineupRefreshDue(f: ForecastResult, now: number): boolean {
  const left = Date.parse(f.match.kickoff) - now
  if (!(left > -LINEUP_REFRESH_AFTER_MINUTES * 60_000 && left <= LINEUP_REFRESH_MINUTES * 60_000))
    return false

  return officialLineups(f) < 2 || (left > 0 && !!f.lineupsAfterForecast)
}

/** Yenilenen tahmin ekranı değiştirmeli mi: yeni resmi 11 geldi ya da tahmin yeniden üretildi. Aynıysa ekran yeniden çizilmez. */
export function lineupRefreshed(prev: ForecastResult, next: ForecastResult): boolean {
  return prev.match.id === next.match.id && (prev.generatedAt !== next.generatedAt || officialLineups(prev) !== officialLineups(next))
}

/** Saat damgası; bugünden eskiyse gün-ay ile ("19.12 23:47"): önceki geceki tarama saati bugünün saati sanılmasın. */
export function stampTime(iso: string, locale: string, now: number = Date.now()): string {
  const d = new Date(iso)
  const clock = d.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' })

  return d.toDateString() === new Date(now).toDateString() ? clock : `${d.toLocaleDateString(locale, { day: '2-digit', month: '2-digit' })} ${clock}`
}

export function updatedBeforeMatch(f: ForecastResult): boolean {
  const kickoff = Date.parse(f.match.kickoff)
  const generated = Date.parse(f.generatedAt)

  return generated < kickoff && kickoff - generated <= PRE_MATCH_UPDATED_MINUTES * 60_000
}
/*
 * Öne çıkan tahmin kartındaki gerekçe ("Trabzonspor neden favori ?"): favoriyi rakibinden üstün kılan en belirgin 3 bilgi.
 * Saf veri + metin (reasonText); React ve Angular aynı fonksiyonu kullanır. Kaynak: API-Football (backend form satırı).
 * - Kazanma olasılığı, lig sırası, kadro değeri ve favorinin kendi eksikleri gerekçe değildir (olasılık zaten başlıkta; sıra ve kadro değeri yanıltıcı olabilir).
 * - Eksiklerden yalnızca rakibin KİLİT oyuncusu madde olur: sezonda maçların çoğunda ilk 11, gol + asistte öne çıkan ya da takımın alan lideri (en golcü, en çok asist, en çok top kapan, en çok top kesen, en çok çalım atan). Alan lideri önce ve rolüyle yazılır: "FK Jablonec eksik: J. Hübschman (en çok top kesen)".
 * - Sıra (güçlüden zayıfa): rakibin kilit eksiği => favorinin en güçlü serisi (seri uzunluğu / eşik; galibiyet, gol yememe, yenilmezlik, gol atma) => saha formu (iç saha / deplasman) => formdaki oyuncu => gol formu ("Son 5 maçta 13 gol attı, 3 gol yedi") => ikinci seri => rakibin olumsuz serisi (kazanamama, gol yeme) => rakibin çok gol yemesi => rakibin yakın maçı => puan farkı (en son; daha somut madde yoksa). Eşiği geçmeyen madde atlanır; hiçbiri yoksa bölüm gösterilmez.
 * - Beraberlik öne çıkıyorsa takımların beraberlik eğilimi ve benzer formu anlatılır.
 * Eşikler REASON_THRESHOLDS'ta.
 */
export const MAX_REASONS = 3
export const MAX_ABSENT_NAMES = 3

export const REASON_THRESHOLDS = {
  /** Oyuncu sezondaki maçların en az bu oranında ilk 11'de başladıysa "kilit". */
  keyStartShare: 0.6,
  /** Ya da sezonda en az bu kadar gol + asist yaptıysa "kilit" / "formda". */
  keyContributions: 5,
  /** Seriler: en az bu kadar maç. */
  winStreak: 3,
  cleanSheetStreak: 2,
  unbeatenStreak: 5,
  scoringStreak: 4,
  rivalWinless: 3,
  /** Rakip en az bu kadar düzenli oyuncusunu dinlendirdiyse (resmi 11) gerekçe olur. */
  rivalRotation: 3,
  /** Rakibin başka turnuvadaki sonraki maçı en çok bu kadar gün sonraysa gerekçe olur. */
  rivalNextDays: 3,
  rivalConceding: 4,
  /** Saha formu: en az bu kadar maçta, puan oranı (G=3, B=1) en az venueShare. */
  venueMatches: 3,
  venueShare: 0.67,
  /** Genel form: son 5 maç puanı rakibinkinden en az bu kadar fazlaysa. */
  formPoints: 4,
  /** Gol formu: son maçlarda (en az goalMatches) maç başı en az goalsPerMatch gol ya da en az goalDiffPerMatch averaj. */
  goalMatches: 4,
  goalsPerMatch: 2,
  goalDiffPerMatch: 1,
  /** Rakip son maçlarda maç başı en az bu kadar gol yediyse. */
  rivalConcededPerMatch: 2,
  /** Beraberlik: son 5 maçta en az bu kadar beraberlik; formlar en fazla closeFormPoints farklıysa "benzer". */
  draws: 2,
  closeFormPoints: 2,
} as const

export interface FormTally { team: string; w: number; d: number; l: number }

/**
 * Eksik kilit oyuncu ve neden kilit olduğu: takımdaki lider rolü (en golcü…), yoksa gol + asist katkısı, o da yoksa ilk 11'de başlama oranı.
 * Gerekçede oyuncunun yanında bu bilgi yazılır ("N. Dismas (16 maçta 15 kez ilk 11)").
 */
export interface AbsentKeyPlayer { name: string; role: KeyPlayerRole | null; goals: number; assists: number; starts: number; matches: number }

export type StreakKind = 'wins' | 'cleanSheets' | 'unbeaten' | 'scoring'

/** Gerekçe maddesi; team favori (beraberlikte ilgili takım), rival diğer takım. */
export type ForecastReason =
  | { kind: 'rivalKeyAbsence'; rival: string; players: AbsentKeyPlayer[]; count: number }
  | { kind: 'streak'; streak: StreakKind; count: number }
  | { kind: 'venueForm'; home: boolean; tally: FormTally; matches: number }
  | { kind: 'inFormPlayer'; player: string; team: string; goals: number; assists: number }
  | { kind: 'form'; team: FormTally; rival: FormTally }
  | { kind: 'goals'; matches: number; scored: number; conceded: number }
  | { kind: 'rivalStreak'; rival: string; streak: 'winless' | 'conceding'; count: number }
  | { kind: 'rivalConceded'; rival: string; matches: number; conceded: number }
  | { kind: 'draws'; team: string; draws: number }
  | { kind: 'formClose'; team: FormTally; rival: FormTally }
  | { kind: 'rivalRotation'; rival: string; count: number; players: string[] }
  | { kind: 'rivalNextMatch'; rival: string; days: number; competition: string }

// 1X2'de en yüksek olasılıklı taraf; team null ise beraberlik. Gerekçe başlığı bunu kullanır.
export function reasonsFavorite(f: ForecastResult): { side: 'home' | 'draw' | 'away'; team: string | null; pct: number } {
  const { match, outcomes } = f
  const sides = [
    { side: 'home' as const, pct: outcomes.home, team: match.homeTeam },
    { side: 'draw' as const, pct: outcomes.draw, team: null },
    { side: 'away' as const, pct: outcomes.away, team: match.awayTeam }
  ]

  return sides.reduce((a, b) => (b.pct > a.pct ? b : a))
}

const resultTally = (team: string, results: string): FormTally => ({
  team,
  w: [...results].filter(r => r === 'W').length,
  d: [...results].filter(r => r === 'D').length,
  l: [...results].filter(r => r === 'L').length
})
const formPoints = (x: FormTally) => x.w * 3 + x.d

// Son en çok 5 maçın atılan / yenen golleri (skoru bilinen maçlar); yeterli maç yoksa null.
const goalTotals = (recent: TeamRecentMatch[] | null | undefined) => {
  const games = (recent ?? []).slice(0, 5).filter(m => m.goalsFor != null && m.goalsAgainst != null)

  return games.length >= REASON_THRESHOLDS.goalMatches
    ? { matches: games.length, scored: games.reduce((a, m) => a + m.goalsFor!, 0), conceded: games.reduce((a, m) => a + m.goalsAgainst!, 0) }
    : null
}

// Soyadı anahtarı ("D. Vlahović" ve "Dušan Vlahović" => "vlahovic"): aksanlar atılır, küçük harf, son sözcük.
const surnameKey = (name: string) =>
  name.normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/ı/g, 'i').toLowerCase().trim().split(/\s+/).pop() ?? ''

/** Kilit oyuncu: sezonda maçların çoğunda ilk 11, gol + asistte öne çıkan ya da takımın alan lideri. */
export const isKeyPlayer = (p: KeyPlayer) =>
  (p.teamMatches > 0 && p.starts / p.teamMatches >= REASON_THRESHOLDS.keyStartShare)
  || p.goals + p.assists >= REASON_THRESHOLDS.keyContributions
  || (p.roles?.length ?? 0) > 0

// Rol sırası: gerekçede gösterilen rol (birden çok liderlikte ilki).
const ROLE_ORDER: KeyPlayerRole[] = ['topScorer', 'topAssister', 'topDribbler', 'topTackler', 'topInterceptor']
const mainRole = (p: KeyPlayer): KeyPlayerRole | null => ROLE_ORDER.find(r => p.roles?.includes(r)) ?? null

/*
 * Oyuncu bu maçın ilk 11'inde mi: resmi 11 varsa ona (yedekteki oyuncu da sayılmaz, en fazla bir süre oynar), yoksa muhtemel 11'e bakılır. Takımın 11'i hiç yoksa bilinmez, true.
 * Eşleştirme oyuncu numarasıyla, numarası yoksa soyadıyla. Kadroya alınmayan, sürpriz dinlendirilen ya da son anda çıkarılan oyuncu "formda" gerekçesi olmaz.
 */
function inStartingEleven(f: ForecastResult, team: string, player: KeyPlayer): boolean {
  const lineup = (f.lineups ?? []).find(l => l.team === team && l.kind === 'Official')
    ?? (f.absences?.lineups ?? []).find(l => l.team === team)
  if (!lineup || lineup.players.length === 0)
    return true

  return lineup.players.some(p => (p.playerId != null && p.playerId === player.playerId) || surnameKey(p.name) === surnameKey(player.name))
}

export function forecastReasons(f: ForecastResult): ForecastReason[] {
  const { match } = f
  const T = REASON_THRESHOLDS
  const favorite = reasonsFavorite(f)
  const forms = f.absences?.form ?? []
  const formOf = (team: string) => forms.find(x => x.team === team)
  const tallyOf = (team: string) => {
    const last5 = formOf(team)?.last5

    return last5 && last5.length >= 3 ? resultTally(team, last5) : null
  }

  if (favorite.side === 'draw') {
    const reasons: ForecastReason[] = []
    for (const team of [match.homeTeam, match.awayTeam]) {
      const t = tallyOf(team)
      if (t && t.d >= T.draws)
        reasons.push({ kind: 'draws', team, draws: t.d })
    }
    const home = tallyOf(match.homeTeam)
    const away = tallyOf(match.awayTeam)
    if (home && away && Math.abs(formPoints(home) - formPoints(away)) <= T.closeFormPoints)
      reasons.push({ kind: 'formClose', team: home, rival: away })

    return reasons.slice(0, MAX_REASONS)
  }

  const teamName = favorite.side === 'home' ? match.homeTeam : match.awayTeam
  const rivalName = favorite.side === 'home' ? match.awayTeam : match.homeTeam
  const fav = formOf(teamName)
  const rival = formOf(rivalName)
  const out = (f.absences?.players ?? []).filter(p => p.status !== 'Doubtful')
  const outIds = new Set(out.map(p => p.playerId).filter((id): id is number => id != null))
  const primary: ForecastReason[] = []
  const secondary: ForecastReason[] = []

  // Rakibin eksik kilit oyuncuları (oyuncu numarasıyla eşlenir; numarası olmayan eksik sayılmaz). Alan liderleri önce.
  const rivalKeys = (rival?.keyPlayers ?? [])
    .filter(p => isKeyPlayer(p) && outIds.has(p.playerId))
    .map(p => ({ name: p.name, role: mainRole(p), goals: p.goals, assists: p.assists, starts: p.starts, matches: p.teamMatches }))
    .sort((a, b) => (a.role ? ROLE_ORDER.indexOf(a.role) : ROLE_ORDER.length) - (b.role ? ROLE_ORDER.indexOf(b.role) : ROLE_ORDER.length))
  if (rivalKeys.length > 0)
    primary.push({ kind: 'rivalKeyAbsence', rival: rivalName, players: rivalKeys.slice(0, MAX_ABSENT_NAMES), count: rivalKeys.length })

  // Rakibin rotasyonu (resmi 11'de olmayan düzenli oyuncular): maçı önceliklendirmediğinin en güçlü işareti, en başa.
  if (rival?.restedRegulars && rival.restedRegulars.length >= T.rivalRotation)
    primary.unshift({ kind: 'rivalRotation', rival: rivalName, count: rival.restedRegulars.length, players: rival.restedRegulars.slice(0, MAX_ABSENT_NAMES) })

  // Favorinin serileri: eşiğine göre en güçlüsü (seri / eşik) öne, ikincisi sona. Galibiyet serisi varsa yenilmezlik yazılmaz.
  const s = fav?.streaks
  const streaks: { reason: ForecastReason; strength: number }[] = []
  const addStreak = (streak: StreakKind, count: number, threshold: number) => {
    if (count >= threshold)
      streaks.push({ reason: { kind: 'streak', streak, count }, strength: count / threshold })
  }
  if (s) {
    addStreak('wins', s.wins, T.winStreak)
    addStreak('cleanSheets', s.cleanSheets, T.cleanSheetStreak)
    if (s.wins < T.winStreak)
      addStreak('unbeaten', s.unbeaten, T.unbeatenStreak)

    addStreak('scoring', s.scoring, T.scoringStreak)
  }

  const [firstStreak, secondStreak] = streaks.sort((a, b) => b.strength - a.strength).map(x => x.reason)
  if (firstStreak)
    primary.push(firstStreak)

  // Saha formu: ev sahibi favoride iç saha, deplasman favorisinde deplasman maçları.
  if (fav?.venueForm && fav.venueForm.length >= T.venueMatches) {
    const tally = resultTally(teamName, fav.venueForm)
    if (formPoints(tally) / (fav.venueForm.length * 3) >= T.venueShare)
      primary.push({ kind: 'venueForm', home: favorite.side === 'home', tally, matches: fav.venueForm.length })
  }

  // Formdaki oyuncu: eksik listesinde hiç olmayan (şüpheli de dahil), ilk 11'de görünen (inStartingEleven), sezonda en çok gol + asist yapan.
  // Numarası eşleşmeyen eksik oyuncu takım + soyadıyla dışlanır; maça çıkıp çıkmayacağı belli olmayan oyuncu gerekçe olmaz.
  const listed = f.absences?.players ?? []
  const listedIds = new Set(listed.map(p => p.playerId).filter((id): id is number => id != null))
  const listedSurnames = new Set(listed.filter(p => p.team === teamName).map(p => surnameKey(p.player)))
  const star = (fav?.keyPlayers ?? [])
    .filter(p => !listedIds.has(p.playerId) && !listedSurnames.has(surnameKey(p.name)) && p.goals + p.assists >= T.keyContributions)
    .filter(p => inStartingEleven(f, teamName, p))
    .sort((a, b) => b.goals + b.assists - (a.goals + a.assists))[0]
  if (star)
    primary.push({ kind: 'inFormPlayer', player: star.name, team: teamName, goals: star.goals, assists: star.assists })

  // Gol formu: favori son maçlarda çok gol atıyor ya da rakiplerini açık farkla geçiyor.
  const goals = goalTotals(fav?.recent)
  if (goals && (goals.scored >= T.goalsPerMatch * goals.matches || goals.scored - goals.conceded >= T.goalDiffPerMatch * goals.matches))
    secondary.push({ kind: 'goals', ...goals })

  if (secondStreak)
    secondary.push(secondStreak)

  // Rakibin birkaç gün sonra başka turnuvada maçı var (önceliği orası olabilir); rotasyon zaten yazıldıysa tekrarlanmaz.
  const rivalNext = rival?.nextMatch
  if (rivalNext && rivalNext.competition !== match.league && !primary.some(r => r.kind === 'rivalRotation')) {
    const days = dayDiff(istanbulDay(match.kickoff), istanbulDay(rivalNext.kickoff))
    if (days > 0 && days <= T.rivalNextDays)
      secondary.push({ kind: 'rivalNextMatch', rival: rivalName, days, competition: rivalNext.competition })
  }

  const rs = rival?.streaks
  if (rs && rs.winless >= T.rivalWinless)
    secondary.push({ kind: 'rivalStreak', rival: rivalName, streak: 'winless', count: rs.winless })
  else if (rs && rs.conceding >= T.rivalConceding)
    secondary.push({ kind: 'rivalStreak', rival: rivalName, streak: 'conceding', count: rs.conceding })

  // Rakibin savunması son maçlarda çok gol yiyor.
  const rivalGoals = goalTotals(rival?.recent)
  if (rivalGoals && rivalGoals.conceded >= T.rivalConcededPerMatch * rivalGoals.matches)
    secondary.push({ kind: 'rivalConceded', rival: rivalName, matches: rivalGoals.matches, conceded: rivalGoals.conceded })

  // Genel form farkı (puanla) en son: daha somut gerekçe yoksa yazılır; galibiyet serisi zaten anlatıyorsa tekrarlanmaz.
  const favTally = tallyOf(teamName)
  const rivalTally = tallyOf(rivalName)
  if (favTally && rivalTally && formPoints(favTally) - formPoints(rivalTally) >= T.formPoints && !(s && s.wins >= 4))
    secondary.push({ kind: 'form', team: favTally, rival: rivalTally })

  return [...primary, ...secondary].slice(0, MAX_REASONS)
}

type Translate = (key: MessageKey, params?: Record<string, string | number>) => string

/**
 * Favorinin şüpheli kilit oyuncuları (maç günü netleşecek): gerekçenin altında "Belirsiz" notu olarak gösterilir.
 * Favori yoksa (beraberlik) ya da şüpheli kilit oyuncu yoksa null; en çok MAX_ABSENT_NAMES oyuncu, gol + asisti çok olan önce.
 */
export function favoriteDoubts(f: ForecastResult): { team: string; players: { name: string; goals: number; assists: number }[]; count: number } | null {
  const favorite = reasonsFavorite(f)

  if (!favorite.team)
    return null

  const team = favorite.team
  const keys = (f.absences?.form?.find(x => x.team === team)?.keyPlayers ?? []).filter(isKeyPlayer)
  const players = (f.absences?.players ?? [])
    .filter(p => p.team === team && p.status === 'Doubtful')
    .map(p => ({ p, k: keys.find(x => (p.playerId != null && x.playerId === p.playerId) || surnameKey(x.name) === surnameKey(p.player)) }))
    .filter((x): x is { p: TeamAbsence; k: KeyPlayer } => x.k !== undefined)
    .map(x => ({ name: x.p.player, goals: x.k.goals, assists: x.k.assists }))
    .sort((a, b) => b.goals + b.assists - (a.goals + a.assists))

  return players.length > 0 ? { team, players: players.slice(0, MAX_ABSENT_NAMES), count: players.length } : null
}

/** "Beşiktaş'ta Dušan Vlahović (13 gol) maç günü netleşecek." */
export function favoriteDoubtsText(d: NonNullable<ReturnType<typeof favoriteDoubts>>, t: Translate): string {
  const names = d.players.map(p => (p.goals > 0 ? t('reasons.playerGoals', { player: p.name, n: p.goals }) : p.name)).join(', ')
    + (d.count > d.players.length ? ` +${d.count - d.players.length}` : '')

  return t('reasons.favoriteDoubt', { team: d.team, teamIn: turkishLocative(d.team), names })
}

/**
 * Gerekçe maddesinin metni. React ve Angular aynı metni üretir.
 * Form özeti açık yazılır ve sıfır olan sonuç atlanır: "2 galibiyet, 1 beraberlik, 2 mağlubiyet", "1 galibiyet, 4 mağlubiyet".
 * Formdaki oyuncu takımıyla: "Amed'de Gift Orban formda, sezonda 12 gol ve 4 asist katkısı var." (bulunma eki: turkishLocative).
 */
// Kilit oyuncunun nedeni: lider rolü, yoksa gol + asist (eşik üstündeyse), yoksa ilk 11 oranı; hiçbiri yoksa yalnızca ad.
function keyPlayerText(p: AbsentKeyPlayer, t: Translate): string {
  if (p.role)
    return t('reasons.playerRole', { player: p.name, role: t(ROLE_KEYS[p.role]) })

  if (p.goals + p.assists >= REASON_THRESHOLDS.keyContributions)
    return p.assists > 0 ? t('reasons.playerContrib', { player: p.name, goals: p.goals, assists: p.assists }) : t('reasons.playerGoals', { player: p.name, n: p.goals })

  if (p.matches > 0 && p.starts > 0)
    return t('reasons.playerStarts', { player: p.name, starts: p.starts, matches: p.matches })

  return p.name
}

export function reasonText(r: ForecastReason, t: Translate): string {
  const tally = (x: FormTally) => [
    x.w > 0 ? t('reasons.tallyW', { n: x.w }) : null,
    x.d > 0 ? t('reasons.tallyD', { n: x.d }) : null,
    x.l > 0 ? t('reasons.tallyL', { n: x.l }) : null
  ].filter(Boolean).join(', ')
  switch (r.kind) {
    case 'rivalKeyAbsence': {
      // "J. Hübschman (en çok top kesen), N. Dismas (16 maçta 15 kez ilk 11) +1": neden kilit olduğu oyuncunun yanında yazılır.
      const names = r.players.map(p => keyPlayerText(p, t)).join(', ')
        + (r.count > r.players.length ? ` +${r.count - r.players.length}` : '')

      return t('reasons.rivalKeyAbsence', { rival: r.rival, names })
    }
    case 'streak':
      return t(STREAK_KEYS[r.streak], { n: r.count })
    case 'venueForm':
      return t(r.home ? 'reasons.venueHome' : 'reasons.venueAway', { n: r.matches, form: tally(r.tally) })
    case 'inFormPlayer':
      return r.assists > 0
        ? t('reasons.inFormPlayer', { player: r.player, team: r.team, teamIn: turkishLocative(r.team), goals: r.goals, assists: r.assists })
        : t('reasons.inFormPlayerGoals', { player: r.player, team: r.team, teamIn: turkishLocative(r.team), goals: r.goals })
    case 'form':
      return t('reasons.form', { team: r.team.team, points: formPoints(r.team), rival: r.rival.team, rivalPoints: formPoints(r.rival), n: r.team.w + r.team.d + r.team.l })
    case 'goals':
      return t('reasons.goals', { n: r.matches, scored: r.scored, conceded: r.conceded })
    case 'rivalConceded':
      return t('reasons.rivalConceded', { rival: r.rival, n: r.matches, conceded: r.conceded })
    case 'rivalStreak':
      return t(r.streak === 'winless' ? 'reasons.rivalWinless' : 'reasons.rivalConceding', { rival: r.rival, n: r.count })
    case 'draws':
      return t('reasons.draws', { team: r.team, n: r.draws })
    case 'formClose':
      return t('reasons.formClose', { team: r.team.team, form: tally(r.team), rival: r.rival.team, rivalForm: tally(r.rival) })
    case 'rivalRotation':
      return t('reasons.rivalRotation', { rival: r.rival, n: r.count, names: r.players.join(', ') + (r.count > r.players.length ? ` +${r.count - r.players.length}` : '') })
    case 'rivalNextMatch':
      return t('reasons.rivalNextMatch', { rival: r.rival, n: r.days, competition: leagueText(r.competition, t) })
  }
}

export const ROLE_KEYS: Record<KeyPlayerRole, MessageKey> = {
  topScorer: 'reasons.role.topScorer',
  topAssister: 'reasons.role.topAssister',
  topTackler: 'reasons.role.topTackler',
  topInterceptor: 'reasons.role.topInterceptor',
  topDribbler: 'reasons.role.topDribbler',
}

const STREAK_KEYS: Record<StreakKind, MessageKey> = {
  wins: 'reasons.streakWins',
  cleanSheets: 'reasons.streakCleanSheets',
  unbeaten: 'reasons.streakUnbeaten',
  scoring: 'reasons.streakScoring',
}

// Gerekçe maddelerinin simgeleri: 24×24 SVG yolu (çizgi ile çizilir, renk CSS'ten). Her iki uygulamada aynı.
export const REASON_ICONS: Record<ForecastReason['kind'], string> = {
  rivalKeyAbsence: 'M9.5 4h5v5.5H20v5h-5.5V20h-5v-5.5H4v-5h5.5z',
  streak: 'M12 3c1 3.5 5 5.5 5 10a5 5 0 0 1-10 0c0-2 1-3.5 2-4.5.3 1.6 1.2 2.5 2 2.5 0-3 .5-5.5 1-8z',
  venueForm: 'M3 11l9-7 9 7M5 9.5V20h14V9.5M10 20v-5h4v5',
  inFormPlayer: 'm12 3.2 2.7 5.5 6 .9-4.35 4.25 1.03 6L12 17l-5.38 2.85 1.03-6L3.3 9.6l6-.9z',
  form: 'M3 17l6-6 4 4 7-7M14 8h6v6',
  goals: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 7.5l3.8 2.8-1.5 4.4H9.7l-1.5-4.4z',
  rivalStreak: 'M3 7l6 6 4-4 8 8M15 17h6v-6',
  rivalConceded: 'M3 7l6 6 4-4 8 8M15 17h6v-6',
  draws: 'M5 9h14M5 15h14',
  formClose: 'M3 17l6-6 4 4 7-7M14 8h6v6',
  rivalRotation: 'M4 12a8 8 0 0 1 14-5.3M20 12a8 8 0 0 1-14 5.3M18 3v4h-4M6 21v-4h4',
  rivalNextMatch: 'M4 6h16v14H4zM4 10h16M9 3v4M15 3v4',
}

/** Maçın yolculuk türü: API'nin verdiği, yoksa iç saha maçında 'home'; deplasmanda mesafe bilinmiyorsa null ("@" gösterilir). */
export const travelOf = (m: { isHome: boolean | null; travel?: 'home' | 'bus' | 'plane' | null }) =>
  m.travel ?? (m.isHome === true ? 'home' as const : null)

/** Yolculuk simgesinin açıklaması (title / aria-label). */
export const TRAVEL_TITLE_KEYS: Record<'home' | 'bus' | 'plane', MessageKey> = {
  home: 'recentForm.vsHome',
  bus: 'recentForm.bus',
  plane: 'recentForm.plane',
}

// Son maçlar tablosundaki yolculuk simgeleri (24×24, içi dolu; Material Icons, Apache 2.0): iç saha ev, yakın deplasman otobüs, uzak deplasman uçak. fill="currentColor" ile çizilir.
export const TRAVEL_ICONS: Record<'home' | 'bus' | 'plane', string> = {
  home: 'M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z',
  bus: 'M4 16c0 .88.39 1.67 1 2.22V20c0 .55.45 1 1 1h1c.55 0 1-.45 1-1v-1h8v1c0 .55.45 1 1 1h1c.55 0 1-.45 1-1v-1.78c.61-.55 1-1.34 1-2.22V6c0-3.5-3.58-4-8-4s-8 .5-8 4v10zm3.5 1c-.83 0-1.5-.67-1.5-1.5S6.67 14 7.5 14s1.5.67 1.5 1.5S8.33 17 7.5 17zm9 0c-.83 0-1.5-.67-1.5-1.5s.67-1.5 1.5-1.5 1.5.67 1.5 1.5-.67 1.5-1.5 1.5zm1.5-6H6V6h12v5z',
  plane: 'M21 16v-2l-8-5V3.5c0-.83-.67-1.5-1.5-1.5S10 2.67 10 3.5V9l-8 5v2l8-2.5V19l-2 1.5V22l3.5-1 3.5 1v-1.5L13 19v-5.5l8 2.5z',
}

/**
 * Paylaşım metni: "Galatasaray – Fenerbahçe Bugün 20:00 beIN SPORTS 1 Muhtemel Skor 2-1".
 * Yayıncı (Türkiye) bilinmiyorsa yazılmaz; panelden girilen yayıncı backend'de araştırmanın bulduğunun yerine geçer.
 * Gün: bugün / yarın, önümüzdeki 6 gün içinde gün adı (Cumartesi, Pazar…), daha ileride ya da geçmişte kısa tarih ("20 Ara").
 * Saat cihazın saatiyle; skor yoksa yazılmaz. React ve Angular aynı metni üretir.
 */
export function shareText(f: ForecastResult, t: Translate, locale: string, now: number = Date.now()): string {
  const { day, time, broadcast, score } = shareCardText(f, t, locale, now)

  return [
    t('share.match', { teams: `${f.match.homeTeam} – ${f.match.awayTeam}`, day, time }),
    broadcast,
    score ? t('share.score', { score }) : null
  ].filter(Boolean).join(' ')
}

/** Paylaşım metninin ve görselinin (ShareCard) ortak parçaları. */
export const shareCardText = (f: ForecastResult, t: Translate, locale: string, now: number = Date.now()) => ({
  day: shareDay(f.match.kickoff, now, locale, t),
  time: new Date(f.match.kickoff).toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit' }),
  broadcast: f.absences?.broadcast?.trim() || null,
  score: shareScore(f)
})

// Paylaşım metnindeki gün: Bugün / Yarın / gün adı (en çok 6 gün sonrası) / kısa tarih.
function shareDay(iso: string, now: number, locale: string, t: Translate): string {
  const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime()
  const kickoff = new Date(iso)
  const diff = Math.round((day(kickoff) - day(new Date(now))) / 86_400_000)
  if (diff === 0)
    return t('fixture.today')

  if (diff === 1)
    return t('fixture.tomorrow')

  if (diff > 1 && diff < 7) {
    const name = kickoff.toLocaleDateString(locale, { weekday: 'long' })

    return name.charAt(0).toLocaleUpperCase(locale) + name.slice(1)
  }

  return kickoff.toLocaleDateString(locale, { day: 'numeric', month: 'short' })
}

// Paylaşım metnindeki muhtemel maç sonu skoru: ekrandaki "Maç sonucu … · en olası 2-1" ile aynı (sonuçla uyumlu skor).
export const shareScore = (f: ForecastResult): string | null =>
  periodSummaries(f).find(p => p.period === 'fullTime')?.score ?? null

/*
 * Analiz sürerken gösterilen adımlar (iskelet görünüm). Gerçek ilerleme değil, tipik sürelere göre: backend tek istekte döner; adım, isteğin başlamasından geçen süreye göre seçilir. Son adımda kalır.
 */
export const LOADING_STEPS = [
  { key: 'form', afterMs: 0 },
  { key: 'absences', afterMs: 5_000 },
  { key: 'odds', afterMs: 12_000 },
  { key: 'writing', afterMs: 20_000 }
] as const

export type LoadingStep = (typeof LOADING_STEPS)[number]['key']

export const loadingStepIndex = (elapsedMs: number) =>
  LOADING_STEPS.reduce((index, step, i) => (elapsedMs >= step.afterMs ? i : index), 0)

/*
 * Form rozetinin ipucu (üzerine gelince / dokununca): "Samsunspor 3-1" ve altında "07/12 · İç saha · Süper Lig".
 * Maç bilgisi yoksa yalnızca sonucun adı (Galibiyet…). Satırlar \n ile ayrılır (CSS white-space: pre-line).
 */
export function formTip(result: FormResult, m: TeamRecentMatch | undefined, t: Translate, locale: string): string {
  if (!m)
    return t(FORM_NAME[result])

  const score = m.goalsFor != null && m.goalsAgainst != null ? `${m.goalsFor}-${m.goalsAgainst}` : t(FORM_NAME[result])
  const venue = m.isHome == null ? null : t(m.isHome ? 'context.venueHomeShort' : 'context.venueAwayShort')
  const day = new Date(m.kickoff).toLocaleDateString(locale, { day: '2-digit', month: '2-digit' })

  return [`${m.opponent ?? t(FORM_NAME[result])} ${m.opponent ? score : ''}`.trim(), [day, venue, m.competition && leagueText(m.competition, t)].filter(Boolean).join(' · ')].join('\n')
}

/*
 * Maç bağlamı tablosu: satırlarda bilgi, sütunlarda iki takım (ev sahibi solda); sonraki maç satırı (kaç gün sonra, turnuva, rakip) maçın önceliğini gösterir. Form ve dinlenme satırları bileşende çizilir (rozet, etiket); burada yalnızca metin satırları. İki takımda da değeri olmayan satır çıkmaz; eksik hücre "–".
 * better: o satırda daha iyi olan taraf kalın yazılır (sıra ve yenen golde küçük, atılan golde ve kadro değerinde büyük olan).
 */
export interface ContextCell { text: string; sub?: string }
export interface ContextRow { key: MessageKey; home: ContextCell | null; away: ContextCell | null; better: 'home' | 'away' | null }

export function contextRows(home: TeamContext | undefined, away: TeamContext | undefined, t: Translate, locale: string): ContextRow[] {
  const num = (n: number) => n.toLocaleString(locale, { maximumFractionDigits: 2 })
  const better = (h: number | null | undefined, a: number | null | undefined, higher: boolean): 'home' | 'away' | null =>
    h == null || a == null || h === a ? null : (h > a) === higher ? 'home' : 'away'
  const row = (key: MessageKey, cell: (c: TeamContext) => ContextCell | null, value?: (c: TeamContext) => number | null, higher = true): ContextRow | null => {
    const h = home ? cell(home) : null
    const a = away ? cell(away) : null
    if (!h && !a)
      return null

    return { key, home: h, away: a, better: value ? better(home && value(home), away && value(away), higher) : null }
  }

  return [
    row('context.row.position', c => (c.position != null ? { text: rankLabel(c.position, locale) } : null), c => c.position, false),
    row('context.row.venue', c => (c.goalsFor != null || c.goalsAgainst != null
      ? { text: t(c.home ? 'context.venueHomeShort' : 'context.venueAwayShort'), sub: c.venueMatches != null ? t('context.venueMatches', { n: c.venueMatches }) : undefined }
      : null)),
    row('context.row.scored', c => (c.goalsFor != null ? { text: num(c.goalsFor) } : null), c => c.goalsFor),
    row('context.row.conceded', c => (c.goalsAgainst != null ? { text: num(c.goalsAgainst) } : null), c => c.goalsAgainst, false),
    // Son 5 maç xG: atılan – verilen (sağlayıcı xG vermiyorsa satır çıkmaz); fark büyük olan taraf kalın.
    row('context.row.xg', c => (c.xg ? { text: `${num(c.xg.for)} – ${num(c.xg.against)}`, sub: t('context.xgMatches', { n: c.xg.matches }) } : null), c => (c.xg ? c.xg.for - c.xg.against : null)),
    row('context.row.squad', c => (c.squadValue != null ? { text: squadValueText(c.squadValue, locale) } : null), c => c.squadValue),
    row('context.row.rested', c => (c.rested
      ? { text: c.rested.length === 0 ? t('context.restedNone') : t('context.restedCount', { n: c.rested.length }), sub: c.rested.slice(0, MAX_ABSENT_NAMES).join(', ') + (c.rested.length > MAX_ABSENT_NAMES ? ` +${c.rested.length - MAX_ABSENT_NAMES}` : '') || undefined }
      : null), c => (c.rested ? c.rested.length : null), false),
    row('context.row.next', c => (c.next
      ? { text: t('context.nextDays', { n: c.next.days }), sub: [leagueText(c.next.competition, t), c.next.opponent].filter(Boolean).join(' · ') }
      : null)),
  ].filter((r): r is ContextRow => r !== null)
}

/*
 * Kadro değeri çubuğu: iki takımın değeri biliniyorsa ev sahibinin payı (%) ve değerli olanın farkı ("%17 daha değerli", büyük / küçük - 1). Biri eksikse null (çubuk çizilmez, değer tabloda kalır).
 */
export function squadShare(home: TeamContext | undefined, away: TeamContext | undefined): { homeShare: number; richer: string; diff: number } | null {
  const h = home?.squadValue, a = away?.squadValue
  if (!home || !away || h == null || a == null || h <= 0 || a <= 0)
    return null

  const [big, small, richer] = h >= a ? [h, a, home.team] : [a, h, away.team]

  return { homeShare: (h / (h + a)) * 100, richer, diff: Math.round((big / small - 1) * 100) }
}

/*
 * Öne çıkan tahminin isabet rozeti (ana sayfa isabet özetinden, son 30 gün): tahminin pazarı özetteki pazarlardaysa o pazarın isabeti ("Benzer tahminlerde"), değilse genel isabet. Özet yoksa ya da örnek azsa (oran null) rozet yok.
 */
export function accuracyBadge(summary: AccuracySummary | null | undefined, top: Prediction | undefined):
  { kind: 'market' | 'all'; rate: number; picks: number; days: number } | null {
  if (!summary || !top)
    return null

  const market = summary.markets.find(m => m.market === top.market && m.hitRate != null)
  if (market)
    return { kind: 'market', rate: Math.round(market.hitRate!), picks: market.picks, days: summary.days }

  return summary.pickHitRate != null ? { kind: 'all', rate: Math.round(summary.pickHitRate), picks: summary.picks, days: summary.days } : null
}

/*
 * Takım adına Türkçe bulunma eki (kesme işaretiyle): "Amed'de", "Galatasaray'da", "Göztepe'de", "Konyaspor'da", "Çorum FK'da".
 * Ünlü uyumu son ünlüye göre (a ı o u => a, e i ö ü => e); sert ünsüzle (ç f h k p s ş t) biten adda d => t ("Gaziantep'te").
 * Son sözcük kısaltmaysa (FK, SK, FC) harfin okunuşu esas alınır: k "ka" (FK'da), diğerleri "-e" ile okunur (FC'de).
 */
export function turkishLocative(name: string): string {
  const word = name.trim().split(/\s+/).pop() ?? ''
  const isAbbr = word.length > 1 && word === word.toLocaleUpperCase('tr-TR') && /\p{L}/u.test(word)
  if (isAbbr)
    return `${name}'${word.endsWith('K') ? 'da' : 'de'}`

  const lower = word.toLocaleLowerCase('tr-TR')
  const vowel = [...lower].reverse().find(c => 'aıoueiöü'.includes(c))
  const back = vowel ? 'aıou'.includes(vowel) : true
  const last = lower.at(-1) ?? ''
  const hard = 'çfhkpsşt'.includes(last)

  return `${name}'${hard ? 't' : 'd'}${back ? 'a' : 'e'}`
}