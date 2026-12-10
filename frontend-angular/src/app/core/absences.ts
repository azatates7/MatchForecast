import type {
  AbsenceReport, AbsenceSource, ForecastResult, LocalizedText, MatchPlayerRatings, MatchSummary, PlayerPosition, PlayerRating, RefereeInfo, StatProjection, TeamAbsence,
  TeamForm, TeamLineup
} from './types'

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
 * Puan durumunda satırın bölgesi (sol şerit rengi), API'nin açıklamasından: Şampiyonlar Ligi, Avrupa Ligi, Konferans
 * Ligi, üst lig / play-off, küme düşme. Bilinmiyorsa null.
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
 * Skoru değişen maçlar (listede ya da maç başlığında kısa süre parlar). Yalnızca önceki yenilemede de skoru bilinen maç
 * sayılır: ilk yükleme ve başlama (skorsuz → 0-0) animasyon oynatmaz. next: sonraki karşılaştırma için skorlar.
 */
export function scoreChanges(prev: ReadonlyMap<number, string>, matches: MatchSummary[]): { next: Map<number, string>; changed: number[] } {
  const next = new Map<number, string>()
  const changed: number[] = []
  for (const m of matches) {
    const key = goalKey(m)
    if (key === null) continue
    const before = prev.get(m.id)
    if (before !== undefined && before !== key) changed.push(m.id)
    next.set(m.id, key)
  }
  return { next, changed }
}

export function standingZone(description: string | null): StandingZone | null {
  const d = description?.toLowerCase() ?? ''
  if (d.includes('relegation')) return 'relegation'
  if (d.includes('champions league')) return 'cl'
  if (d.includes('europa league')) return 'el'
  if (d.includes('conference league')) return 'ecl'
  if (d.includes('promotion') || d.includes('play-off') || d.includes('playoff')) return 'promotion'
  return null
}

// "Mauro Icardi" → "MI", "Talisca" → "TA"; nokta ve tire ayırıcıdır.
export function playerInitials(name: string): string {
  const parts = name.split(/[\s.\-]+/).filter(Boolean)
  if (parts.length === 0) return '?'
  if (parts.length === 1) return parts[0].slice(0, 2).toLocaleUpperCase('tr-TR')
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

export function groupAbsences(match: MatchSummary, players: TeamAbsence[]): { team: string; absences: Absence[] }[] {
  return [match.homeTeam, match.awayTeam].map(team => ({
    team,
    absences: players
      .filter(p => p.team === team)
      .map(p => ({
        player: p.player,
        kind: absenceKind(p.status),
        reason: p.reason,
        photo: p.photo ?? null,
        initials: playerInitials(p.player),
        position: p.position ?? null,
        number: p.number ?? null,
        playerId: p.playerId ?? null
      }))
  }))
}

// Eksik listesi gösterilebilir mi: maç günü taraması veya maç öncesi ön bilgi.
export function hasAbsenceList(report: AbsenceReport | null | undefined): boolean {
  return report?.state === 'Ready' || report?.state === 'Preliminary'
}

// Dipnot: tahminin hangi eksik oyuncu (ve hakem) bilgisiyle üretildiğini söyler.
export function absenceFootnote(report: AbsenceReport | null | undefined) {
  if (report?.state === 'Preliminary') return 'forecast.footnotePreliminary' as const
  if (report?.state === 'Ready' && refereeUsedInForecast(report.referee)) return 'forecast.footnoteReferee' as const
  if (report?.state === 'Ready') return 'forecast.footnote' as const
  if (report?.state === 'Pending') return 'forecast.footnotePending' as const
  return 'forecast.footnoteNoAbsences' as const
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
// Bayrak kodu (backend CountryCodes: "tr", "gb-eng") → API-Football bayrak görseli ve kısa etiket ("TR", "ENG").
export const flagUrl = (code: string) => `https://media.api-sports.io/flags/${code}.svg`
export const countryLabel = (code: string) => (code.startsWith('gb-') ? code.slice(3) : code).toUpperCase()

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
  if (s.title) return s.title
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
  congested: boolean
  /** Kadro piyasa değeri (euro); yalnızca UEFA turnuvalarında. */
  squadValue: number | null
}

// Kadro değeri kısa biçimde: "€312,5 Mn" / "€1,04 Mr" (tr), "€312.5M" / "€1.04B" (en). Milyarda iki basamak (1,04 → "1" olmasın).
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
      return {
        team: f.team,
        home: f.team === match.homeTeam,
        // Backend "en yeni önce" verir; ekranda Maçkolik / FotMob gibi en eski solda, en son maç sağda gösterilir.
        form: (f.last5 ?? '').split('').filter((c): c is FormResult => c === 'W' || c === 'D' || c === 'L').reverse(),
        position: f.leaguePosition,
        venueMatches: f.venueMatches,
        goalsFor: f.venueGoalsFor,
        goalsAgainst: f.venueGoalsAgainst,
        restDays,
        previousCompetition: restDays !== null ? f.lastMatchCompetition ?? null : null,
        congested: restDays !== null && restDays <= CONGESTED_DAYS,
        squadValue: f.squadValueEur ?? null
      }
    })
    .filter(c => c.form.length > 0 || c.position !== null || c.goalsFor !== null || c.goalsAgainst !== null || c.restDays !== null
      || c.squadValue !== null)
    .sort((a, b) => Number(b.home) - Number(a.home))
}

