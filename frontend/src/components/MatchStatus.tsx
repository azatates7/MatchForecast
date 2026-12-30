import type { MatchEvent, MatchStatistics, MatchSummary, MatchWeather } from '../types'
import { t } from '../i18n/i18n'
import type { MessageKey } from '../i18n/messages'

// API-Football "fixture.status.short" kodları. Backend'deki MatchStatus sınıfıyla aynı gruplar.
const LIVE = new Set(['1H', 'HT', '2H', 'ET', 'BT', 'P', 'SUSP', 'INT', 'LIVE'])

// Saatin işlediği durumlar ve o bölümün normal süre sınırı (sonrası "+" ile gösterilir)
const RUNNING: Record<string, number> = { '1H': 45, '2H': 90, 'ET': 120, 'LIVE': 90 }

// Saatin durduğu durumlar için sabit etiketler (sözlük anahtarı; metin seçili dilde)
const PAUSED: Record<string, MessageKey> = {
  HT: 'status.HT',
  BT: 'status.BT',
  P: 'status.P',
  SUSP: 'status.SUSP',
  INT: 'status.INT',
}

export const isLive = (m: MatchSummary) => LIVE.has(m.status)

// Canlı maçın skoru [ev, deplasman]; maç canlı değilse veya skor yoksa null. Liste her yenilendiğinde güncellenir.
export const liveScore = (m: MatchSummary): [number, number] | null =>
  isLive(m) && m.homeGoals != null && m.awayGoals != null ? [m.homeGoals, m.awayGoals] : null

/**
 * Canlı maçın dakika etiketi, ör. "37'", "45+2'", "İY" / "HT".
 * API verisi en fazla birkaç dakikada bir tazelendiği için, son çekimden bu yana geçen süre dakikaya eklenir; böylece yenilemeler arasında da dakika ilerler.
 */
export function minuteLabel(m: MatchSummary, fetchedAt: number, now: number): string {
  if (PAUSED[m.status])
    return t(PAUSED[m.status])

  const limit = RUNNING[m.status]
  if (limit === undefined || m.elapsed == null)
    return t('status.live')

  const sinceFetch = Math.max(0, Math.floor((now - fetchedAt) / 60000))
  const total = m.elapsed + (m.elapsedExtra ?? 0) + sinceFetch

  return total > limit ? `${limit}+${total - limit}'` : `${total}'`
}

// Bitmiş maç durumları (backend MatchStatus.Finished ile aynı); olaylar bitmiş maçta da gösterilir.
const FINISHED = new Set(['FT', 'AET', 'PEN'])
export const isFinished = (m: Pick<MatchSummary, 'status'>) => FINISHED.has(m.status)

// Oynanması bitmiş ya da oynanmayacak maç (backend MatchStatus.IsFinished ile aynı küme: hükmen, iptal, yarıda kalan, ertelenen dahil). Bu maçlar için yeni analiz yapılmaz; "Yeniden analiz et" gösterilmez.
const OVER = new Set([...FINISHED, 'AWD', 'WO', 'CANC', 'ABD', 'PST'])
export const isOver = (m: MatchSummary) => OVER.has(m.status)

/*
 * Analizin kapalı olduğu maç (backend ForecastService.ClosedReason ile aynı kurallar): analiz istenmez, Gemini / arama çalışmaz; ekranda maç olayları ve bir not görünür, kayıtlı analiz düğmeyle açılır (savedIsPublic).
 * - finished: bitti ya da başlama saatinden 3 saat sonra hâlâ "NS" (canlı takibi yok)
 * - cancelled: ertelendi / iptal / yarıda kaldı
 * - suspended: kesildi / askıya alındı (INT / SUSP); maç yeniden başlarsa kurallar yeniden uygulanır
 * - late: ikinci yarıda 60. dakika geçti (uzatma, devre arası, penaltılar dahil); dakika yoksa başlamadan bu yana geçen süreden 15 dk devre arası düşülerek
 */
