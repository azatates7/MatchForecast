import { costByPurpose } from './ai-usage';
import type { AiUsageDaily } from './types';

const row = (purpose: AiUsageDaily['purpose'], calls: number, failures: number, cost: number): AiUsageDaily => ({
  date: '2026-12-23', purpose, provider: 'Gemini', model: 'm', calls, failures, inputTokens: 100, outputTokens: 10, searchQueries: 0, estimatedCostUsd: cost, fixtures: 1,
});

describe('costByPurpose', () => {
  it('sums the days of each type, most expensive first', () => {
    const costs = costByPurpose([row('Ask', 3, 1, 0.01), row('Forecast', 10, 0, 0.06), row('Ask', 2, 0, 0.03)]);

    expect(costs.map(c => c.purpose)).toEqual(['Forecast', 'Ask']);
    expect(costs[1]).toMatchObject({ calls: 5, failures: 1, inputTokens: 200, outputTokens: 20, share: 40 });
    expect(costs[1].estimatedCostUsd).toBeCloseTo(0.04);
    expect(costs[1].perCall).toBeCloseTo(0.01);
  });

  it('lists the chat even when nobody asked anything', () => {
    expect(costByPurpose([row('Forecast', 1, 0, 0)])).toMatchObject([{ purpose: 'Forecast', share: 0 }, { purpose: 'Ask', calls: 0, perCall: 0, share: 0 }]);
  });
});
