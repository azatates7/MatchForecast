import { countdownView } from './countdown';
import { messages, type MessageKey } from './i18n/messages';

const t = (key: MessageKey, params?: Record<string, string | number>) =>
  Object.entries(params ?? {}).reduce((text, [k, v]) => text.replace(`{${k}}`, String(v)), messages.tr[key] as string);
const kickoff = '2026-12-22T22:45:00Z';
const at = (minutes: number, lineups: Parameters<typeof countdownView>[3] = { ready: true }) => countdownView(kickoff, Date.parse(kickoff) - minutes * 60_000, t, lineups);

describe('countdownView', () => {
  it('says when the ready analysis will be updated', () => {
    expect(at(312)).toMatchObject({ stage: 'waiting', left: '5 sa 12 dk', label: 'Başlamasına 5 sa 12 dk', kind: 'pre', short: 'Maç öncesi analiz hazır', text: 'Maç öncesi analiz hazır · İlk 11\'lerin açıklanmasıyla güncellenecektir' });
    expect(at(300)!.left).toBe('5 sa');
    expect(at(46)!.stage).toBe('waiting');
    expect(at(45)).toMatchObject({ stage: 'due', kind: 'pre', text: 'Maç öncesi analiz hazır · İlk 11\'ler açıklanınca güncellenecektir' });
  });

  it('says the analysis is ready with the line-ups only after it was refreshed with them', () => {
    expect(at(30, { ready: true, published: true })).toMatchObject({ stage: 'published', kind: 'pre', short: 'Maç öncesi analiz hazır' });
    expect(at(12, { ready: true, published: true, updated: true })).toMatchObject({ stage: 'official', left: '12 dk', kind: 'lineup', short: 'Kadrolu analiz hazır', text: 'Kadrolu analiz hazır' });
  });

  it('shows no bar for a match today without an analysis, and points to the match day for later days', () => {
    const noon = new Date(2026, 11, 22, 12).getTime();
    const view = (day: number, hour: number, state = {}) => countdownView(new Date(2026, 11, day, hour).toISOString(), noon, t, { ready: false, ...state });

    expect(view(22, 20)).toMatchObject({ kind: 'none', left: '8 sa', text: null });
    expect(view(23, 20)).toMatchObject({ kind: 'none', left: null, text: 'Analizler maç günü hazır olacaktır' });
    expect(view(22, 20, { published: true })!.text).toBeNull();
    expect(view(23, 20, { loading: true })).toBeNull();
  });

  it('is hidden after kick-off and has no badge more than 12 hours before', () => {
    expect(at(0)).toBeNull();
    expect(at(12 * 60 + 1)).toMatchObject({ kind: 'pre', left: null, short: 'Maç öncesi analiz hazır', text: 'Maç öncesi analiz hazır · İlk 11\'lerin açıklanmasıyla güncellenecektir' });
  });
});
