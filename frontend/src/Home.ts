import { teamLogo } from './Absences'
import { analysisClosed, isLive, liveScore } from './components/MatchStatus'
import type { AccuracySummary, FeaturedOutcome, MatchSummary } from './types'

/*
 * Ana sayfa sağ paneli (maç seçilmemişken): öne çıkan maç kartlarının seçimi ve isabet şeridi. Saf mantık; React ve
 * Angular aynı dosyayı kullanır (frontend/src/Home.ts = frontend-angular/src/app/core/home.ts, ilk 2 satır import).
 */
export const FEATURED_COUNT = 6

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
 * Tahmini hazır ve analizi açık (başlamamış ya da 60. dakikaya kadar canlı) popüler maçlar. Popüler takımlar listesindeki
 * (PopularTeams) bir takımın maçı her zaman önce seçilir (popular), sonra büyüklüğe göre (backend'in
 * verdiği importance; araştırmadaki küresel ilgi puanı, yoksa lig; eşitse erken başlayan), en fazla FEATURED_COUNT; seçilenler
 * başlama saatine göre gösterilir (sol üstten sağ alta artan, eşitse büyük maç önce). Biten / 60. dakikayı geçen maç kartta
 * gösterilmez (tıklanınca analiz açılmaz).
 */
export function featuredCards(matches: MatchSummary[], outcomes: FeaturedOutcome[], nowMs: number): FeaturedCard[] {
  const byId = new Map(outcomes.map(o => [o.fixtureId, o]))
  return matches
    .filter(m => byId.has(m.id) && analysisClosed(m, nowMs) === null)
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

// Kartta vurgulanan en olası sonuç; en yüksek olasılık birden fazla sonuçta eşitse vurgu yok (null).
export function favouriteOutcome(o: { home: number; draw: number; away: number }): 'home' | 'draw' | 'away' | null {
  const max = Math.max(o.home, o.draw, o.away)
  const tops = (['home', 'draw', 'away'] as const).filter(k => o[k] === max)
  return tops.length === 1 ? tops[0] : null
}

// Logo yoksa (eski kayıt) ya da yüklenemezse gösterilen baş harfler ("Real Madrid" → "RM").
export const teamInitials = (name: string): string =>
  name.split(/\s+/).filter(Boolean).map(w => w[0]).join('').slice(0, 2).toLocaleUpperCase('tr-TR')

// İsabet şeridindeki oran (tam sayı); örnek azsa (backend null döner) şerit gösterilmez.
export const accuracyRate = (s: AccuracySummary | null): number | null =>
  s?.pickHitRate == null ? null : Math.round(s.pickHitRate)