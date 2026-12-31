import { Component, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { adminHash } from '../core/admin-view';
import { checkFootballGap, getFootballGap, getFootballSource, updateFootballSource } from '../core/api';
import type { FootballGap, FootballSource, FootballSourceName } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';

type Selection = Pick<FootballSource, 'matches' | 'players' | 'odds'>;

/*
 * Veri kaynağı sekmesi (app-settings.manage): futbol verisi API-Football'dan mı Bzzoiro'dan mı gelsin; maçlar, oyuncular ve oranlar ayrı seçilir.
 * API, Bzzoiro anahtarını kaydetmeden önce dener; kabul edilmezse seçim değişmez ve form eski haline dokunmaz.
 * React'te karşılığı yok: ayar v1'dedir, v2 aynı seçimi v1 üzerinden kullanır.
 */
@Component({
  selector: 'app-source-tab',
  templateUrl: './admin-source-tab.html',
})
export class SourceTab {
  protected readonly i18n = inject(I18nService);
  // İstek sayıları, hatalar ve son istekler AI kullanımı sekmesindedir.
  protected readonly usageLink = adminHash('usage');
  protected readonly current = signal<FootballSource | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly selection = signal<Selection>({ matches: 'ApiFootball', players: 'ApiFootball', odds: 'ApiFootball' });
  protected readonly key = signal('');
  protected readonly action = signal<ActionState>(idle());

  // Bzzoiro'da olmayan seçili takım maçları; kaynak değişince yeniden okunur.
  protected readonly gap = signal<FootballGap | null>(null);
  protected readonly gapAction = signal<ActionState>(idle());
  // Geç gelen eski durum, sonra başlatılan kontrolün sonucunu ezmesin.
  private gapSeq = 0;

  protected readonly sources: readonly { name: FootballSourceName; label: string }[] = [
    { name: 'ApiFootball', label: 'API-Football' },
    { name: 'Bzzoiro', label: 'Bzzoiro' },
  ];
  protected readonly groups = [
    { key: 'matches', label: 'source.matches', hint: 'source.matchesHint' },
    { key: 'players', label: 'source.players', hint: 'source.playersHint' },
    { key: 'odds', label: 'source.odds', hint: 'source.oddsHint' },
  ] as const;

  constructor() {
    getFootballSource().then(s => this.show(s)).catch((e: Error) => this.loadError.set(e.message));
  }

  protected select(group: keyof Selection, source: FootballSourceName) {
    this.selection.update(s => ({ ...s, [group]: source }));
  }

  protected selectAll(source: FootballSourceName) {
    this.selection.set({ matches: source, players: source, odds: source });
  }

  protected async save(event: Event) {
    event.preventDefault();
    if (!window.confirm(this.i18n.t('source.confirm')))
      return;

    await runAction(this.action, async () => {
      this.show(await updateFootballSource({ ...this.selection(), bzzoiroKey: this.key().trim() || null }));
      this.key.set('');
    }, this.i18n.t('source.saved'));
  }

  protected async checkGap() {
    this.gapSeq++;
    await runAction(this.gapAction, async () => this.gap.set(await checkFootballGap()), this.i18n.t('source.gap.done'));
  }

  protected yesNo(value: boolean): string {
    return this.i18n.t(value ? 'source.gap.yes' : 'source.gap.no');
  }

  protected day(date: string): string {
    return new Date(`${date}T00:00:00`).toLocaleDateString(this.i18n.locale(), { day: 'numeric', month: 'long' });
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  private show(source: FootballSource) {
    this.current.set(source);
    this.selection.set({ matches: source.matches, players: source.players, odds: source.odds });
    this.loadGap();
  }

  // Okunamazsa bölüm görünmez; sekmenin geri kalanı çalışır. Süren kontrol zaten güncel durumu getirir.
  private loadGap() {
    if (this.gapAction().busy)
      return;

    const seq = ++this.gapSeq;
    const done = (g: FootballGap | null) => seq === this.gapSeq && this.gap.set(g);
    getFootballGap().then(done, () => done(null));
  }
}
