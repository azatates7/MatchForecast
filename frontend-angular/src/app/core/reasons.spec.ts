import { lastName, sharedPitch, type LineupView, accuracyBadge, contextRows, refereeRecordRows, refereeRecordSummary, strictnessFromRecord, refereeGlance, activeSection, swipeDirection, swipeTeam, swipeSection, officialLineupUpdate, favoriteDoubts, favoriteDoubtsText, groupAbsences, absenceKeyLabel, forecastChangeCard, forecastChangeText, forecastReasons, formTip, previousMatchText, reasonText, shareText, squadShare, travelOf, turkishLocative, type TeamContext } from './absences';
import { pickMarket } from './market';
import type { AccuracySummary, MarketComparison, Prediction } from './types';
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
      // Alan lideri (az oynasa da) rolüyle ve önce yazılır; rolü olmayan oyuncunun neden kilit olduğu (ilk 11 sayısı) yanında yazılır.
      'FK Jablonec kilit oyuncularından yoksun: T. Sobotka (en çok top kesen), J. Hübschman (16 maçta 14 kez ilk 11)',
      'Son 5 maçını kazandı',
      'İç sahada son 4 lig maçında 3 galibiyet, 1 beraberlik', // Sıfır olan sonuç yazılmaz
    ]);
    // Eksik Şimşir formdaki oyuncu sayılmaz; sıradaki Onuachu seçilir.
    expect(forecastReasons(forecast({ home: 57, draw: 25, away: 18 }, {
      players: [{ team: 'Trabzonspor', player: 'A. Şimşir', status: 'Injured', playerId: 1 }],
      form: [form('Trabzonspor', 'WDWLW', { keyPlayers: [key(1, 'A. Şimşir', 15, 6, 3), key(2, 'P. Onuachu', 12, 9, 2)] })],
    })).map(r => reasonText(r, t))).toEqual(["Trabzonspor'da P. Onuachu formda, sezonda 9 gol ve 2 asist katkısı var."]);
  });

  it('does not name a doubtful player as the in-form player, also when only the surname matches', () => {
    // Şüpheli Vlahović (eksik listesinde farklı adla, numarasız) formdaki oyuncu sayılmaz; sıradaki oyuncu seçilir.
    expect(forecastReasons(forecast({ home: 57, draw: 25, away: 18 }, {
      players: [
        { team: 'Trabzonspor', player: 'Dušan Vlahović', status: 'Doubtful', playerId: null },
        { team: 'Trabzonspor', player: 'P. Onuachu', status: 'Doubtful', playerId: 2 },
      ],
      form: [form('Trabzonspor', 'WDWLW', { keyPlayers: [key(1, 'D. Vlahović', 15, 13, 1), key(2, 'P. Onuachu', 12, 9, 2), key(3, 'E. Visca', 14, 3, 4)] })],
    })).map(r => reasonText(r, t))).toEqual(["Trabzonspor'da E. Visca formda, sezonda 3 gol ve 4 asist katkısı var."]);
  });

  it('writes why an absent rival player is key: goals and assists, else starts', () => {
    const f = forecast({ home: 57, draw: 25, away: 18 }, {
      players: [
        { team: 'FK Jablonec', player: 'N. Dismas', status: 'Injured', playerId: 30 },
        { team: 'FK Jablonec', player: 'M. Chramosta', status: 'Injured', playerId: 31 },
      ],
      form: [form('FK Jablonec', 'WWWLL', { keyPlayers: [key(30, 'N. Dismas', 15), key(31, 'M. Chramosta', 8, 4, 2)] })],
    });

    expect(forecastReasons(f).map(r => reasonText(r, t))[0])
      .toBe('FK Jablonec kilit oyuncularından yoksun: N. Dismas (16 maçta 15 kez ilk 11), M. Chramosta (4 gol, 2 asist)');
  });

  it('names the in-form player only when he is in the official, else probable, starting eleven', () => {
    // Mbappé eksik listesinde yok ama ilk 11'de de yok (kadroya alınmadı / dinlendirildi): formdaki oyuncu sıradaki olur.
    const keys = [key(7, 'K. Mbappé', 16, 23, 5), key(9, 'Vinícius Júnior', 15, 10, 6)];
    const xi = (names: [number, string][]) => names.map(([playerId, name]) => ({ name, playerId }));
    const probable = forecast({ home: 70, draw: 18, away: 12 }, {
      players: [],
      form: [form('Trabzonspor', 'WDWLW', { keyPlayers: keys })],
      lineups: [{ team: 'Trabzonspor', formation: null, kind: 'Probable', players: xi([[9, 'Vinícius Júnior'], [10, 'J. Bellingham']]) }],
    });
    expect(forecastReasons(probable).map(r => reasonText(r, t)))
      .toEqual(["Trabzonspor'da Vinícius Júnior formda, sezonda 10 gol ve 6 asist katkısı var."]);

    // Resmi 11 muhtemelin yerine geçer: Mbappé yedekte olsa bile formdaki oyuncu sayılmaz.
    const official = { ...probable, lineups: [{ team: 'Trabzonspor', formation: null, kind: 'Official', players: xi([[9, 'Vinícius Júnior']]), substitutes: xi([[7, 'Kylian Mbappé']]) }] } as ForecastResult;
    expect(forecastReasons(official).map(r => r.kind === 'inFormPlayer' ? r.player : null)).toEqual(['Vinícius Júnior']);

    // 11 bilinmiyorsa (lig vermiyor, basında yok) kural uygulanmaz.
    const unknown = forecast({ home: 70, draw: 18, away: 12 }, { players: [], form: [form('Trabzonspor', 'WDWLW', { keyPlayers: keys })] });
    expect(forecastReasons(unknown).map(r => r.kind === 'inFormPlayer' ? r.player : null)).toEqual(['K. Mbappé']);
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

  it('puts the rival rotation first and adds the rival next match when there is no rotation', () => {
    const rested = ['Robin Roefs', 'Granit Xhaka', 'Dan Ballard', 'Enzo Le Fée'];
    const withRotation = forecast({ home: 55, draw: 25, away: 20 }, {
      players: [],
      form: [form('Trabzonspor', 'WWDLW', { streaks: streaks({ wins: 3 }) }), form('FK Jablonec', 'WDWLW', { restedRegulars: rested })],
    });
    expect(forecastReasons(withRotation).map(r => reasonText(r, t))[0])
      .toBe('FK Jablonec her zamanki ilk 11\'inden 4 oyuncuyu dinlendiriyor: Robin Roefs, Granit Xhaka, Dan Ballard +1');

    const withNext = forecast({ home: 55, draw: 25, away: 20 }, {
      players: [],
      form: [form('Trabzonspor', 'WWDLW'), form('FK Jablonec', 'WDWLW', {
        restedRegulars: ['Robin Roefs'],
        nextMatch: { kickoff: '2026-12-14T17:00:00Z', competition: 'Czech Liga', fixtureId: 9, opponent: 'Sparta', isHome: false },
      })],
    });
    expect(forecastReasons(withNext).map(r => reasonText(r, t)))
      .toContain('FK Jablonec 3 gün sonra Czech Liga maçına çıkacak; öncelik orası olabilir');
  });

  it('writes the form gap as points, after more concrete reasons', () => {
    const f = forecast({ home: 20, draw: 27, away: 53 }, {
      players: [],
      form: [form('Trabzonspor', 'LLLWL'), form('FK Jablonec', 'WDWLW')],
    });

    expect(forecastReasons(f).map(r => reasonText(r, t))).toContain('Son 5 maçta FK Jablonec 10 puan, Trabzonspor 3 puan topladı');
  });

  it('uses goals scored by the favourite and conceded by the rival', () => {
    const g = (goalsFor: number, goalsAgainst: number) =>
      ({ kickoff: '2026-12-01T18:00:00Z', competition: 'Süper Lig', result: 'W', fixtureId: 1, opponent: 'X', isHome: true, goalsFor, goalsAgainst });
    const f = forecast({ home: 70, draw: 18, away: 12 }, {
      players: [],
      form: [
        form('Trabzonspor', 'WWDWD', { recent: [g(3, 0), g(2, 1), g(1, 1), g(4, 0), g(3, 1)] }),
        form('FK Jablonec', 'DLLLL', { recent: [g(1, 1), g(0, 2), g(1, 3), g(0, 2), g(1, 4)] }),
      ],
    });

    // Puan farkı da eşiği geçiyor ama gol maddeleri ondan önce gelir ve ilk 3'ü doldurur.
    expect(forecastReasons(f).map(r => reasonText(r, t))).toEqual([
      'Son 5 maçta 13 gol attı, 3 gol yedi',
      'FK Jablonec son 5 maçta 12 gol yedi',
      'Son 5 maçta Trabzonspor 11 puan, FK Jablonec 1 puan topladı',
    ]);
  });
});

