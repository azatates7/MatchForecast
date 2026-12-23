import type { FeaturedOutcome, MatchSummary, Prediction } from './types';
import { activeTab, codeCaretStep, codeComplete, codeRest, codeValue, confidenceGap, editCode, featuredCards, formatCode, iosBrowser, isLongCode, leagueOpen, listedFavorites, pickGroups, shownUserName, strongestPicks, titleCase } from './home';
import { leagueText } from './absences';
import type { Lang } from './i18n/i18n';
import { messages } from './i18n/messages';

// Doğrulama kodu alanı: ayraç kendiliğinden eklenir, API'ye yalnızca harf ve rakam gider.
describe('codeRest', () => {
  const rest = (code: string) => codeRest(code).replaceAll('\u00a0', '_');

  it('keeps the dashes visible while empty and fills the slots as characters arrive', () => {
    expect(rest('')).toBe('_–_–_–_–_–_');
    expect(rest('2')).toBe('–_–_–_–_–_');
    expect(rest('1–2–3–4–5–6')).toBe('');
    expect(rest('A–B')).toBe('–_–_–_–_–_–_'); // 8 karakterlik kurtarma kodu
  });
});

describe('editCode', () => {
  it('moves the caret to the next empty box', () => {
    expect(editCode('3', 1, '')).toEqual({ code: '3–', caret: 2 });
    expect(editCode('3–7', 3, '3–')).toEqual({ code: '3–7–', caret: 4 });
    expect(editCode('1–2–3–4–5–6', 11, '1–2–3–4–5–')).toEqual({ code: '1–2–3–4–5–6', caret: 11 });
    expect(codeRest('3–7–').replaceAll('\u00a0', '_')).toBe('_–_–_–_');
  });

  it('deletes the digit when its separator is deleted', () => {
    expect(editCode('3–7', 3, '3–7–')).toEqual({ code: '3–', caret: 2 });
    expect(editCode('3', 1, '3–')).toEqual({ code: '', caret: 0 });
    expect(editCode('1–2–3–4–5–', 10, '1–2–3–4–5–6')).toEqual({ code: '1–2–3–4–5–', caret: 10 });
    expect(editCode('12–3–', 1, '1–2–3–', false, true)).toEqual({ code: '1–3–', caret: 2 });
  });

  it('replaces the next digit when the code is full, accepts paste and recovery codes', () => {
    expect(editCode('1–2–93–4–5–6', 5, '1–2–3–4–5–6')).toEqual({ code: '1–2–9–4–5–6', caret: 6 });
    expect(editCode('123 456', 7, '')).toEqual({ code: '1–2–3–4–5–6', caret: 11 });
    expect(editCode('abcd-efgh', 9, '').code).toBe('A–B–C–D–E–F–G–H');
  });

  it('hides the caret only for a complete code and steps over separators', () => {
    expect([codeComplete('1–2–3–4–5–6'), codeComplete('1–2–3–4–5–'), codeComplete('A–B–C–D–E–F–')]).toEqual([true, false, false]);
    expect([codeCaretStep(11, 11, -1), codeCaretStep(10, 11, -1), codeCaretStep(10, 11, 1), codeCaretStep(0, 11, -1)]).toEqual([10, 8, 11, 0]);
  });
});

describe('formatCode', () => {
  it('puts a separator between every character of a 6-digit or recovery code', () => {
    expect(formatCode('1')).toBe('1');
    expect(formatCode('111')).toBe('1–1–1');
    expect(formatCode('123456789')).toBe('1–2–3–4–5–6');
    expect(formatCode('abcd-efgh')).toBe('A–B–C–D–E–F–G–H');
    expect(formatCode('1–2–3–')).toBe('1–2–3');
    expect(formatCode('12a3 456', true)).toBe('1–2–3–4–5–6');
  });

  it('sends only letters and digits and marks recovery codes as long', () => {
    expect(codeValue('1–2–3–4–5–6')).toBe('123456');
    expect(codeValue('A–B–C–D–E–F–G–H')).toBe('ABCDEFGH');
    expect(isLongCode('1–2–3–4–5–6')).toBe(false);
    expect(isLongCode('A–B–C–D–E–F–G')).toBe(true);
  });
});

