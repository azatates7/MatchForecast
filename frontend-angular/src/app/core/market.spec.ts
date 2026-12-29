import { marketGroups, widestGap } from './market';
import type { ForecastResult, MarketOdds } from './types';

const price = (probability: number, averageOdd: number) => ({ probability, averageOdd });
const odds: MarketOdds = {
  bookmakers: 11, home: price(0.43, 2.18), draw: price(0.27, 3.45), away: price(0.3, 3.2), over25: price(0.55, 1.72), under25: price(0.45, 2.08),
  bttsYes: null, bttsNo: null, firstHalfHome: null, firstHalfDraw: null, firstHalfAway: null, updatedAt: null,
};
const forecast = (extra: object = {}) => ({
  outcomes: { home: 46, draw: 26, away: 28, bttsYes: 60, firstHalfHome: null, firstHalfDraw: null, firstHalfAway: null },
  stats: [{ metric: 'TotalGoals', lines: [{ line: 2.5, over: 67, under: 33 }] }],
  market: {
    bookmakers: 9, marketWeightPercent: 50, lines: [{ key: 'over25', model: 70, market: 58, blended: 64, averageOdd: 1.65 }],
    movement: [{ key: 'home', from: 2.3, to: 2.18, fromAt: '2026-12-29T10:00:00Z' }],
  },
  ...extra,
}) as unknown as ForecastResult;

describe('marketGroups', () => {
  it('puts the average odds next to our own probabilities and hides markets without odds', () => {
    const groups = marketGroups(forecast(), odds);

    expect(groups.map(g => g.key)).toEqual(['market.result', 'market.goals']);
    expect(groups[0].options[0]).toEqual({ label: '1', odd: 2.18, market: 43, ours: 46, move: null });
    expect(groups[1].options.map(x => [x.odd, x.market, x.ours])).toEqual([[1.72, 55, 67], [2.08, 45, 33]]);
  });

  it('falls back to the averages saved with the forecast', () => {
    expect(marketGroups(forecast(), null)[0].options.map(x => [x.odd, x.market, x.ours])).toEqual([[1.65, 58, 67], [null, 42, 33]]);
    expect(marketGroups(forecast({ market: null }), null)).toEqual([]);
  });

  it('shows the odds movement only after the official line-ups', () => {
    expect(marketGroups(forecast({ lineups: [{ kind: 'Official' }] }), odds)[0].options[0].move?.from).toBe(2.3);
  });
});

describe('widestGap', () => {
  it('reports the option that differs most, only from 10 points', () => {
    expect(widestGap(marketGroups(forecast(), odds))).toMatchObject({ diff: 12, option: { label: 'market.over' } });
    expect(widestGap(marketGroups(forecast({ stats: [] }), odds))).toBeNull();
  });
});