// Formu olan takımlar (form satırı) ve dinlenme bilgisi olan takımlar (dinlenme satırı) ayrı gösterilir.
export const hasFormLine = (c: TeamContext) =>
  c.form.length > 0 || c.position !== null || c.goalsFor !== null || c.goalsAgainst !== null || c.squadValue !== null

/** Bir takımın gösterilecek ilk 11'i: resmi açıklandıysa resmi, yoksa muhtemel; ikisi de yoksa kind null ve liste boş. */
export interface LineupView {
  team: string
  formation: string | null
  kind: TeamLineup['kind'] | null
  players: { name: string; number: number | null; position: PlayerPosition | null; photo: string | null; initials: string; playerId: number | null }[]
}

// Her zaman iki takım (ev sahibi önce); takım bazında resmi 11 muhtemelin yerine geçer. 11'i bulunamayan takım kind = null ile döner, ekranda "bulunamadı" yazılır.
export function matchLineups(f: ForecastResult): LineupView[] {
  const official = f.lineups ?? []
  const probable = f.absences?.lineups ?? []
  return [f.match.homeTeam, f.match.awayTeam]
    .map(team => official.find(l => l.team === team) ?? probable.find(l => l.team === team)
      ?? { team, formation: null, players: [], kind: null })
    .map(l => ({
      team: l.team,
      formation: l.formation,
      kind: l.kind,
      players: l.players.map(p => ({
        name: p.name,
        number: p.number ?? null,
        position: p.position ?? null,
        photo: p.photo ?? null,
        initials: playerInitials(p.name),
        playerId: p.playerId ?? null
      }))
    }))
}

/**
 * Saha görünümü için oyuncuları dizilişe göre satırlara böler: önce kaleci, sonra dizilişteki her hat (ör. 4-2-3-1 → [1, 4, 2, 3, 1]). Liste sırası kaleciden hücuma doğrudur (muhtemel 11 böyle istenir, resmi 11 API'de böyle gelir).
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

/** Sahada gösterilecek kısa ad: "Carl Rushworth" → "C. Rushworth"; tek parçalı ad olduğu gibi. */
export function shortName(name: string): string {
  const parts = name.trim().split(/\s+/)
  return parts.length < 2 ? name.trim() : `${parts[0][0]}. ${parts.slice(1).join(' ')}`
}

/**
 * Maç yorumunun altındaki özet: dönem başına en olası sonuç (takım adı veya beraberlik, yüzdesiyle) ve o sonuçla uyumlu
 * skor. outcome: 'home' | 'draw' | 'away'; skor yoksa null.
 * Tek skorların en olasısı çoğu zaman sonuçla çelişir: ilk yarıda 0-0 tek başına en olası skordur (~%25-30) ama ev sahibinin
 * kazanma olasılığı 1-0, 2-0, 2-1... skorlarına dağılır ve toplamda daha yüksektir ("Bayern %57 · en olası 0-0"). Bu yüzden
 * en olası 3 skordan sonuçla uyumlu ilki gösterilir; en olası skorun kendisiyse scoreTop true ("en olası"), değilse false
 * ("muhtemel skor"). İlk 3'te uyumlu skor yoksa en olası skor gösterilir.
 */
export interface PeriodSummary {
  period: 'firstHalf' | 'fullTime'
  outcome: 'home' | 'draw' | 'away'
  percent: number
  score: string | null
  scoreTop: boolean
}