describe('refereeRecordRows', () => {
  it('writes results, cards and penalties from the higher team\'s view and marks this match\'s type', () => {
    const stats = (category: 'All' | 'StrongVsWeak', extra: Record<string, unknown> = {}) => ({
      category, matches: 5, goalsPerMatch: 2.6, yellowPerMatch: 4.2, redPerMatch: 0.2, penaltiesPerMatch: 0.4,
      strongerWins: 4, strongerDraws: 1, strongerLosses: 0, strongerYellowPerMatch: 1.4, weakerYellowPerMatch: 2.8,
      strongerPenalties: 2, weakerPenalties: 0, ...extra,
    });
    const rows = refereeRecordRows({
      referee: 'Fatih Tokail', league: 'Süper Lig', matchCategory: 'StrongVsWeak',
      categories: [stats('All', { yellowPerMatch: null, strongerWins: 0, strongerDraws: 0, strongerLosses: 0 }), stats('StrongVsWeak')],
    }, n => n.toLocaleString('tr-TR'));

    expect(rows[0]).toEqual({
      category: 'All', current: false, matches: 5, results: '–', yellow: '–', yellowSplit: '1,4 – 2,8', penalties: '0,4', penaltySplit: '2 – 0',
    });
    expect(rows[1]).toEqual({
      category: 'StrongVsWeak', current: true, matches: 5, results: '4-1-0', yellow: '4,2', yellowSplit: '1,4 – 2,8', penalties: '0,4', penaltySplit: '2 – 0',
    });
  });
});

