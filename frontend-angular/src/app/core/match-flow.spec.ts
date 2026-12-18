import { commentary, filterCommentary, flowMarkers, lineupAt } from './match-flow';
import { t } from './i18n/i18n';
import type { MatchEvent, MatchSummary } from './types';
import type { LineupView } from './absences';

// Anlatım ve maç akışı yalnızca olaylardan üretilir: cümle golün skora etkisine göre, saha seçili olaya kadarki değişikliklerle.
const tr = (key: Parameters<typeof t>[0], params?: Parameters<typeof t>[1]) => t(key, params, 'tr');
const match = {
  id: 1, kickoff: '2026-12-17T19:00:00+03:00', league: 'Süper Lig', country: 'Turkey', homeTeam: 'Samsunspor', awayTeam: 'Konyaspor',
  status: 'FT', homeGoals: 1, awayGoals: 2, halftimeHome: 0, halftimeAway: 1,
} as MatchSummary;
const ev = (minute: number, side: 'home' | 'away', type: MatchEvent['type'], player: string, playerId: number, extra: Partial<MatchEvent> = {}): MatchEvent =>
  ({ minute, extra: null, side, type, player, playerId, related: null, relatedId: null, detail: null, score: null, ...extra });
const events: MatchEvent[] = [
  ev(10, 'away', 'Goal', 'M. Kaya', 9, { score: '0-1', related: 'D. Arslan', relatedId: 11 }),
  ev(46, 'home', 'Substitution', 'Z. Kılıç', 17, { related: 'T. Avcı', relatedId: 7 }),
  ev(60, 'home', 'Goal', 'Z. Kılıç', 17, { score: '1-1' }),
  ev(70, 'away', 'RedCard', 'Y. Bal', 5),
  ev(85, 'away', 'Goal', 'M. Kaya', 9, { score: '1-2' }),
];

describe('commentary', () => {
  it('writes event sentences newest first between kick-off, half-time and full-time lines', () => {
    const items = commentary(match, events, tr);
    const text = items.map(i => (i.kind === 'divider' ? i.text : i.parts.map(p => ('text' in p ? p.text : p.player)).join('')));

    expect(text).toEqual([
      'Maç sona erdi: Samsunspor 1-2 Konyaspor.',
      'Gol! Konyaspor öne geçiyor: M. Kaya. Skor 1-2.',
      'Kırmızı kart! Y. Bal oyundan atıldı; Konyaspor 10 kişi kaldı.',
      'Gol! Samsunspor eşitliği yakalıyor: Z. Kılıç. Skor 1-1.',
      'Oyuncu değişikliği, Samsunspor: Z. Kılıç oyuna girdi, T. Avcı oyundan çıktı.',
      'İlk yarı sona erdi: Samsunspor 0-1 Konyaspor.',
      'Gol! İlk gol Konyaspor tarafından geliyor, ağları sarsan M. Kaya. Skor 0-1. Asist: D. Arslan.',
      'Maç başladı: Samsunspor – Konyaspor.',
    ]);
    expect(filterCommentary(items, 'goals').filter(i => i.kind === 'event')).toHaveLength(3);
  });
});

describe('match flow', () => {
  it('stacks nearby markers on the same side and applies substitutions and red cards up to the selected event', () => {
    const near = [ev(40, 'away', 'Var', 'M. Kaya', 9), ev(41, 'away', 'Goal', 'M. Kaya', 9, { score: '0-1' }), ev(41, 'home', 'YellowCard', 'K. Şahin', 4)];
    expect(flowMarkers(match, near).map(m => m.level)).toEqual([0, 1, 0]);

    const player = (number: number, name: string) => ({ name, number, position: null, photo: null, initials: '', playerId: number });
    const home: LineupView = {
      team: 'Samsunspor', formation: '4-4-2', kind: 'Official',
      players: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11].map(n => player(n, n === 7 ? 'T. Avcı' : `P${n}`)),
      substitutes: [player(17, 'Z. Kılıç')],
    };

    expect(lineupAt(home, 'home', events, 0)!.some(p => p.name === 'T. Avcı')).toBe(true);
    const after = lineupAt(home, 'home', events, 1)!;
    expect(after.find(p => p.playerId === 17)).toMatchObject({ name: 'Z. Kılıç', number: 17, subbedIn: true });
    expect(after.some(p => p.name === 'T. Avcı')).toBe(false);
    expect(lineupAt({ ...home, formation: null }, 'home', events, 1)).toBeNull();
  });
});