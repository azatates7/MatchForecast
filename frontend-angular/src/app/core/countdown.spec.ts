import { countdownView } from './countdown';
import { messages, type MessageKey } from './i18n/messages';

const t = (key: MessageKey, params?: Record<string, string | number>) =>
  Object.entries(params ?? {}).reduce((text, [k, v]) => text.replace(`{${k}}`, String(v)), messages.tr[key] as string);
const time = (iso: string) => iso.slice(11, 16);
const kickoff = '2026-12-22T22:45:00Z';
const at = (minutes: number, lineups: Parameters<typeof countdownView>[4] = {}) => countdownView(kickoff, Date.parse(kickoff) - minutes * 60_000, t, time, lineups);

describe('countdownView', () => {
  it('moves from waiting to due at 45 minutes, where the line-up mark is', () => {
    expect(at(312)).toMatchObject({ stage: 'waiting', left: '5 sa 12 dk', label: 'Başlamasına 5 sa 12 dk', text: 'Resmi 11 22:00 civarı' });
    expect(at(300)!.left).toBe('5 sa');
    expect(at(46)!.percent).toBeLessThanOrEqual(75);
    expect(at(45)).toMatchObject({ stage: 'due', percent: 75, text: 'Resmi 11 bekleniyor' });
    expect(at(10)!.percent).toBeGreaterThan(75);
  });

  it('is full only when the forecast was refreshed with the line-ups', () => {
    expect(at(30, { published: true })).toMatchObject({ stage: 'published', text: 'Resmi 11 açıklandı' });
    expect(at(12, { published: true, updatedAt: '2026-12-22T22:30:00Z' })).toMatchObject({ stage: 'official', percent: 100, left: '12 dk', text: 'Resmi 11 ile güncellendi 22:30' });
    expect(at(12, { updatedAt: true })!.text).toBe('Resmi 11 ile güncellendi');
  });

  it('is hidden after kick-off and more than 12 hours before', () => {
    expect(at(0)).toBeNull();
    expect(at(12 * 60 + 1)).toBeNull();
  });
});
