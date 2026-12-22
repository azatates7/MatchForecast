import type { FeaturedOutcome, MatchSummary } from './types';
import { codeRest, codeValue, confidenceGap, featuredCards, formatCode, iosBrowser, isLongCode, leagueOpen, listedFavorites, shownUserName, titleCase } from './home';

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