export type AnalysisClosed = 'finished' | 'cancelled' | 'late' | 'suspended'

export function analysisClosed(m: MatchSummary, nowMs: number): AnalysisClosed | null {
  if (['PST', 'CANC', 'ABD'].includes(m.status))
    return 'cancelled'

  if (['INT', 'SUSP'].includes(m.status))
    return 'suspended'

  if (isOver(m))
    return 'finished'

  const sinceKickoff = (nowMs - Date.parse(m.kickoff)) / 60_000
  if (m.status === 'NS' && sinceKickoff > 180)
    return 'finished'

  if (['ET', 'BT', 'P'].includes(m.status))
    return 'late'

  if (m.status === '2H' && (m.elapsed ?? Math.floor(sinceKickoff) - 15) > 60)
    return 'late'

  return null
}

// Kayıtlı (maç öncesi) analiz herkese açık mı: maç bitti ya da 60. dakika geçti (backend ForecastService.IsSavedPublic).
export const savedIsPublic = (closed: AnalysisClosed | null) => closed === 'finished' || closed === 'late'

// Bitmiş maçın skoru [ev, deplasman]; skor yoksa null. Başlıkta saat yerine gösterilir (altında "MS" ve İY skoru).
export const finalScore = (m: MatchSummary): [number, number] | null =>
  isFinished(m) && m.homeGoals != null && m.awayGoals != null ? [m.homeGoals, m.awayGoals] : null

// Bitmiş maçın durum etiketi: normal süre "MS" / "FT", uzatma "UZ" / "AET", penaltılar "PEN".
export const finishedLabel = (m: MatchSummary): string => t(`status.${m.status}` as MessageKey)

// İlk yarı bittiyse (devre arası hariç: o an skor zaten ilk yarı skoru) ilk yarı skoru "3-1"; yoksa null.
const AFTER_HALFTIME = new Set(['2H', 'ET', 'BT', 'P', 'FT', 'AET', 'PEN'])
export const halftimeScore = (m: MatchSummary): string | null =>
  AFTER_HALFTIME.has(m.status) && m.halftimeHome != null && m.halftimeAway != null ? `${m.halftimeHome}-${m.halftimeAway}` : null

/** Olay dakikası: "22'", "45+2'". */
export const eventMinute = (minute: number, extra: number | null) => (extra ? `${minute}+${extra}'` : `${minute}'`)

/**
 * Kart gerekçesi / VAR kararı (API İngilizce verir) için sözlük anahtarı; tanınmayan metin olduğu gibi gösterilir (null).
 */
export function eventDetailKey(detail: string | null): MessageKey | null {
  const d = detail?.toLowerCase() ?? ''
  if (!d)
    return null

  if (d.includes('goal cancelled') || d.includes('goal disallowed'))
    return d.includes('offside') ? 'events.detail.goalCancelledOffside' : 'events.detail.goalCancelled'

  if (d.includes('goal confirmed'))
    return 'events.detail.goalConfirmed'

  if (d.includes('penalty confirmed'))
    return 'events.detail.penaltyConfirmed'

  if (d.includes('penalty cancelled'))
    return 'events.detail.penaltyCancelled'

  if (d.includes('card upgrade') || d.includes('red card'))
    return 'events.detail.cardUpgrade'

  if (d.includes('foul') || ['holding', 'tripping', 'pushing', 'tackle', 'roughing'].some(w => d.includes(w)))
    return 'events.detail.foul'

  if (d.includes('argument') || d.includes('dissent'))
    return 'events.detail.argument'

  if (d.includes('time wasting') || d.includes('delay'))
    return 'events.detail.timeWasting'

  if (d.includes('handball'))
    return 'events.detail.handball'

  if (d.includes('unsportsmanlike'))
    return 'events.detail.unsportsmanlike'

  if (d.includes('simulation') || d.includes('diving'))
    return 'events.detail.simulation'

  if (d.includes('violent'))
    return 'events.detail.violent'

  if (d.includes('persistent'))
    return 'events.detail.persistent'

  return null
}