export function periodSummaries(f: ForecastResult): PeriodSummary[] {
  const o = f.outcomes
  const pick = (home: number, draw: number, away: number) =>
    home >= draw && home >= away ? { outcome: 'home' as const, percent: home }
      : away > draw ? { outcome: 'away' as const, percent: away }
        : { outcome: 'draw' as const, percent: draw }
  const fits = (s: { home: number; away: number }, outcome: 'home' | 'draw' | 'away') =>
    outcome === 'home' ? s.home > s.away : outcome === 'away' ? s.home < s.away : s.home === s.away
  const withScore = (p: { outcome: 'home' | 'draw' | 'away'; percent: number }, scores?: { home: number; away: number }[] | null) => {
    const top = scores?.[0]
    const match = scores?.find(s => fits(s, p.outcome)) ?? top
    return { ...p, score: match ? `${match.home}-${match.away}` : null, scoreTop: !!match && match === top }
  }
  const result: PeriodSummary[] = []
  if (o.firstHalfHome != null && o.firstHalfDraw != null && o.firstHalfAway != null)
    result.push({ period: 'firstHalf', ...withScore(pick(o.firstHalfHome, o.firstHalfDraw, o.firstHalfAway), o.likelyFirstHalfScores) })
  result.push({ period: 'fullTime', ...withScore(pick(o.home, o.draw, o.away), o.likelyScores) })
  return result
}

/**
 * Transfermarkt bağlantısı. API-Football numarası varsa backend yönlendirmesi (eşleşme varsa profil, yoksa arama); numara yoksa doğrudan Transfermarkt araması. İngilizce arayüzde transfermarkt.com, diğerlerinde .com.tr.
 */
export function transfermarktUrl(kind: 'player' | 'team', apiId: number | null | undefined, name: string, locale: string): string {
  const lang = locale.startsWith('en') ? 'en' : 'tr'
  if (apiId) return `/api/links/transfermarkt/${kind}/${apiId}?name=${encodeURIComponent(name)}&lang=${lang}`
  const host = lang === 'en' ? 'www.transfermarkt.com' : 'www.transfermarkt.com.tr'
  return `https://${host}/schnellsuche/ergebnis/schnellsuche?query=${encodeURIComponent(name)}`
}

/** Takım logosu (API-Football görsel adresi); takım id'si yoksa null, ekranda baş harfler gösterilir. */
export const teamLogo = (teamId?: number | null): string | null =>
  teamId ? `https://media.api-sports.io/football/teams/${teamId}.png` : null

/** Lig sırası rozeti: Türkçe "16.", İngilizce "16th" / "1st" / "2nd" / "3rd". */
export function rankLabel(n: number, locale: string): string {
  if (!locale.startsWith('en')) return `${n}.`
  const tens = n % 100
  const suffix = tens >= 11 && tens <= 13 ? 'th' : ({ 1: 'st', 2: 'nd', 3: 'rd' } as Record<number, string>)[n % 10] ?? 'th'
  return `${n}${suffix}`
}

