import { countdownView } from './countdown';
import { messages, type MessageKey } from './i18n/messages';

const t = (key: MessageKey, params?: Record<string, string | number>) =>
  Object.entries(params ?? {}).reduce((text, [k, v]) => text.replace(`{${k}}`, String(v)), messages.tr[key] as string);
const time = (iso: string) => iso.slice(11, 16);
const kickoff = '2026-12-22T22:45:00Z';
const at = (minutes: number, lineups: Parameters<typeof countdownView>[4] = { ready: true }) => countdownView(kickoff, Date.parse(kickoff) - minutes * 60_000, t, time, lineups);

describe('countdownView', () => {
  it('says when the ready analysis will be updated', () => {
    expect(at(312)).toMatchObject({ stage: 'waiting', left: '5 sa 12 dk', label: 'Başlamasına 5 sa 12 dk', kind: 'pre', short: 'Maç öncesi analiz hazır', text: 'Maç öncesi analiz hazır · İlk 11\'lerin açıklanmasıyla (22:00) güncellenecektir' });
    expect(at(300)!.left).toBe('5 sa');
    expect(at(46)!.stage).toBe('waiting');
    expect(at(45)).toMatchObject({ stage: 'due', kind: 'pre', text: 'Maç öncesi analiz hazır · İlk 11\'ler açıklanınca güncellenecektir' });
  });

  it('says the analysis is ready with the line-ups only after it was refreshed with them', () => {
    expect(at(30, { ready: true, published: true })).toMatchObject({ stage: 'published', kind: 'pre', short: 'Maç öncesi analiz hazır' });
    expect(at(12, { ready: true, published: true, updated: true })).toMatchObject({ stage: 'official', left: '12 dk', kind: 'lineup', short: 'Kadrolu analiz hazır', text: 'Kadrolu analiz hazır' });
  });

  it('does not claim a ready analysis when there is none', () => {
    expect(at(312, { ready: false })).toMatchObject({ kind: 'none', text: 'İlk 11\'ler açıklanacak (22:00)', short: 'İlk 11\'ler açıklanacak (22:00)' });
    expect(at(30, { ready: false })!.text).toBe('İlk 11\'ler bekleniyor');
  });

  it('is hidden after kick-off and more than 12 hours before', () => {
    expect(at(0)).toBeNull();
    expect(at(12 * 60 + 1)).toBeNull();
  });
});
