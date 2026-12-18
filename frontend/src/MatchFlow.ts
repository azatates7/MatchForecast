import type { MatchEvent, MatchSummary } from './types'
import { playerInitials, type LineupView, type LineupViewPlayer } from './Absences'
import { eventDetailKey, eventMinute } from './components/MatchStatus'
import type { MessageKey } from './i18n/messages'

/*
 * Maç akışı ve anlatım (React ve Angular ortak; ilk 3 satır içe aktarma yolları dışında aynı dosya).
 * Kaynak yalnızca API-Football maç olaylarıdır (gol, kart, oyuncu değişikliği, penaltı, VAR) ve resmi 11; pozisyon ayrıntısı (şut yeri, kurtarış, korner) API'de yoktur, bu yüzden anlatımda da yazılmaz.
 * - Zaman şeridi: olaylar dakikasına göre şeritte (ev sahibi üstte, deplasman altta); seçili olaya kadar olan değişiklikler ve kırmızı kartlar sahaya uygulanır.
 * - Anlatım: her olay için kalıp cümle (golün skora etkisi, kalan oyuncu sayısı gibi yalnızca olaylardan çıkan bilgiyle), en yeni önce; Başlama / İY / MS ayraçları.
 */

type Translate = (key: MessageKey, params?: Record<string, string | number>) => string

export type FlowIcon = 'goal' | 'missedPenalty' | 'yellow' | 'red' | 'secondYellow' | 'sub' | 'var'

/** Şeritteki olay işareti: pct şeridin başından yüzde konum (0–100); level üst üste binen işaretlerin sırası (0 şeride en yakın). */
export interface FlowMarker { index: number; side: 'home' | 'away'; icon: FlowIcon; pct: number; minute: string; level: number }

// Aynı taraftaki iki işaret arası bu yüzdeden yakınsa ikincisi bir kat dışarı yazılır.
const MARKER_GAP = 6

/** Cümle parçası: düz metin ya da oyuncu adı (Transfermarkt bağlantısı için numarasıyla). */
export type CommentaryPart = { text: string } | { player: string; id: number | null }

export type CommentaryItem =
  | { kind: 'divider'; key: string; text: string }
  | { kind: 'event'; key: string; index: number; side: 'home' | 'away'; minute: string; icon: FlowIcon; goal: boolean; important: boolean; score: string | null; parts: CommentaryPart[] }

/** Sahadaki oyuncu: seçili dakikada oyunda olan (değişiklik uygulanmış) ya da atılmış (sentOff). */
export interface FlowPlayer extends LineupViewPlayer { subbedIn: boolean; sentOff: boolean; hx: number; hy: number; vx: number; vy: number }

const FINISHED = new Set(['FT', 'AET', 'PEN'])
const PAST_FIRST_HALF = new Set(['HT', '2H', 'ET', 'BT', 'P', 'FT', 'AET', 'PEN'])

export function flowIcon(e: MatchEvent): FlowIcon {
  switch (e.type) {
    case 'Goal': case 'OwnGoal': case 'PenaltyGoal': return 'goal'
    case 'MissedPenalty': return 'missedPenalty'
    case 'YellowCard': return 'yellow'
    case 'RedCard': return 'red'
    case 'SecondYellow': return 'secondYellow'
    case 'Substitution': return 'sub'
    default: return 'var'
  }
}

// Uzatma dakikası şeritte yarım dakika sayılır: 45+4 ilk yarının sonuna, 90+6 maçın sonuna yakın durur.
const minuteValue = (e: MatchEvent) => e.minute + (e.extra ?? 0) * 0.5

/** Şeridin uzunluğu (dakika): en az 90; uzatmalara giden maçta 120, son olay daha geç ise ona göre. */
export function flowLength(m: MatchSummary, events: MatchEvent[]): number {
  const last = Math.max(0, ...events.map(minuteValue))
  const base = ['ET', 'BT', 'P', 'AET', 'PEN'].includes(m.status) || last > 95 ? 120 : 90

  return Math.max(base, Math.ceil(last) + 2)
}