describe('refereeRecordSummary', () => {
  it('summarises the season, compares this match type and writes the stronger side results', () => {
    const stats = (category: 'All' | 'StrongVsWeak', extra: Record<string, unknown> = {}) => ({
      category, matches: 5, goalsPerMatch: 2.6, yellowPerMatch: 3.6, redPerMatch: 0, penaltiesPerMatch: 0.2,
      strongerWins: 3, strongerDraws: 1, strongerLosses: 1, strongerYellowPerMatch: 1.8, weakerYellowPerMatch: 1.8,
      strongerPenalties: 1, weakerPenalties: 0, ...extra,
    });
    const record = {
      referee: 'Mehmet Türkmen', league: 'Süper Lig', matchCategory: 'StrongVsWeak' as const,
      categories: [stats('All'), stats('StrongVsWeak', { matches: 1, yellowPerMatch: 7, penaltiesPerMatch: 0, strongerWins: 0, strongerLosses: 0 })],
    };
    const num = (n: number) => n.toLocaleString('tr-TR');

    expect(refereeRecordSummary(record, t, num)).toEqual([
      'Bu sezon 5 maçta maç başı 3,6 sarı kart ve 0,2 penaltı.',
      'Büyük takımların maçlarında daha çok kart gösteriyor: 1 maçta maç başı 7 sarı.',
      'Bu maç türünde güçlü taraf: 1 beraberlik.',
    ]);
    expect(strictnessFromRecord(record)).toBe('Balanced');
    expect(strictnessFromRecord({ ...record, categories: [stats('All', { yellowPerMatch: 5.1 })] })).toBe('Strict');
    expect(strictnessFromRecord({ ...record, categories: [stats('All', { yellowPerMatch: null })] })).toBeNull();
  });
});

