import type { MarketKey, MarketLine } from './types'

/*
 * Piyasa karşılaştırması (oran harmanlama) yardımcıları. Saf mantık; React ve Angular aynı dosyayı kullanır (frontend/src/Market.ts = frontend-angular/src/app/core/market.ts).
 * Deneme aşamasında: API alanı yalnızca forecast.market yetkisi olanlara (Admin) gönderir, diğerlerinde bölüm hiç çıkmaz.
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