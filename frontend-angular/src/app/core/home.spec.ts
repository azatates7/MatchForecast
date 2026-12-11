import { codeValue, formatCode, isLongCode, leagueOpen, listedFavorites, titleCase } from './home';

// Doğrulama kodu alanı: ayraç kendiliğinden eklenir, API'ye yalnızca harf ve rakam gider.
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