/*
 * Zaman çizelgesi satırı: ya ayraç (Başlama / İY / MS) ya da olay. Olayda metinler hazırdır: main = golü atan / kartı gören / değişiklikte giren / VAR kararı; sub = asist, gerekçe, çıkan oyuncu vb.
 * mainPlayer / subPlayer: metin bir oyuncu adıysa adı ve API-Football numarası (Transfermarkt bağlantısı için); değilse null.
 */
export type TimelineIcon = 'goal' | 'missedPenalty' | 'yellow' | 'red' | 'secondYellow' | 'sub' | 'var'

export type TimelinePlayer = { name: string; id: number | null }

export type TimelineRow =
  | { kind: 'divider'; key: string; label: string }
  | { kind: 'event'; key: string; side: 'home' | 'away'; minute: string; icon: TimelineIcon; goal: boolean;
      score: string | null; main: string; sub: string | null; mainPlayer: TimelinePlayer | null; subPlayer: TimelinePlayer | null }

// Bölüm ayraçları: en üstte Başlama; ilk yarı bittiyse ikinci yarı olaylarından önce İY; maç bittiyse en altta MS.
const PAST_FIRST_HALF = new Set(['HT', '2H', 'ET', 'BT', 'P', 'FT', 'AET', 'PEN'])

export function timelineRows(m: MatchSummary, events: MatchEvent[]): TimelineRow[] {
  const rows: TimelineRow[] = [{ kind: 'divider', key: 'kickoff', label: t('events.kickoff') }]
  const showHalftime = PAST_FIRST_HALF.has(m.status)
  let halftimeAdded = false
  const halftime = () => {
    if (showHalftime && !halftimeAdded)
      rows.push({ kind: 'divider', key: 'ht', label: t('events.halftime') })

    halftimeAdded = true
  }
  events.forEach((e, i) => {
    if (e.minute > 45)
      halftime()

    rows.push(eventRow(e, i))
  })
  if (showHalftime && !halftimeAdded && m.status === 'HT')
    halftime()

  if (FINISHED.has(m.status)) {
    halftime()
    rows.push({ kind: 'divider', key: 'ft', label: t('events.fulltime') })
  }

  return rows
}

function eventRow(e: MatchEvent, i: number): TimelineRow {
  const detail = e.detail ? (eventDetailKey(e.detail) ? t(eventDetailKey(e.detail)!) : e.detail) : null
  const player = e.player ? { name: e.player, id: e.playerId } : null
  const related = e.related ? { name: e.related, id: e.relatedId } : null
  const base = {
    kind: 'event' as const, key: `${i}-${e.minute}-${e.type}`, side: e.side, minute: eventMinute(e.minute, e.extra), score: null,
    mainPlayer: player, subPlayer: null
  }
  const name = e.player ?? '?'
  switch (e.type) {
    case 'Goal':
    case 'PenaltyGoal':
    case 'OwnGoal':
      return {
        ...base, icon: 'goal', goal: true, main: name,
        score: e.score ? `(${e.score.replace('-', ' - ')})` : null,
        sub: e.type === 'PenaltyGoal' ? t('events.penaltyGoal') : e.type === 'OwnGoal' ? t('events.ownGoal') : e.related,
        subPlayer: e.type === 'Goal' ? related : null
      }
    case 'MissedPenalty':
      return { ...base, icon: 'missedPenalty', goal: false, main: name, sub: t('events.missedPenalty') }
    case 'YellowCard':
      return { ...base, icon: 'yellow', goal: false, main: name, sub: detail }
    case 'RedCard':
      return { ...base, icon: 'red', goal: false, main: name, sub: detail ?? t('events.red') }
    case 'SecondYellow':
      return { ...base, icon: 'secondYellow', goal: false, main: name, sub: [t('events.secondYellow'), detail].filter(Boolean).join(' · ') }
    case 'Substitution':
      return { ...base, icon: 'sub', goal: false, main: name, sub: e.related, subPlayer: related }
    default:
      return { ...base, icon: 'var', goal: false, main: detail ?? t('events.var'), sub: e.player, mainPlayer: null, subPlayer: player }
  }
}