describe('leagueOpen', () => {
  const leagues = ['Turkey / Süper Lig', 'Spain / La Liga'];

  it('opens every league when no favourite league is in the list', () => {
    const favorites = listedFavorites(['England / Premier League'], leagues);

    expect(favorites).toEqual([]);
    expect(leagues.every(l => leagueOpen(l, favorites, new Set()))).toBe(true);
    expect(leagueOpen('Spain / La Liga', favorites, new Set(['Spain / La Liga']))).toBe(false);
  });

  it('opens only listed favourites when one is in the list', () => {
    const favorites = listedFavorites(['Spain / La Liga', 'England / Premier League'], leagues);

    expect(leagueOpen('Spain / La Liga', favorites, new Set())).toBe(true);
    expect(leagueOpen('Turkey / Süper Lig', favorites, new Set())).toBe(false);
  });
});

describe('titleCase', () => {
  it('capitalises every word for the severe weather badge', () => {
    expect(titleCase('aşırı soğuk', 'tr')).toBe('Aşırı Soğuk');
    expect(titleCase('sert rüzgâr, yoğun yağmur', 'tr')).toBe('Sert Rüzgâr, Yoğun Yağmur');
    expect(titleCase('ıslak zemin, iç saha', 'tr')).toBe('Islak Zemin, İç Saha');
    expect(titleCase('extreme cold', 'en')).toBe('Extreme Cold');
  });
});

describe('iosBrowser', () => {
  const iphone = (os: string, tail: string) => `Mozilla/5.0 (iPhone; CPU iPhone OS ${os} like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) ${tail}`;

  it('tells Safari, Chrome and menu-based browsers apart on iPhone / iPad', () => {
    expect(iosBrowser(iphone('17_5', 'Version/17.5 Mobile/15E148 Safari/604.1'))).toBe('safari');
    expect(iosBrowser(iphone('17_5', 'CriOS/131.0 Mobile/15E148 Safari/604.1'))).toBe('chrome');
    expect(iosBrowser(iphone('17_5', 'FxiOS/133.0 Mobile/15E148 Safari/605.1.15'))).toBe('menu');
    expect(iosBrowser(iphone('17_5', 'EdgiOS/131.0 Version/17.0 Mobile/15E148 Safari/604.1'))).toBe('menu');
    expect(iosBrowser('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15', 5)).toBe('safari');
  });

  it('hides the hint for third-party browsers before iOS 16.4 and outside iOS', () => {
    expect(iosBrowser(iphone('16_3', 'CriOS/110.0 Mobile/15E148 Safari/604.1'))).toBeNull();
    expect(iosBrowser(iphone('16_3', 'Version/16.3 Mobile/15E148 Safari/604.1'))).toBe('safari');
    expect(iosBrowser('Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Mobile Safari/537.36')).toBeNull();
    expect(iosBrowser('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15', 0)).toBeNull();
  });
});

describe('shownUserName', () => {
  it('shows the guest account in the interface language', () => {
    expect(shownUserName({ roles: ['Guest'], displayName: 'Misafir Kullanıcı', userName: 'misafir' }, 'Guest User')).toBe('Guest User');
    expect(shownUserName({ roles: ['User'], displayName: 'Azat Ateş', userName: 'azat' }, 'Guest User')).toBe('Azat Ateş');
    expect(shownUserName({ roles: ['User'], displayName: null, userName: 'azat' }, 'Guest User')).toBe('azat');
  });
});

describe('confidenceGap', () => {
  it('gives hit rate minus confidence and colours gaps of 5 points or more', () => {
    expect(confidenceGap(75.9, 74.6)).toEqual({ gap: 1.3, cls: '' });
    expect(confidenceGap(40, 49.2)).toEqual({ gap: -9.2, cls: 'acc-neg' });
    expect(confidenceGap(70, 62)).toEqual({ gap: 8, cls: 'acc-pos' });
    expect(confidenceGap(null, 60)).toBeNull();
  });
});
// Öne çıkan kartlar: 60. dakikayı geçen ya da kesilen maç skoruyla kalır; yalnızca biten ve ertelenen / iptal edilen maç düşer.
describe('featuredCards', () => {
  const kickoff = '2026-12-19T17:00:00Z';
  const now = Date.parse(kickoff) + 100 * 60_000;
  const match = (id: number, status: string, elapsed: number | null): MatchSummary =>
    ({ id, kickoff, league: 'Serie A', country: 'Italy', homeTeam: `H${id}`, awayTeam: `A${id}`, status, elapsed, homeGoals: 1, awayGoals: 0 });
  const outcome = (fixtureId: number): FeaturedOutcome =>
    ({ fixtureId, home: 50, draw: 25, away: 25, broadcast: null, importance: 50, popular: false });

  it('keeps live matches after the 60th minute and drops finished or postponed ones', () => {
    const matches = [match(1, '2H', 75), match(2, 'ET', 95), match(3, 'SUSP', 70), match(4, 'FT', 90), match(5, 'PST', null), match(6, 'CANC', null), match(7, 'ABD', 50)];

    const cards = featuredCards(matches, matches.map(m => outcome(m.id)), now);

    expect(cards.map(c => c.match.id)).toEqual([1, 2, 3]);
    expect(cards[0].score).toEqual([1, 0]);
  });
});

