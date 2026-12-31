import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { teamLogo } from '../core/absences';
import { SourceTab } from './admin-source-tab';

// Veri kaynağı sekmesi: seçim gönderilir, API reddederse kayıtlı durum değişmez.
describe('SourceTab', () => {
  const saved = { matches: 'ApiFootball', players: 'ApiFootball', odds: 'ApiFootball', hasBzzoiroKey: false, linkedFixtures: 0, linkedTeams: 0, quotaLimit: null, quotaRemaining: null };
  const gapMatch = { id: 7001, homeTeam: 'Galatasaray', awayTeam: 'Konyaspor', league: 'Super Cup', kickoff: '2027-01-04T17:30:00Z', hasOdds: false, hasLineups: false };
  let calls: { method: string; body: unknown }[];
  let reply: () => Response;
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

  beforeEach(() => {
    calls = [];
    localStorage.setItem('matchforecast.refreshToken', 'test');
    vi.stubGlobal('confirm', () => true);
    vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
      if (url.includes('/api/auth/refresh'))
        return json({ accessToken: 't', refreshToken: 'test' });

      const method = init?.method ?? 'GET';
      if (url.endsWith('/gap'))
        return json({ active: true, days: [{ date: '2027-01-04', checkedAt: method === 'POST' ? '2027-01-01T10:00:00Z' : null, failed: false, matches: method === 'POST' ? [gapMatch] : [] }] });

      calls.push({ method, body: init?.body ? JSON.parse(String(init.body)) : null });

      return method === 'GET' ? json(saved) : reply();
    }));
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    localStorage.removeItem('matchforecast.refreshToken');
  });

  async function open() {
    const fixture = TestBed.createComponent(SourceTab);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(fixture.nativeElement.querySelector('form')).not.toBeNull();
    });
    const el = fixture.nativeElement as HTMLElement;
    el.querySelectorAll<HTMLButtonElement>('.source-all button')[1].click();
    const key = el.querySelector<HTMLInputElement>('#source-key')!;
    key.value = ' yeni ';
    key.dispatchEvent(new Event('input'));
    el.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));

    return { fixture, el };
  }

  it('sends the selection with the new key and clears the field', async () => {
    reply = () => json({ ...saved, matches: 'Bzzoiro', players: 'Bzzoiro', odds: 'Bzzoiro', hasBzzoiroKey: true });
    const { fixture, el } = await open();

    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(el.querySelector('.auth-info')).not.toBeNull();
    });
    expect(calls.at(-1)).toEqual({ method: 'PUT', body: { matches: 'Bzzoiro', players: 'Bzzoiro', odds: 'Bzzoiro', bzzoiroKey: 'yeni' } });
    expect(el.querySelector<HTMLInputElement>('#source-key')!.value).toBe('');
  });

  it('shows the API message when the key is rejected', async () => {
    reply = () => json({ detail: 'Bzzoiro bu anahtarı kabul etmedi' }, 400);
    const { fixture, el } = await open();

    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(el.querySelector('.note-error')?.textContent).toContain('kabul etmedi');
    });
  });

  it('checks the matches missing in Bzzoiro on demand', async () => {
    reply = () => json(saved);
    const { fixture, el } = await open();
    const text = () => {
      fixture.detectChanges();

      return el.querySelector('.source-gap')?.textContent ?? '';
    };
    await vi.waitFor(() => {
      expect(text()).toMatch(/Henüz kontrol edilmedi|Not checked yet/);
      // Açılıştaki kaydetme bitti; durum bundan sonra yeniden okunur.
      expect(el.querySelector('form .auth-info')).not.toBeNull();
    });

    [...el.querySelectorAll<HTMLButtonElement>('button.cache-btn')].at(-1)!.click();
    await vi.waitFor(() => expect(text()).toContain('Galatasaray – Konyaspor'));
  });

  it('uses the logo of the source the team id belongs to', () => {
    expect(teamLogo(645)).toBe('https://media.api-sports.io/football/teams/645.png');
    expect(teamLogo(1_000_000_013)).toBe('https://sports.bzzoiro.com/img/team/13/');
  });
});
