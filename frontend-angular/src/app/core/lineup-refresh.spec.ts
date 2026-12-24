import { lineupRefreshDue, lineupRefreshed } from './absences';
import type { ForecastResult } from './types';

const kickoff = '2026-12-24T10:00:00Z';
const before = (minutes: number) => Date.parse(kickoff) - minutes * 60_000;
const forecast = (official: number, extra: Partial<ForecastResult> = {}) => ({
  match: { id: 1, kickoff },
  generatedAt: '2026-12-23T20:45:00Z',
  lineups: Array.from({ length: official }, (_, i) => ({ team: `T${i}`, kind: 'Official', players: [] })),
  ...extra,
}) as unknown as ForecastResult;

describe('lineup refresh on an open page', () => {
  it('runs from 45 minutes before kickoff and keeps asking for a missing line-up during the match', () => {
    expect(lineupRefreshDue(forecast(0), before(46))).toBe(false);
    expect(lineupRefreshDue(forecast(0), before(45))).toBe(true);
    expect(lineupRefreshDue(forecast(0), before(30))).toBe(true);
    expect(lineupRefreshDue(forecast(0), before(-17))).toBe(true);
    expect(lineupRefreshDue(forecast(1), before(-17))).toBe(true);
    expect(lineupRefreshDue(forecast(2, { lineupsAfterForecast: true }), before(-17))).toBe(false);
    expect(lineupRefreshDue(forecast(0), before(-130))).toBe(false);
  });

  it('stops only when the forecast was produced with both official line-ups', () => {
    expect(lineupRefreshDue(forecast(1), before(30))).toBe(true);
    expect(lineupRefreshDue(forecast(2, { lineupsAfterForecast: true }), before(30))).toBe(true);
    expect(lineupRefreshDue(forecast(2), before(30))).toBe(false);
  });

  it('redraws only for a new line-up or a new forecast of the same match', () => {
    expect(lineupRefreshed(forecast(0), forecast(0))).toBe(false);
    expect(lineupRefreshed(forecast(1), forecast(2))).toBe(true);
    expect(lineupRefreshed(forecast(2), forecast(2, { generatedAt: '2026-12-24T09:20:00Z' }))).toBe(true);
    expect(lineupRefreshed(forecast(0), { ...forecast(2), match: { id: 2, kickoff } } as unknown as ForecastResult)).toBe(false);
  });
});