describe('strongest pick, pick groups and bottom menu', () => {
  const now = Date.parse('2026-12-19T12:00:00Z');
  const match = (id: number, minutes: number, status = 'NS'): MatchSummary =>
    ({ id, kickoff: new Date(now + minutes * 60_000).toISOString(), league: 'Serie A', country: 'Italy', homeTeam: `H${id}`, awayTeam: `A${id}`, status, elapsed: null });
  const outcome = (fixtureId: number, confidence: number | null, popular = false): FeaturedOutcome =>
    ({ fixtureId, home: 50, draw: 25, away: 25, broadcast: null, importance: 50, popular, topPick: confidence === null ? null : { label: { tr: 'KG Var', en: 'BTTS' }, confidence } });
  const matches = [match(1, 30), match(2, 300), match(3, -30, '1H'), match(4, -200, 'FT'), match(5, 60)];
  const outcomes = [outcome(1, 70), outcome(2, 78), outcome(3, 90), outcome(4, 95), outcome(5, null)];

  it('picks the highest confidence among matches that have not started', () => {
    expect(strongestPicks(matches, outcomes, now).map(p => p.match.id)).toEqual([2, 1]);
    expect(strongestPicks(matches, [outcome(1, 70), outcome(2, 70, true)], now)[0].match.id).toBe(2);
    const many = [1, 2, 5, 6].map(id => match(id, id * 10));
    expect(strongestPicks(many, many.map(m => outcome(m.id, 60 + m.id)), now).map(p => p.match.id)).toEqual([6, 5, 2]);
    expect(strongestPicks(matches, [outcome(3, 90), outcome(5, null)], now)).toEqual([]);
  });

  it('groups predictions with the strongest group first', () => {
    const p = (rank: number, market: string): Prediction => ({ rank, market, selection: 'x', confidence: 80 - rank, label: { tr: '', en: '' }, reasoning: { tr: '', en: '' } });

    expect(pickGroups([p(1, 'Double Chance'), p(2, 'Goals Over/Under'), p(3, 'Yellow Cards Over/Under')]).map(g => [g.key, g.items.map(i => i.rank)]))
      .toEqual([['other', [1, 3]], ['goals', [2]]]);
    expect(pickGroups([])).toEqual([]);
  });

  it('marks the visible tab of the bottom menu', () => {
    const base = { ask: false, list: false, favorites: false, account: false, admin: false, match: false };

    expect(activeTab(base)).toBe('home');
    expect(activeTab({ ...base, list: true, match: true })).toBe('matches');
    expect(activeTab({ ...base, list: true, favorites: true })).toBe('favorites');
    expect(activeTab({ ...base, match: true })).toBeNull();
    expect(activeTab({ ...base, admin: true })).toBeNull();
  });
});

describe('league name', () => {
  const name = (lang: Lang, league: string, country?: string) => leagueText(league, key => messages[lang][key] ?? messages.tr[key], country);

  it('translates only the Turkish Cup', () => {
    expect((['tr', 'en', 'de'] as const).map(l => name(l, 'Türkiye Kupası'))).toEqual(['Türkiye Kupası', 'Turkish Cup', 'Türkischer Pokal']);
    expect(name('en', 'Cup', 'Turkey')).toBe('Turkish Cup');
    expect(name('en', 'Cup', 'England')).toBe('Cup');
    expect(name('de', 'Turkey / Cup')).toBe('Turkey / Türkischer Pokal');
    expect(name('en', 'Süper Lig', 'Turkey')).toBe('Süper Lig');
  });
});