export function flowMarkers(m: MatchSummary, events: MatchEvent[]): FlowMarker[] {
  const length = flowLength(m, events)
  const placed: FlowMarker[] = []
  events.forEach((e, index) => {
    const pct = Math.min(100, (minuteValue(e) / length) * 100)
    const near = placed.filter(x => x.side === e.side && Math.abs(x.pct - pct) < MARKER_GAP)
    let level = 0
    while (near.some(x => x.level === level))
      level++

    placed.push({ index, side: e.side, icon: flowIcon(e), pct, minute: eventMinute(e.minute, e.extra), level })
  })

  return placed
}

/** Olayın yarısı: 1 (45. dakika ve uzatması dahil) ya da 2. */
export const eventHalf = (e: MatchEvent): 1 | 2 => (e.minute <= 45 ? 1 : 2)

/** Olaydaki oyuncu sahadaki bu oyuncu mu (vurgulamak için). */
export const isEventPlayer = (p: FlowPlayer, e: MatchEvent | undefined, side: 'home' | 'away') =>
  !!e && e.side === side && same(p, e.playerId, e.player)

/** Devre arası çizgisinin şeritteki yüzde konumu. */
export const halftimePct = (m: MatchSummary, events: MatchEvent[]) => (45 / flowLength(m, events)) * 100

// Aynı oyuncu mu: numara varsa numarayla, yoksa adla.
const same = (p: { playerId: number | null; name: string }, id: number | null, name: string | null) =>
  (p.playerId != null && id != null) ? p.playerId === id : !!name && p.name === name

/*
 * Takımın seçili olaydan sonraki (upTo dahil) sahası: oyuncu değişikliğinde çıkan oyuncunun yerine giren yazılır (numarası / fotoğrafı yedeklerden), kırmızı kart gören sentOff işaretlenir.
 * Konumlar: dizilişin satırlarına göre (kaleci, savunma…); hx/hy yatay sahada (ev sahibi solda), vx/vy dikey sahada (ev sahibi altta), yüzde.
 * Dizilişi olmayan ya da 11'i eksik kadroda null.
 */
export function lineupAt(view: LineupView, side: 'home' | 'away', events: MatchEvent[], upTo: number): FlowPlayer[] | null {
  if (view.players.length !== 11)
    return null

  const rows = formationRows(view.formation)
  if (!rows)
    return null

  const players: FlowPlayer[] = []
  let start = 0
  rows.forEach((count, r) => {
    view.players.slice(start, start + count).forEach((p, i) => {
      // Yatay saha: kaleci 5, son hat 44 (ev sahibi); deplasman ayna görüntüsü. Satır içinde yukarıdan aşağı.
      const depth = rows.length === 1 ? 5 : 5 + (r * 39) / (rows.length - 1)
      const across = ((i + 0.5) / count) * 100
      const hx = side === 'home' ? depth : 100 - depth
      const hy = side === 'home' ? 100 - across : across
      players.push({ ...p, subbedIn: false, sentOff: false, hx, hy, vx: side === 'home' ? across : 100 - across, vy: side === 'home' ? 100 - depth : depth })
    })
    start += count
  })

  events.slice(0, upTo + 1).filter(e => e.side === side).forEach(e => {
    if (e.type === 'Substitution') {
      const at = players.findIndex(p => same(p, e.relatedId, e.related))
      if (at < 0 || !e.player)
        return

      const bench = view.substitutes.find(b => same(b, e.playerId, e.player))
      players[at] = {
        ...players[at],
        name: e.player,
        playerId: e.playerId,
        number: bench?.number ?? null,
        photo: bench?.photo ?? (e.playerId != null ? `https://media.api-sports.io/football/players/${e.playerId}.png` : null),
        initials: playerInitials(e.player),
        subbedIn: true
      }
    }
    else if (e.type === 'RedCard' || e.type === 'SecondYellow') {
      const p = players.find(x => same(x, e.playerId, e.player))
      if (p)
        p.sentOff = true
    }
  })

  return players
}