// Türkiye Süper Lig (API-Football'daki ülke ve lig adı; backend GuestAccess ile aynı).
const SUPER_LIG_KEY = 'Turkey / Süper Lig'

/**
 * Maçları "Ülke / Lig" başlığına göre gruplar. Gruplar ve içleri API sırasını (başlama saati) korur; listede Türkiye Süper Lig maçı varsa (filtre ne olursa olsun) o grup en üstte gösterilir.
 */
/*
 * Maç istatistikleri tablosunun satırları (kadroların altında, yalnızca Admin). İki takımda da değeri olmayan satır atlanır. homePct / awayPct: çubuk doluluğu (takımın toplamdaki payı, %); ikisi de 0 ise ikisi de boş. Yüzde ve xG biçimi burada verilir.
 */
export type StatRow = { key: MessageKey; home: string; away: string; homePct: number; awayPct: number }

export function statisticsRows(s: MatchStatistics): StatRow[] {
  const rows: [MessageKey, number | null, number | null, (n: number) => string][] = [
    ['liveStats.possession', s.home.possession, s.away.possession, n => `${n}%`],
    ['liveStats.shots', s.home.shots, s.away.shots, String],
    ['liveStats.shotsOnTarget', s.home.shotsOnTarget, s.away.shotsOnTarget, String],
    ['liveStats.xg', s.home.expectedGoals, s.away.expectedGoals, n => n.toFixed(2)],
    ['liveStats.corners', s.home.corners, s.away.corners, String],
    ['liveStats.fouls', s.home.fouls, s.away.fouls, String],
    ['liveStats.yellow', s.home.yellowCards, s.away.yellowCards, String],
    ['liveStats.red', s.home.redCards, s.away.redCards, String],
  ]

  return rows
    .filter(([, h, a]) => h !== null || a !== null)
    .map(([key, h, a, fmt]) => {
      const home = h ?? 0
      const away = a ?? 0
      const total = home + away
      const homePct = total > 0 ? Math.round((home / total) * 100) : 0

      return { key, home: fmt(home), away: fmt(away), homePct, awayPct: total > 0 ? 100 - homePct : 0 }
    })
}

export function groupByLeague(matches: MatchSummary[]): [string, MatchSummary[]][] {
  const groups = new Map<string, MatchSummary[]>()
  for (const m of matches) {
    const key = `${m.country} / ${m.league}`
    groups.set(key, [...(groups.get(key) ?? []), m])
  }

  return [...groups].sort(([a], [b]) => Number(b === SUPER_LIG_KEY) - Number(a === SUPER_LIG_KEY))
}

// WMO hava kodu => kısa metin ve simge (Open-Meteo weather_code).
export function weatherInfo(code: number): { key: MessageKey; icon: string } {
  if (code === 0 || code === 1)
    return { key: 'weather.clear', icon: '☀️' }

  if (code === 2 || code === 3)
    return { key: 'weather.cloudy', icon: '☁️' }

  if (code === 45 || code === 48)
    return { key: 'weather.fog', icon: '🌫️' }

  if (code >= 51 && code <= 57)
    return { key: 'weather.drizzle', icon: '🌦️' }

  if ((code >= 71 && code <= 77) || code === 85 || code === 86)
    return { key: 'weather.snowy', icon: '❄️' }

  if (code >= 95)
    return { key: 'weather.thunder', icon: '⛈️' }

  return { key: 'weather.rainy', icon: '🌧️' }
}

// Zorlu koşulların okunur listesi, ör. "yoğun yağmur, sert rüzgâr".
export const severeConditions = (w: MatchWeather): string =>
  w.conditions.map(c => t((c === 'wind' ? 'weather.wind.strong' : `weather.${c}`) as MessageKey)).join(', ')