/** Başlama gününün etiketi: bugün / yarın anahtarı ya da kısa tarih (ör. "3 Ara"). */
export function kickoffDay(iso: string, now: number, locale: string): { key: 'fixture.today' | 'fixture.tomorrow' } | { text: string } {
  const day = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime()
  const kickoff = new Date(iso)
  const diff = Math.round((day(kickoff) - day(new Date(now))) / 86_400_000)
  if (diff === 0) return { key: 'fixture.today' }
  if (diff === 1) return { key: 'fixture.tomorrow' }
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

export function updatedBeforeMatch(f: ForecastResult): boolean {
  const kickoff = Date.parse(f.match.kickoff)
  const generated = Date.parse(f.generatedAt)
  return generated < kickoff && kickoff - generated <= PRE_MATCH_UPDATED_MINUTES * 60_000
}
/*
 * Öne çıkan tahmin kartındaki gerekçe maddeleri: tahminin dayandığı en belirgin 3 bilgi. Saf veri; metne çeviri bileşende
 * (i18n). Sıra: favori (1X2 olasılığı) → son 5 maç formu → eksik oyuncular → kadro değeri → lig sırası; verisi olmayan
 * madde atlanır, ilk MAX_REASONS gösterilir. Başlık favoriyi adıyla söyler ("Juventus neden favori ?"; reasonsFavorite).
 * Eksiklerde yalnızca kesin oynamayacaklar sayılır (şüpheliler değil) ve takım başına ilk MAX_ABSENT_NAMES adı verilir.
 */
export const MAX_REASONS = 3
export const MAX_ABSENT_NAMES = 3

export interface FormTally { team: string; w: number; d: number; l: number }

export type ForecastReason =
  | { kind: 'favorite'; side: 'home' | 'draw' | 'away'; team: string | null; pct: number }
  | { kind: 'form'; home: FormTally; away: FormTally }
  | { kind: 'absences'; home: AbsentSide; away: AbsentSide }
  | { kind: 'squadValue'; home: { team: string; eur: number }; away: { team: string; eur: number } }
  | { kind: 'position'; home: { team: string; position: number }; away: { team: string; position: number } }

// Bir takımın kesin eksikleri: sayı ve ilk MAX_ABSENT_NAMES oyuncunun adı (kalanlar "+N" olarak gösterilir).
export interface AbsentSide { team: string; count: number; names: string[] }

// 1X2'de en yüksek olasılıklı taraf; team null ise beraberlik. Gerekçe başlığı ve ilk madde bunu kullanır.
export function reasonsFavorite(f: ForecastResult): { side: 'home' | 'draw' | 'away'; team: string | null; pct: number } {
  const { match, outcomes } = f
  const sides = [
    { side: 'home' as const, pct: outcomes.home, team: match.homeTeam },
    { side: 'draw' as const, pct: outcomes.draw, team: null },
    { side: 'away' as const, pct: outcomes.away, team: match.awayTeam }
  ]
  return sides.reduce((a, b) => (b.pct > a.pct ? b : a))
}

// "Hapoel Beer Sheva 3 (A, B, C)" / "Juventus 8 (A, B, C +5)" / "X yok" için ad listesi; ayraç ve "+N" dilden bağımsız.
export const absentNamesText = (side: AbsentSide) =>
  side.names.join(', ') + (side.count > side.names.length ? ` +${side.count - side.names.length}` : '')

const tally = (c: TeamContext): FormTally => ({
  team: c.team,
  w: c.form.filter(r => r === 'W').length,
  d: c.form.filter(r => r === 'D').length,
  l: c.form.filter(r => r === 'L').length
})

export function forecastReasons(f: ForecastResult): ForecastReason[] {
  const { match } = f
  const reasons: ForecastReason[] = []

  const top = reasonsFavorite(f)
  if (top.pct > 0) reasons.push({ kind: 'favorite', side: top.side, team: top.team, pct: Math.round(top.pct) })

  const contexts = teamContexts(f.absences, match)
  const home = contexts.find(c => c.home)
  const away = contexts.find(c => !c.home)
  if (home && away && home.form.length >= 3 && away.form.length >= 3)
    reasons.push({ kind: 'form', home: tally(home), away: tally(away) })

  const out = (f.absences?.players ?? []).filter(p => p.status !== 'Doubtful')
  const side = (team: string): AbsentSide => {
    const names = out.filter(p => p.team === team).map(p => p.player)
    return { team, count: names.length, names: names.slice(0, MAX_ABSENT_NAMES) }
  }
  const homeOut = side(match.homeTeam)
  const awayOut = side(match.awayTeam)
  if (homeOut.count + awayOut.count > 0)
    reasons.push({ kind: 'absences', home: homeOut, away: awayOut })

  if (home?.squadValue != null && away?.squadValue != null)
    reasons.push({ kind: 'squadValue', home: { team: home.team, eur: home.squadValue }, away: { team: away.team, eur: away.squadValue } })

  if (home?.position != null && away?.position != null)
    reasons.push({ kind: 'position', home: { team: home.team, position: home.position }, away: { team: away.team, position: away.position } })

  return reasons.slice(0, MAX_REASONS)
}

// Gerekçe maddelerinin simgeleri: 24×24 SVG yolu (çizgi ile çizilir, renk CSS'ten). Her iki uygulamada aynı.
export const REASON_ICONS: Record<ForecastReason['kind'], string> = {
  favorite: 'm12 3.2 2.7 5.5 6 .9-4.35 4.25 1.03 6L12 17l-5.38 2.85 1.03-6L3.3 9.6l6-.9z',
  form: 'M3 17l6-6 4 4 7-7M14 8h6v6',
  absences: 'M9.5 4h5v5.5H20v5h-5.5V20h-5v-5.5H4v-5h5.5z',
  squadValue: 'M17.5 6.6a6.5 6.5 0 1 0 0 10.8M4 10h9.5M4 14h9.5',
  position: 'M4 20h16M7 20v-6M12 20V8M17 20v-9',
}

// Paylaşım metnindeki muhtemel maç sonu skoru: ekrandaki "Maç sonucu … · en olası 2-1" ile aynı (sonuçla uyumlu skor).
export const shareScore = (f: ForecastResult): string | null =>
  periodSummaries(f).find(p => p.period === 'fullTime')?.score ?? null

/*
 * Analiz sürerken gösterilen adımlar (iskelet görünüm). Gerçek ilerleme değil, tipik sürelere göre: backend tek istekte
 * döner; adım, isteğin başlamasından geçen süreye göre seçilir. Son adımda kalır.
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