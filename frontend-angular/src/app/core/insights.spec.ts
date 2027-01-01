import { resultScores, shareScore } from './absences';
import { aiScoreRows, impactRows, insightFacts, rangeView, scorerRows } from './insights';
import { t as translate } from './i18n/i18n';
import type { MessageKey } from './i18n/messages';
import type { ForecastResult, MatchInsights } from './types';

const t = (key: MessageKey, params?: Record<string, string | number>) => translate(key, params, 'tr');
const pct = (n: number) => `%${n}`;
const EMPTY: MatchInsights = { scorers: [], impacts: [], aiScores: [], rotation: [], stakes: [], setPieces: [], range: null };
const forecast = (insights: Partial<MatchInsights> | null) => ({
  match: { homeTeam: 'Galatasaray', awayTeam: 'Göztepe', homeTeamId: 645, awayTeamId: 994 },
  outcomes: { home: 64, draw: 21, away: 15, likelyScores: [{ home: 2, away: 0, percent: 13 }] },
  insights: insights && { ...EMPTY, ...insights },
}) as unknown as ForecastResult;

describe('insights', () => {
  it('eski tahminde hiçbir kart yok', () => {
    const f = forecast(null);

    expect([aiScoreRows(f, t), scorerRows(f, t), impactRows(f, t, pct), insightFacts(f, t, 'tr-TR')]).toEqual([[], [], [], []]);
    expect(rangeView(f, t)).toBeNull();
  });

  it('sitenin skoru yapay zekalardan önce gelir; hiç yapay zeka yoksa kart çıkmaz', () => {
    const rows = aiScoreRows(forecast({ aiScores: [{ provider: 'GPT', home: 1, away: 1 }, { provider: 'Claude', home: 2, away: 1 }] }), t);

    expect(rows.map(r => `${r.name} ${r.score}`)).toEqual(['Maç Analiz 2-0', 'GPT 1-1', 'Claude 2-1']);
    expect(aiScoreRows(forecast({}), t)).toEqual([]);
  });

  it('tek başına en olası skor 1-1 olsa da her yerde favoriyle uyumlu skor yazar', () => {
    const f = forecast({ aiScores: [{ provider: 'Gemini', home: 2, away: 1 }] });
    const scores = [{ home: 1, away: 1, percent: 13 }, { home: 2, away: 1, percent: 9 }, { home: 1, away: 0, percent: 8 }];
    f.outcomes = { ...f.outcomes, home: 43, draw: 27, away: 30, likelyScores: scores };
    const view = resultScores(f, f.outcomes, scores, t, pct);

    expect(aiScoreRows(f, t)[0].score).toBe('2-1');
    expect([shareScore(f), view.main, view.top]).toEqual(['2-1', scores[1], false]);
    expect(view.rest).toEqual([scores[0], scores[2]]);
    expect(view.note).toBe('Tek başına en olası skor 1-1, ama toplamda en olası sonuç Galatasaray galibiyeti (%43); muhtemel skor bu sonuca göre seçildi.');
    expect(resultScores(f, { home: 30, draw: 40, away: 30 }, scores, t, pct)).toEqual({ main: scores[0], top: true, rest: scores.slice(1), note: null });
  });

  it('haberden alınan skorun kaynağı bağlantısıyla yazılır; web adresi olmayan yazılmaz', () => {
    const rows = aiScoreRows(forecast({
      aiScores: [
        { provider: 'GPT', home: 2, away: 1, source: 'GZT', url: 'https://www.gzt.com/haber' },
        { provider: 'Gemini', home: 1, away: 1 },
        { provider: 'Grok', home: 3, away: 1, source: 'X', url: 'javascript:alert(1)' },
        { provider: 'Kumru', home: 0, away: 3, source: 'GZT', url: 'https://www.gzt.com/haber' },
      ],
    }), t);

    expect(rows.slice(1).map(r => [r.name, r.source, r.url])).toEqual([
      ['GPT', 'Kaynak: GZT', 'https://www.gzt.com/haber'], ['Gemini', undefined, undefined], ['Grok', undefined, undefined],
      ['Kumru', 'Kaynak: GZT', 'https://www.gzt.com/haber'],
    ]);
    expect(rows[3].path).toBeTruthy();
    expect(rows[4].image).toBeTruthy();
  });

  it('oynarsa / oynamazsa oyuncunun kendi takımının kazanma ihtimalidir', () => {
    const rows = impactRows(forecast({
      impacts: [{ team: 'Göztepe', playerId: 4, player: 'Juan', contributionShare: 34, doubtful: false, with: { home: 64, draw: 21, away: 15 }, without: { home: 66, draw: 21, away: 13 } }],
    }), t, pct);

    expect([rows[0].with, rows[0].without, rows[0].detail]).toEqual([15, 13, 'Göztepe · gol ve asist payı %34']);
  });

  it('maçın önemi puan farkıyla yazılır; eski kayıtta sıra ve kalan maç, sezon başında kart yok', () => {
    const detail = (s: Partial<MatchInsights['stakes'][number]>) => {
      const [fact] = insightFacts(forecast({ stakes: [{ team: 'Göztepe', kind: 'TopPlaces', level: 'Medium', rank: 8, matchesLeft: 22, ...s }] }), t, 'tr-TR');

      return fact && `${fact.rows[0].badge}: ${fact.rows[0].detail}`;
    };

    expect(detail({ topZone: 'Europe', inTop: false, topGap: 2, leaderGap: 14, dropGap: 9 })).toBe('Avrupa yarışı: 8. sırada, Avrupa kupası bölgesinin 2 puan gerisinde');
    expect(detail({ kind: 'Title', rank: 2, leaderGap: 4 })).toBe('Şampiyonluk yarışı: 2. sırada, liderin 4 puan gerisinde');
    expect(detail({ kind: 'Title', rank: 1, leaderGap: 0 })).toBe('Şampiyonluk yarışı: 1. sırada, en yakın rakibiyle aynı puanda');
    expect(detail({ kind: 'Relegation', rank: 17, dropGap: -3, matchesLeft: 5 }))
      .toBe('Düşme hattı: 17. sırada, düşme hattında, kurtuluşa 3 puan uzakta · bu maç dahil 5 maç kaldı');
    expect(detail({ kind: 'MidTable', rank: 11, topZone: 'Promotion', topGap: 7, dropGap: 8 }))
      .toBe('Orta sıra: 11. sırada, yükselme bölgesine 7, düşme hattına 8 puan uzakta');
    expect(detail({})).toBe('Üst sıralar: 8. sırada · bu maç dahil 22 maç kaldı');
    expect(detail({ kind: 'Early' })).toBeUndefined();
  });

  it('kupa ve duran top satırları', () => {
    const facts = insightFacts(forecast({
      rotation: [{ team: 'Galatasaray', level: 'High', reasons: ['LowerLeagueOpponent', 'EuropeanNext'] }, { team: 'Göztepe', level: 'Medium', reasons: ['OfficialLineup'], rested: 2 }],
      setPieces: [{ team: 'Göztepe', cornersFor: null, cornersAgainst: null, matches: 0, penaltyGoals: 1, level: null }],
    }), t, 'tr-TR');

    expect(facts.map(x => x.key)).toEqual(['rotation', 'setPieces']);
    expect(facts[0].rows.map(r => `${r.badge}: ${r.detail}`)).toEqual(['Yüksek: Rakip alt ligden, birkaç gün sonra Avrupa maçı var', 'Orta: Resmi 11\'de 2 as oyuncu dinleniyor']);
    expect(facts[1].rows[0].detail).toBe('Korner verisi yok · bu sezon 1 penaltı golü');
  });

  it('muhtemel 11, penaltı ve gol türleri', () => {
    const facts = insightFacts(forecast({
      rotation: [{ team: 'Galatasaray', level: 'Medium', reasons: ['ProbableLineup', 'EarlyRound'], rested: 2 }],
      setPieces: [
        { team: 'Galatasaray', cornersFor: 6.8, cornersAgainst: 3.6, matches: 5, penaltyGoals: 4, level: 'High', penaltiesMissed: 1, goalTypes: { matches: 17, foot: 22, header: 6, penalty: 4 } },
        { team: 'Göztepe', cornersFor: null, cornersAgainst: null, matches: 0, penaltyGoals: 0, level: null, penaltiesMissed: 0, goalTypes: null },
        { team: 'Samsunspor', cornersFor: null, cornersAgainst: null, matches: 0, penaltyGoals: null, level: null, penaltiesMissed: null, goalTypes: null },
      ],
    }), t, 'tr-TR');

    expect(facts[0].rows[0].detail).toBe('Muhtemel 11\'de 2 as oyuncu yok, kupada erken tur');
    expect(facts[1].rows[0].detail).toContain('bu sezon 5 penaltı kullandı, 4 gol · ligde 17 maçta 32 gol attı: 6 kafayla, 22 ayakla, 4 penaltıdan');
    expect(facts[1].rows[1].detail).toBe('Korner verisi yok · bu sezon penaltı kullanmadı');
    expect(facts[1].rows[2].detail).toBe('Korner verisi yok');
  });

  it('belirsizlik aralığı nedenleriyle', () => {
    const view = rangeView(forecast({ range: { low: { home: 55, draw: 18, away: 11 }, high: { home: 71, draw: 25, away: 22 }, level: 'Medium', reasons: ['NoOfficialLineup'] } }), t);

    expect(view?.summary).toBe('Belirsizlik orta: resmi 11 açıklanmadı');
    expect(view?.rows[0]).toEqual({ key: 'home', name: 'Galatasaray', value: 64, low: 55, high: 71 });
  });
});
