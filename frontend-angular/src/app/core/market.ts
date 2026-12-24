import type { Bet365Odds, MarketComparison, MarketKey, MarketLine, Prediction } from './types'

/*
 * Piyasa karşılaştırması (oran harmanlama) yardımcıları. Saf mantık; React ve Angular aynı dosyayı kullanır (frontend/src/Market.ts = frontend-angular/src/app/core/market.ts).
 * API alanı misafir dışında herkese gönderir (misafire yalnızca forecast.market yetkisiyle); alan yoksa bölüm hiç çıkmaz.
 */
export const MARKET_LABEL: Record<MarketKey, `market.${MarketKey}`> = {
  home: 'market.home',
  draw: 'market.draw',
  away: 'market.away',
  over25: 'market.over25',
  bttsYes: 'market.bttsYes',
  fhHome: 'market.fhHome',
  fhDraw: 'market.fhDraw',
  fhAway: 'market.fhAway'
}

/** Model ile piyasa arasında bu kadar puan (veya fazlası) fark varsa satır "ayrışıyor" olarak işaretlenir */
export const MARKET_DIVERGENCE = 10

export const isDivergent = (line: MarketLine) => Math.abs(line.model - line.market) >= MARKET_DIVERGENCE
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
/** Bet365 kartının pazarları; hiç oranı olmayan pazar çıkmaz. Seçenek etiketi 1 / X / 2 ya da çeviri anahtarı. */
export function bet365Markets(o: Bet365Odds) {
  const markets = [
    { key: 'bet365.result', options: [{ label: '1', odd: o.home }, { label: 'X', odd: o.draw }, { label: '2', odd: o.away }] },
    { key: 'bet365.firstHalf', options: [{ label: '1', odd: o.firstHalfHome }, { label: 'X', odd: o.firstHalfDraw }, { label: '2', odd: o.firstHalfAway }] },
    { key: 'bet365.goals', options: [{ label: 'bet365.over', odd: o.over25 }, { label: 'bet365.under', odd: o.under25 }] },
    { key: 'bet365.btts', options: [{ label: 'bet365.yes', odd: o.bttsYes }, { label: 'bet365.no', odd: o.bttsNo }] }
  ] as const

  return markets.filter(m => m.options.some(x => x.odd !== null))
}