describe('home / away split and glance', () => {
  const stats = (category: 'All' | 'StrongVsWeak', extra: Record<string, unknown> = {}) => ({
    category, matches: 5, goalsPerMatch: 2.6, yellowPerMatch: 3.6, redPerMatch: 0, penaltiesPerMatch: 0.2,
    strongerWins: 3, strongerDraws: 1, strongerLosses: 1, strongerYellowPerMatch: 1.8, weakerYellowPerMatch: 1.8, strongerPenalties: 1, weakerPenalties: 0,
    homeWins: 2, homeDraws: 1, homeLosses: 2, homeYellowPerMatch: 1.6, awayYellowPerMatch: 2, homePenalties: 1, awayPenalties: 0, ...extra,
  });
  const record = {
    referee: 'Mehmet Türkmen', league: 'Süper Lig', matchCategory: 'StrongVsWeak' as const,
    categories: [stats('All'), stats('StrongVsWeak', { matches: 1, yellowPerMatch: 7, homeWins: 0, homeDraws: 1, homeLosses: 0, homeYellowPerMatch: 4, awayYellowPerMatch: 3 })],
  };
  const num = (n: number) => n.toLocaleString('tr-TR');

  it('writes results and splits from the home team\'s view when asked', () => {
    expect(refereeRecordRows(record, num, 'home')[0]).toEqual({
      category: 'All', current: false, matches: 5, results: '2-1-2', yellow: '3,6', yellowSplit: '1,6 – 2', penalties: '0,2', penaltySplit: '1 – 0',
    });
    expect(refereeRecordRows(record, num, 'stronger')[0].results).toBe('3-1-1');
    expect(refereeRecordSummary(record, t, num).at(-1)).toBe('Ev sahipleri bu hakemle 2 galibiyet, 1 beraberlik, 2 mağlubiyet aldı; maç başı sarı kart ev 1,6 – deplasman 2.');
  });

  it('builds the phone glance and skips the home box for old cache records', () => {
    expect(refereeGlance(record)).toEqual({
      current: { category: 'StrongVsWeak', yellow: 7, matches: 1 }, season: { yellow: 3.6, matches: 5 }, home: { w: 2, d: 1, l: 2 },
    });
    const old = { ...record, categories: record.categories.map(c => ({ ...c, homeWins: undefined, homeDraws: undefined, homeLosses: undefined })) };
    expect(refereeGlance(old).home).toBeNull();
  });
});

describe('absences', () => {
  const f = forecast({ home: 20, draw: 24, away: 56 }, {
    players: [
      { team: 'Trabzonspor', player: 'Fuat Bavuk', status: 'Injured', playerId: 11 },
      { team: 'Trabzonspor', player: 'Drissa Camara', status: 'Injured', playerId: 14 },
      { team: 'FK Jablonec', player: 'Dušan Vlahović', status: 'Doubtful', playerId: null },
      { team: 'FK Jablonec', player: 'Amir Murillo', status: 'Doubtful', playerId: 25 },
    ],
    form: [
      form('Trabzonspor', 'LDWLL', { keyPlayers: [{ ...key(14, 'D. Camara', 13, 2, 3), roles: ['topDribbler'] }] }),
      form('FK Jablonec', 'WWLWD', { keyPlayers: [{ ...key(24, 'D. Vlahović', 14, 13, 1), roles: ['topScorer'] }] }),
    ],
  });

  it('puts key players first with their role', () => {
    const [home] = groupAbsences(f.match, f.absences!.players, f.absences!.form);

    expect(home.absences.map(a => [a.player, absenceKeyLabel(a, t)])).toEqual([['Drissa Camara', 'en çok çalım atan'], ['Fuat Bavuk', null]]);
  });

  it('warns about the favourite\'s doubtful key players', () => {
    const d = favoriteDoubts(f)!;

    expect(favoriteDoubtsText(d, t)).toBe('FK Jablonec\'de Dušan Vlahović (13 gol) maç günü netleşecek.');
    expect(favoriteDoubts(forecast({ home: 56, draw: 24, away: 20 }, f.absences as unknown as Record<string, unknown>))).toBeNull();
  });
});

describe('activeSection', () => {
  it('picks the lowest section that reached the nav bar and nothing at the top of the page', () => {
    const tops = [{ key: 'highlight', top: -400 }, { key: 'context', top: 90 }, { key: 'referee', top: 600 }];

    expect(activeSection(tops, 100)).toBe('context');
    expect(activeSection(tops, 50)).toBe('context'); // 40 px pay: çipe dokununca bölüm kaydırma payı kadar aşağıda durur
    expect(activeSection([{ key: 'highlight', top: 300 }], 100)).toBeNull();
  });
});