/** Yedek oyuncu ve seçili olaya kadar oyuna girip girmediği. */
export interface FlowBenchPlayer { name: string; number: number | null; playerId: number | null; entered: boolean }

/** Resmi kadronun yedekleri; seçili olaya (upTo dahil) kadar oyuna girenler işaretli. Yedek bilgisi yoksa boş liste. */
export function benchAt(view: LineupView, side: 'home' | 'away', events: MatchEvent[], upTo: number): FlowBenchPlayer[] {
  const subs = events.slice(0, upTo + 1).filter(e => e.side === side && e.type === 'Substitution')

  return view.substitutes.map(b => ({
    name: b.name, number: b.number, playerId: b.playerId, entered: subs.some(e => same(b, e.playerId, e.player))
  }))
}

// "4-2-3-1" → [1, 4, 2, 3, 1]; diziliş yoksa ya da 10 oyuncu etmiyorsa null.
function formationRows(formation: string | null): number[] | null {
  const parts = (formation ?? '').split('-').map(Number)
  if (parts.length < 2 || parts.some(n => !Number.isInteger(n) || n < 1) || parts.reduce((a, b) => a + b, 0) !== 10)
    return null

  return [1, ...parts]
}

/*
 * Anlatım: olaylardan kalıp cümleler, en yeni önce. Gol cümlesi skora etkisine göre seçilir (ilk gol, öne geçen, eşitleyen, farkı açan, farkı azaltan); kırmızı kartta takımın kalan oyuncu sayısı yazılır.
 * Ayraçlar: Başlama (en altta), ilk yarı bittiyse İY skoru, maç bittiyse MS skoru (en üstte).
 */
