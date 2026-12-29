import type { ForecastResult, MarketComparison, MarketKey, MarketOdds, MarketPrice, OddsMove, Prediction } from './types'

/*
 * Piyasa karşılaştırması (oran harmanlama) yardımcıları. Saf mantık; React ve Angular aynı dosyayı kullanır (frontend/src/Market.ts = frontend-angular/src/app/core/market.ts).
 * API alanı misafir dışında herkese gönderir (misafire yalnızca forecast.market yetkisiyle); alan yoksa bölüm hiç çıkmaz.
 */
/** Tahminimiz ile piyasa arasında bu kadar puan (veya fazlası) fark varsa seçenek "ayrışıyor" olarak işaretlenir. */
export const MARKET_DIVERGENCE = 10

/** Tahmin ile piyasa arasındaki fark bu kadar puandan azsa "Piyasayla uyumlu" yazılır. */
export const MARKET_AGREEMENT = 5

/*
 * Tahminin piyasa karşılığı (tahmin listesinde olasılığın altındaki satır). Piyasa verisi olan pazarlar: Maç Sonucu, 2,5 Alt/Üst, Karşılıklı Gol, İlk Yarı Sonucu; Çifte Şans iki seçeneğin toplamıdır. Oran yalnızca piyasanın doğrudan verdiği seçenekte yazılır (Alt / KG Yok / Çifte Şans tümleyen ya da toplam olduğu için orana sahip değil). Karşılığı yoksa null.
 * diff: tahmin olasılığı - piyasa olasılığı (puan).
 */
export function pickMarket(p: Prediction, m: MarketComparison | null | undefined): { market: number; odd: number | null; diff: number } | null {
  if (!m)
    return null

  const line = (key: MarketKey) => m.lines.find(l => l.key === key)
  const direct = (key: MarketKey) => { const l = line(key); return l ? { market: l.market, odd: l.averageOdd } : null }
  const inverse = (key: MarketKey) => { const l = line(key); return l ? { market: 100 - l.market, odd: null } : null }
  const sum = (a: MarketKey, b: MarketKey) => { const x = line(a), y = line(b); return x && y ? { market: x.market + y.market, odd: null } : null }
  const side: Record<string, MarketKey> = { Home: 'home', Draw: 'draw', Away: 'away' }
  const half: Record<string, MarketKey> = { Home: 'fhHome', Draw: 'fhDraw', Away: 'fhAway' }
  let r: { market: number; odd: number | null } | null = null
  switch (p.market) {
    case 'Match Winner': r = side[p.selection] ? direct(side[p.selection]) : null; break
    case 'First Half Winner': r = half[p.selection] ? direct(half[p.selection]) : null; break
    case 'Goals Over/Under': r = p.selection === 'Over 2.5' ? direct('over25') : p.selection === 'Under 2.5' ? inverse('over25') : null; break
    case 'Both Teams Score': r = p.selection === 'Yes' ? direct('bttsYes') : p.selection === 'No' ? inverse('bttsYes') : null; break
    case 'Double Chance': {
      const [a, b] = p.selection.split('/').map(x => side[x])
      r = a && b ? sum(a, b) : null
      break
    }
  }

  return r ? { ...r, market: Math.round(r.market), diff: Math.round(p.confidence - r.market) } : null
}

export interface MarketOption {
  /** 1 / X / 2 ya da çeviri anahtarı */
  label: '1' | 'X' | '2' | 'market.over' | 'market.under' | 'market.yes' | 'market.no'
  odd: number | null
  /** Piyasa olasılığı (%), marjı çıkarılmış */
  market: number | null
  /** Tahminimiz (%); Olasılıklar ve istatistik tablosundaki değerin aynısı */
  ours: number | null
  move: OddsMove | null
}

export interface MarketGroup {
  key: 'market.result' | 'market.firstHalf' | 'market.goals' | 'market.btts'
  options: MarketOption[]
}

/*
 * Piyasa oranları kartı. Oranlar güncel uçtan (odds) gelir; orada yoksa (ör. bitmiş maç) tahminle saklanan ortalamalar (f.market) kullanılır.
 * Hiç oranı olmayan pazar çıkmaz. Oran hareketi yalnızca resmi 11 açıklandıktan sonra gösterilir.
 */
export function marketGroups(f: ForecastResult, odds: MarketOdds | null | undefined): MarketGroup[] {
  const o = f.outcomes
  const over = f.stats.find(s => s.metric === 'TotalGoals')?.lines.find(l => l.line === 2.5)
  const moves = (f.lineups ?? []).some(l => l.kind === 'Official') ? f.market?.movement ?? [] : []
  const option = (label: MarketOption['label'], price: MarketPrice | null | undefined, key: MarketKey, ours: number | null | undefined, inverse = false): MarketOption => {
    const saved = odds ? undefined : f.market?.lines.find(l => l.key === key)

    return {
      label,
      odd: price?.averageOdd ?? (inverse ? null : saved?.averageOdd ?? null),
      market: price ? Math.round(price.probability * 100) : saved ? (inverse ? 100 - saved.market : saved.market) : null,
      ours: ours ?? null,
      move: inverse ? null : moves.find(m => m.key === key) ?? null
    }
  }
  const groups: MarketGroup[] = [
    { key: 'market.result', options: [option('1', odds?.home, 'home', o.home), option('X', odds?.draw, 'draw', o.draw), option('2', odds?.away, 'away', o.away)] },
    {
      key: 'market.firstHalf',
      options: [option('1', odds?.firstHalfHome, 'fhHome', o.firstHalfHome), option('X', odds?.firstHalfDraw, 'fhDraw', o.firstHalfDraw), option('2', odds?.firstHalfAway, 'fhAway', o.firstHalfAway)]
    },
    { key: 'market.goals', options: [option('market.over', odds?.over25, 'over25', over?.over), option('market.under', odds?.under25, 'over25', over?.under, true)] },
    { key: 'market.btts', options: [option('market.yes', odds?.bttsYes, 'bttsYes', o.bttsYes), option('market.no', odds?.bttsNo, 'bttsYes', 100 - o.bttsYes, true)] }
  ]

  return groups.filter(g => g.options.some(x => x.market !== null))
}

/** Tahminimiz - piyasa (puan); biri yoksa 0. */
export const marketGap = (x: MarketOption) => x.ours === null || x.market === null ? 0 : x.ours - x.market

export const isDivergent = (x: MarketOption) => Math.abs(marketGap(x)) >= MARKET_DIVERGENCE

/** Piyasadan en çok ayrıştığımız seçenek; fark MARKET_DIVERGENCE puandan azsa null. */
export function widestGap(groups: MarketGroup[]): { group: MarketGroup; option: MarketOption; diff: number } | null {
  const all = groups.flatMap(group => group.options.map(option => ({ group, option, diff: marketGap(option) }))).filter(x => isDivergent(x.option))

  return all.sort((a, b) => Math.abs(b.diff) - Math.abs(a.diff) || b.diff - a.diff)[0] ?? null
}
