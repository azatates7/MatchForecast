import { forecastReasons, reasonText, shareText, travelOf } from './absences';
import { messages } from './i18n/messages';
import type { ForecastResult } from './types';

// Gerekçe maddeleri favoriyi rakibinden üstün kılan veriden çıkar: seriler, saha formu, formdaki oyuncu, rakibin kilit eksiği.
// Kazanma olasılığı, lig sırası, kadro değeri ve favorinin kendi eksikleri madde olmaz.
const form = (team: string, last5: string, extra: Record<string, unknown> = {}) => ({
  team, last5, leaguePosition: null, venueMatches: null, venueGoalsFor: null, venueGoalsAgainst: null, ...extra,
});
const streaks = (s: Partial<Record<'wins' | 'unbeaten' | 'scoring' | 'cleanSheets' | 'winless' | 'conceding', number>>) =>
  ({ wins: 0, unbeaten: 0, scoring: 0, cleanSheets: 0, winless: 0, conceding: 0, ...s });
const key = (playerId: number, name: string, starts: number, goals = 0, assists = 0) =>
  ({ playerId, name, starts, teamMatches: 16, goals, assists, rating: null });

const forecast = (outcomes: { home: number; draw: number; away: number }, absences: Record<string, unknown>) => ({
  match: { id: 1, kickoff: '2026-12-11T17:45:00Z', homeTeam: 'Trabzonspor', awayTeam: 'FK Jablonec' },
  outcomes,
  stats: [],
  predictions: [],
  absences,
}) as unknown as ForecastResult;

const t = (k: keyof typeof messages.tr, params: Record<string, string | number> = {}) =>
  messages.tr[k].replace(/\{(\w+)\}/g, (_, p: string) => String(params[p] ?? `{${p}}`));

describe('forecastReasons', () => {
  it('uses streaks, venue form and players, not the favourite\'s own absences', () => {
    const f = forecast({ home: 57, draw: 25, away: 18 }, {
      players: [
        { team: 'Trabzonspor', player: 'A. Şimşir', status: 'Injured', playerId: 1 },
        { team: 'FK Jablonec', player: 'J. Hübschman', status: 'Suspended', playerId: 20 },
        { team: 'FK Jablonec', player: 'T. Sobotka', status: 'Injured', playerId: 21 },
      ],
      form: [
        form('Trabzonspor', 'WWWWW', {
          venueForm: 'WWWD', streaks: streaks({ wins: 5, unbeaten: 5, scoring: 5, cleanSheets: 2 }),
          keyPlayers: [key(1, 'A. Şimşir', 15, 6, 3), key(2, 'P. Onuachu', 12, 9, 2)],
        }),
        form('FK Jablonec', 'WWWLL', { keyPlayers: [key(20, 'J. Hübschman', 14), { ...key(21, 'T. Sobotka', 3), roles: ['topInterceptor'] }] }),
      ],
    });

    expect(forecastReasons(f).map(r => reasonText(r, t))).toEqual([
      // Alan lideri (az oynasa da) rolüyle ve önce yazılır.
      'FK Jablonec kilit oyuncularından yoksun: T. Sobotka (en çok top kesen), J. Hübschman',
      'Son 5 maçını kazandı',
      'İç sahada son 4 maçta 3 galibiyet, 1 beraberlik', // sıfır olan sonuç yazılmaz
    ]);
    // Eksik Şimşir formdaki oyuncu sayılmaz; sıradaki Onuachu seçilir.
    expect(forecastReasons(forecast({ home: 57, draw: 25, away: 18 }, {
      players: [{ team: 'Trabzonspor', player: 'A. Şimşir', status: 'Injured', playerId: 1 }],
      form: [form('Trabzonspor', 'WDWLW', { keyPlayers: [key(1, 'A. Şimşir', 15, 6, 3), key(2, 'P. Onuachu', 12, 9, 2)] })],
    })).map(r => reasonText(r, t))).toEqual(['P. Onuachu (Trabzonspor) sezonda 9 gol, 2 asist']);
  });

  it('shows nothing when no data favours the team', () => {
    expect(forecastReasons(forecast({ home: 45, draw: 30, away: 25 }, { players: [], form: [] }))).toEqual([]);
  });

  it('explains a draw by draw tendency and similar form', () => {
    const f = forecast({ home: 30, draw: 40, away: 30 }, {
      players: [],
      form: [form('Trabzonspor', 'WDDLD'), form('FK Jablonec', 'DWDLW')],
    });

    expect(forecastReasons(f).map(r => r.kind)).toEqual(['draws', 'draws', 'formClose']);
  });

  it('writes the form gap with team names and full words', () => {
    const f = forecast({ home: 20, draw: 27, away: 53 }, {
      players: [],
      form: [form('Trabzonspor', 'LLLWL'), form('FK Jablonec', 'WDWLW')],
    });

    expect(forecastReasons(f).map(r => reasonText(r, t))).toContain(
      'Son 5 maç: FK Jablonec 3 galibiyet, 1 beraberlik, 1 mağlubiyet · Trabzonspor 1 galibiyet, 4 mağlubiyet');
  });
});

describe('travelOf', () => {
  it('falls back to home for home matches and to null for unknown away trips', () => {
    expect(travelOf({ isHome: true })).toBe('home');
    expect(travelOf({ isHome: false, travel: 'plane' })).toBe('plane');
    expect(travelOf({ isHome: false })).toBeNull();
  });
});

describe('shareText', () => {
  it('writes match name, day (today / tomorrow / weekday / date) and time', () => {
    const now = new Date(2026, 11, 10, 12, 0).getTime();
    const kickoff = new Date(2026, 11, 10, 22, 45).toISOString();
    const f = { ...forecast({ home: 50, draw: 30, away: 20 }, {}), match: { id: 1, kickoff, homeTeam: 'AC Milan', awayTeam: 'Sunderland' } } as unknown as ForecastResult;

    expect(shareText(f, t, 'tr-TR', now)).toBe('AC Milan – Sunderland Bugün 22:45');
    expect(shareText({ ...f, match: { ...f.match, kickoff: new Date(2026, 11, 11, 20, 0).toISOString() } }, t, 'tr-TR', now))
      .toBe('AC Milan – Sunderland Yarın 20:00');
    // 10 Aralık 2026 Perşembe: iki gün sonrası Cumartesi, bir hafta sonrası tarih.
    expect(shareText({ ...f, match: { ...f.match, kickoff: new Date(2026, 11, 12, 23, 0).toISOString() } }, t, 'tr-TR', now))
      .toBe('AC Milan – Sunderland Cumartesi 23:00');
    expect(shareText({ ...f, match: { ...f.match, kickoff: new Date(2026, 11, 17, 23, 0).toISOString() } }, t, 'tr-TR', now))
      .toBe('AC Milan – Sunderland 17 Ara 23:00');
    // Yayıncı varsa saatten sonra yazılır.
    expect(shareText({ ...f, absences: { broadcast: 'TRT 1' } } as unknown as ForecastResult, t, 'tr-TR', now))
      .toBe('AC Milan – Sunderland Bugün 22:45 TRT 1');
  });
});