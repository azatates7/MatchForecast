import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { UsageTab } from './admin-usage-tab';

// Futbol verisi kullanımı: Bzzoiro yalnızca kullanıldıysa, API-Football'un yanında ayrı gösterilir.
describe('UsageTab', () => {
  const log = (endpoint: string) => ({ requests: 1, failures: 0, averageDurationMs: 90, endpoints: [{ endpoint, requests: 1, failures: 0, averageDurationMs: 90 }], daily: [], recent: [] });
  const quota = { limit: 7500, remaining: 1000, updatedAt: '2026-12-30T12:00:00Z' };
  const base = {
    from: '2026-12-01', to: '2026-12-30', daily: [], runs: [], searchMonth: { used: 0, limit: 0, freeQuota: 0 }, apiFootball: quota, apiFootballRequests: log('fixtures'),
    totals: { calls: 0, failures: 0, inputTokens: 0, outputTokens: 0, estimatedCostUsd: 0, averageDurationMs: 0, searchQueries: 0, forecastFixtures: 0 },
  };
  let report: object;

  beforeEach(() => {
    localStorage.setItem('matchforecast.refreshToken', 'test');
    vi.stubGlobal('fetch', vi.fn(async (url: string) =>
      new Response(JSON.stringify(url.includes('/api/auth/refresh') ? { accessToken: 't', refreshToken: 'test' } : report), { headers: { 'Content-Type': 'application/json' } })));
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    localStorage.removeItem('matchforecast.refreshToken');
  });

  async function sections() {
    const fixture = TestBed.createComponent(UsageTab);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('.usage-af')).not.toBeNull();
    });
    const el = fixture.nativeElement as HTMLElement;

    return { logs: [...el.querySelectorAll('.usage-af')].map(x => x.textContent), quotas: [...el.querySelectorAll('.usage-quota')].map(x => x.textContent) };
  }

  it('shows Bzzoiro quota and requests next to API-Football', async () => {
    report = { ...base, bzzoiro: quota, bzzoiroRequests: log('events/{id}/odds') };
    const { logs, quotas } = await sections();

    expect(logs).toHaveLength(2);
    expect(logs[1]).toContain('events/{id}/odds');
    expect(quotas).toHaveLength(3);
    expect(quotas[2]).toContain('Bzzoiro');
  });

  it('hides Bzzoiro when it was never used', async () => {
    report = { ...base, bzzoiro: null, bzzoiroRequests: null };
    const { logs, quotas } = await sections();

    expect([logs.length, quotas.length]).toEqual([1, 2]);
  });
});