describe('swipe', () => {
  const at = (x: number, y = 300, t = 0) => ({ x, y, t });

  it('reads a fast horizontal move as a swipe and ignores vertical, slow, short or edge moves', () => {
    expect(swipeDirection(at(300), at(100, 320, 200), 390)).toBe('left');
    expect(swipeDirection(at(100), at(300, 290, 200), 390)).toBe('right');
    expect(swipeDirection(at(200), at(150, 300, 200), 390)).toBeNull(); // Kısa
    expect(swipeDirection(at(300), at(150, 450, 200), 390)).toBeNull(); // Eğik (dikey kaydırma)
    expect(swipeDirection(at(300), at(100, 300, 900), 390)).toBeNull(); // Yavaş
    expect(swipeDirection(at(10), at(250, 300, 200), 390)).toBeNull(); // Kenardan (tarayıcının geri hareketi)
  });

  it('moves between teams, then leaves the move to the section nav at the ends', () => {
    expect(swipeTeam(0, 2, 'left')).toBe(1);
    expect(swipeTeam(1, 2, 'left')).toBeNull();
    expect(swipeTeam(0, 2, 'right')).toBeNull();
  });

  it('moves to the next / previous section and starts with the first one at the top of the page', () => {
    const keys = ['highlight', 'context', 'recent'] as const;

    expect(swipeSection(keys, 'context', 'left')).toBe('recent');
    expect(swipeSection(keys, 'context', 'right')).toBe('highlight');
    expect(swipeSection(keys, null, 'left')).toBe('highlight');
    expect(swipeSection(keys, 'recent', 'left')).toBeNull();
  });
});