export function commentary(m: MatchSummary, events: MatchEvent[], t: Translate): CommentaryItem[] {
  const items: CommentaryItem[] = [{ kind: 'divider', key: 'kickoff', text: t('commentary.kickoff', { home: m.homeTeam, away: m.awayTeam }) }]
  const reds = { home: 0, away: 0 }
  // Aynı türde art arda gelen gollerde cümle değişsin diye ikinci kalıp sırayla kullanılır (farkı açan / azaltan).
  const used: Partial<Record<MessageKey, number>> = {}
  let score: [number, number] = [0, 0]
  let halftimeAdded = false
  const halftime = () => {
    if (!halftimeAdded && PAST_FIRST_HALF.has(m.status)) {
      const h = m.halftimeHome ?? score[0]
      const a = m.halftimeAway ?? score[1]
      items.push({ kind: 'divider', key: 'ht', text: t('commentary.halftime', { home: m.homeTeam, away: m.awayTeam, score: `${h}-${a}` }) })
    }
    halftimeAdded = true
  }

  events.forEach((e, index) => {
    if (e.minute > 45)
      halftime()

    const team = e.side === 'home' ? m.homeTeam : m.awayTeam
    const icon = flowIcon(e)
    let parts: CommentaryPart[]
    let important = true
    let goalScore: string | null = null
    switch (e.type) {
      case 'Goal':
      case 'PenaltyGoal':
      case 'OwnGoal': {
        const before = score
        const after = parseScore(e.score) ?? (e.side === 'home' ? [before[0] + 1, before[1]] : [before[0], before[1] + 1]) as [number, number]
        // Golden yararlanan takım skordaki değişimden (kendi kalesine golde olayın takımı karışabilir).
        const scorer: 'home' | 'away' = after[0] > before[0] ? 'home' : 'away'
        const scorerTeam = scorer === 'home' ? m.homeTeam : m.awayTeam
        const [mine, theirs] = scorer === 'home' ? after : [after[1], after[0]]
        const key: MessageKey = e.type === 'OwnGoal' ? 'commentary.ownGoal'
          : e.type === 'PenaltyGoal' ? 'commentary.penaltyGoal'
          : before[0] + before[1] === 0 ? 'commentary.goalFirst'
          : mine === theirs ? 'commentary.goalLevel'
          : before[0] === before[1] ? 'commentary.goalLead'
          : mine > theirs ? 'commentary.goalExtend'
          : 'commentary.goalReduce'
        goalScore = `${after[0]}-${after[1]}`
        const count = used[key] ?? 0
        used[key] = count + 1
        const variant: MessageKey = count % 2 === 1 && key === 'commentary.goalExtend' ? 'commentary.goalExtendAlt'
          : count % 2 === 1 && key === 'commentary.goalReduce' ? 'commentary.goalReduceAlt'
          : key
        parts = sentence(t(variant, { team: scorerTeam, score: goalScore }), e)
        if (e.type === 'Goal' && e.related)
          parts = [...parts, ...sentence(' ' + t('commentary.assist'), e)]

        score = after
        break
      }
      case 'MissedPenalty':
        parts = sentence(t('commentary.missedPenalty', { team }), e)
        break
      case 'YellowCard': {
        important = false
        const reason = e.detail ? (eventDetailKey(e.detail) ? t(eventDetailKey(e.detail)!) : null) : null
        parts = sentence(t(reason ? 'commentary.yellowReason' : 'commentary.yellow', { team, reason: reason ?? '' }), e)
        break
      }
      case 'RedCard':
      case 'SecondYellow':
        reds[e.side]++
        parts = sentence(t(e.type === 'RedCard' ? 'commentary.red' : 'commentary.secondYellow', { team, left: 11 - reds[e.side] }), e)
        break
      case 'Substitution':
        important = false
        parts = sentence(t(e.related ? 'commentary.sub' : 'commentary.subIn', { team }), e)
        break
      default: {
        const decision = e.detail ? (eventDetailKey(e.detail) ? t(eventDetailKey(e.detail)!) : e.detail) : t('events.var')
        parts = sentence(t(e.player ? 'commentary.varPlayer' : 'commentary.var', { team, decision }), e)
      }
    }

    items.push({
      kind: 'event', key: `${index}-${e.minute}-${e.type}`, index, side: e.side, minute: eventMinute(e.minute, e.extra), icon,
      goal: icon === 'goal', important, score: goalScore, parts
    })
  })

  if (m.status === 'HT')
    halftime()

  if (FINISHED.has(m.status)) {
    halftime()
    const h = m.homeGoals ?? score[0]
    const a = m.awayGoals ?? score[1]
    items.push({ kind: 'divider', key: 'ft', text: t('commentary.fulltime', { home: m.homeTeam, away: m.awayTeam, score: `${h}-${a}` }) })
  }

  return items.reverse()
}

// "2-1" → [2, 1]; okunamazsa null.
function parseScore(score: string | null): [number, number] | null {
  const [h, a] = (score ?? '').split('-').map(Number)

  return Number.isInteger(h) && Number.isInteger(a) ? [h, a] : null
}

// Kalıptaki {player} ve {related} oyuncu adı parçasına çevrilir (bağlantı için); ad yoksa soru işareti.
function sentence(text: string, e: MatchEvent): CommentaryPart[] {
  return text.split(/(\{player\}|\{related\})/).filter(s => s !== '').map(s =>
    s === '{player}' ? { player: e.player ?? '?', id: e.playerId }
      : s === '{related}' ? { player: e.related ?? '?', id: e.relatedId }
      : { text: s })
}

/** Anlatım filtresi: tümü, önemli anlar (gol, kırmızı kart, penaltı, VAR ve ayraçlar), yalnızca goller. */
export type CommentaryFilter = 'all' | 'important' | 'goals'

export function filterCommentary(items: CommentaryItem[], filter: CommentaryFilter): CommentaryItem[] {
  if (filter === 'all')
    return items

  return items.filter(i => i.kind === 'divider' || (filter === 'goals' ? i.goal : i.important))
}