describe('officialLineupUpdate', () => {
  it('returns the regeneration time only when official line-ups came after the absence check', () => {
    const f = forecast({ home: 50, draw: 25, away: 25 }, { checkedAt: '2026-12-14T01:45:00+03:00' }) as unknown as ForecastResult;
    const official = { ...f, generatedAt: '2026-12-14T22:05:00+03:00', lineups: [{ team: 'Trabzonspor', formation: '4-3-3', players: [], kind: 'Official' as const }] };

    expect(officialLineupUpdate(official)).toBe('2026-12-14T22:05:00+03:00');
    expect(officialLineupUpdate({ ...official, lineups: [] })).toBeNull();
    // 11 tahminden sonra açıklandı: gece tahmini "resmi 11 ile güncellendi" sayılmaz.
    expect(officialLineupUpdate({ ...official, lineupsAfterForecast: true })).toBeNull();
    expect(officialLineupUpdate({ ...official, generatedAt: '2026-12-14T01:00:00+03:00' })).toBeNull();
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

// Tahmin listesindeki piyasa satırı: doğrudan seçenekte oran, tümleyende ve Çifte Şans'ta yalnızca olasılık.
describe('pickMarket', () => {
  const market = { bookmakers: 11, marketWeightPercent: 35, lines: [
    { key: 'home', model: 52, market: 47.8, blended: 50.5, averageOdd: 1.98 },
    { key: 'draw', model: 24, market: 25.6, blended: 24.6, averageOdd: 3.7 },
    { key: 'over25', model: 56, market: 61.2, blended: 57.8, averageOdd: 1.55 },
  ] } as MarketComparison;
  const pick = (market: string, selection: string, confidence: number) => ({ market, selection, confidence }) as Prediction;

  it('maps predictions to market lines', () => {
    expect(pickMarket(pick('Match Winner', 'Home', 52), market)).toEqual({ market: 48, odd: 1.98, diff: 4 });
    expect(pickMarket(pick('Goals Over/Under', 'Under 2.5', 40), market)).toEqual({ market: 39, odd: null, diff: 1 });
    expect(pickMarket(pick('Double Chance', 'Home/Draw', 76), market)).toEqual({ market: 73, odd: null, diff: 3 });
    expect(pickMarket(pick('Yellow Cards Over/Under', 'Over 4.5', 55), market)).toBeNull();
    expect(pickMarket(pick('Match Winner', 'Home', 52), null)).toBeNull();
  });
});

describe('match context', () => {
  const ctx = (team: string, home: boolean, extra: Partial<TeamContext> = {}): TeamContext => ({
    team, home, form: [], position: null, venueMatches: null, goalsFor: null, goalsAgainst: null, restDays: null,
    previousCompetition: null, congested: false, squadValue: null, recent: [], next: null, rested: null, xg: null, ...extra,
  });

  it('adds the last-5 xG row only when a side has data and bolds the larger xG difference', () => {
    const rows = contextRows(ctx('A', true, { xg: { for: 1.8, against: 1.0, matches: 5 } }),
      ctx('B', false, { xg: { for: 1.2, against: 1.4, matches: 4 } }), t, 'tr-TR');

    expect(rows.map(r => [r.key, r.better])).toEqual([['context.row.xg', 'home']]);
    expect(rows[0].home?.text).toBe('1,8 – 1');
    expect(contextRows(ctx('A', true), ctx('B', false), t, 'tr-TR').some(r => r.key === 'context.row.xg')).toBe(false);
  });

  it('builds rows with the better side and skips empty rows', () => {
    const rows = contextRows(ctx('Çorum FK', true, { position: 11, goalsFor: 1, goalsAgainst: 1.67, squadValue: 61_700_000 }),
      ctx('Amed', false, { position: 4, goalsFor: 1.83, goalsAgainst: 2, squadValue: 31_800_000 }), t, 'tr-TR');

    expect(rows.map(r => [r.key, r.better])).toEqual([
      ['context.row.position', 'away'], ['context.row.venue', null], ['context.row.scored', 'away'],
      ['context.row.conceded', 'home'], ['context.row.squad', 'home'],
    ]);
    expect(contextRows(ctx('A', true, { next: { days: 3, competition: 'Premier League', opponent: 'Newcastle' } }), undefined, t, 'tr-TR'))
      .toEqual([{ key: 'context.row.next', home: { text: '3 Gün Sonra', sub: 'Premier League · Newcastle' }, away: null, better: null }]);
    expect(squadShare(ctx('A', true, { squadValue: 312_500_000 }), ctx('B', false, { squadValue: 268_000_000 }))?.diff).toBe(17);
    expect(squadShare(ctx('A', true, { squadValue: 312_500_000 }), ctx('B', false))).toBeNull();
  });

  it('writes the form badge tip from the match', () => {
    const m = { kickoff: '2026-12-07T16:00:00Z', competition: 'Süper Lig', result: 'W' as const, fixtureId: 1, opponent: 'Samsunspor', isHome: true, goalsFor: 3, goalsAgainst: 1 };
    expect(formTip('W', m, t, 'tr-TR')).toBe('Samsunspor 3-1\n07/12 · İç Saha · Süper Lig');
    expect(formTip('L', undefined, t, 'tr-TR')).toBe('Yenilgi');
  });
});

describe('accuracyBadge', () => {
  const summary = { days: 30, picks: 412, pickHitRate: 58.3, recent: [], markets: [{ market: 'Match Winner', label: { tr: '', en: '' }, picks: 96, hitRate: 61.5 }] } as AccuracySummary;

  it('uses the market rate when known, otherwise the overall rate', () => {
    expect(accuracyBadge(summary, { market: 'Match Winner' } as Prediction)).toEqual({ kind: 'market', rate: 62, picks: 96, days: 30 });
    expect(accuracyBadge(summary, { market: 'Both Teams Score' } as Prediction)).toEqual({ kind: 'all', rate: 58, picks: 412, days: 30 });
    expect(accuracyBadge({ ...summary, pickHitRate: null, markets: [] }, { market: 'X' } as Prediction)).toBeNull();
  });
});

describe('turkishLocative', () => {
  it('adds the locative suffix with vowel harmony, hard consonants and abbreviations', () => {
    expect(['Amed', 'Galatasaray', 'Göztepe', 'Konyaspor', 'Gaziantep', 'Beşiktaş', 'Çorum FK', 'AC Milan', 'Bayern München', 'Inter', 'Lyon', 'Sevilla FC', 'PSV']
      .map(turkishLocative)).toEqual(["Amed'de", "Galatasaray'da", "Göztepe'de", "Konyaspor'da", "Gaziantep'te", "Beşiktaş'ta",
      "Çorum FK'da", "AC Milan'da", "Bayern München'de", "Inter'de", "Lyon'da", "Sevilla FC'de", "PSV'de"]);
  });
});

describe('forecastChangeText', () => {
  const pct = (n: number) => `%${n}`;
  const base = (outcomes: Record<string, unknown>, previous: Record<string, unknown> | null) => ({
    match: { homeTeam: 'Galatasaray', awayTeam: 'Fenerbahçe' }, outcomes, previous: previous && { generatedAt: '2026-12-11T10:00:00Z', outcomes: previous },
  }) as unknown as ForecastResult;

  it('says whether the starting XIs changed the full-time pick or likely score', () => {
    const before = { home: 52, draw: 26, away: 22, likelyScores: [{ home: 2, away: 1, percent: 10 }] };
    const draw = { home: 30, draw: 36, away: 34, likelyScores: [{ home: 1, away: 1, percent: 13 }] };
    const same = { home: 49, draw: 28, away: 23, likelyScores: [{ home: 2, away: 1, percent: 9 }] };

    expect(forecastChangeText(base(draw, before), t, pct)).toBe('Resmi 11\'lerle tahmin değişti: Galatasaray %52 · 2-1 => Beraberlik %36 · 1-1');
    expect(forecastChangeText(base(same, before), t, pct)).toBe('Resmi 11\'lerle tahmin değişmedi: Galatasaray %49 · 2-1');
    expect(forecastChangeText(base(same, null), t, pct)).toBeNull();
    expect(forecastChangeCard(base(same, before), t, pct)).toBeNull();
    const card = forecastChangeCard(base(draw, before), t, pct)!;
    expect([card.before, card.after]).toEqual([{ name: 'Galatasaray', percent: '%52', score: '2-1' }, { name: 'Beraberlik', percent: '%36', score: '1-1' }]);
    expect(card.shifts.map(s => s.delta)).toEqual([-22, 10, 12]);
  });
});

describe('previousMatchText', () => {
  const ctx = (extra: Partial<TeamContext>): TeamContext => ({
    team: 'Galatasaray', home: true, form: [], position: null, venueMatches: null, goalsFor: null, goalsAgainst: null, restDays: null,
    previousCompetition: null, congested: false, squadValue: null, recent: [], next: null, rested: null, xg: null, ...extra,
  });

  it('names the competition, opponent and venue of the previous match', () => {
    const base = ctx({ restDays: 5, previousCompetition: 'Süper Lig' });

    expect(previousMatchText({ ...base, previousMatch: { opponent: 'Samsunspor', home: false } }, t)).toBe('(Önceki Maç: Süper Lig · Samsunspor · Deplasman)');
    expect(previousMatchText({ ...base, previousMatch: { opponent: 'Samsunspor', home: true } }, t)).toBe('(Önceki Maç: Süper Lig · Samsunspor · İç\u00a0Saha)');
    expect(previousMatchText(base, t)).toBe('(Önceki Maç: Süper Lig)');
    expect(previousMatchText(ctx({ restDays: 5 }), t)).toBeNull();
  });
});

describe('sharedPitch', () => {
  const view = (team: string, formation: string | null, count = 11): LineupView => ({
    team, formation, kind: 'Official', substitutes: [],
    players: Array.from({ length: count }, (_, i) => ({ name: `${team} ${i + 1}`, number: i + 1, position: null, photo: null, initials: 'X', playerId: null, rating: null })),
  });

  it('puts both teams on one pitch only when both formations fit', () => {
    const sides = sharedPitch([view('Ev', '4-2-3-1'), view('Dep', '3-5-2')]);

    expect(sides?.map(s => s.rows.map(r => r.length))).toEqual([[1, 4, 2, 3, 1], [1, 3, 5, 2]]);
    expect(sides?.map(s => s.view.team)).toEqual(['Ev', 'Dep']);
    expect(sharedPitch([view('Ev', '4-2-3-1'), view('Dep', null)])).toBeNull();
    expect(sharedPitch([view('Ev', '4-2-3-1'), view('Dep', '4-4-2', 10)])).toBeNull();
  });

  it('shortens names to the surname', () => {
    expect(['E. Muçi', 'N. Da Costa', 'Hulk'].map(lastName)).toEqual(['Muçi', 'Da Costa', 'Hulk']);
  });
});
