import { Component, computed, inject, input } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { goalFlash } from '../core/goal-flash';
import { liveScore } from '../core/match-status';
import type { MatchSummary } from '../core/types';

/*
 * Listedeki canlı maçın skoru değişince ekran okuyucuya haber verir (görsel gol vurgusunun sesli karşılığı). İlk yükleme okunmaz, yalnızca değişiklik. React karşılığı: ScoreAnnouncer.tsx
 */
@Component({
  selector: 'app-score-announcer',
  host: { style: 'display: contents' },
  template: `<div class="sr-only" role="status" aria-live="polite" aria-atomic="true">{{ text() }}</div>`,
})
export class ScoreAnnouncer {
  protected readonly i18n = inject(I18nService);
  readonly matches = input.required<MatchSummary[]>();
  private readonly changed = goalFlash(() => this.matches());
  protected readonly text = computed(() =>
    this.matches()
      .filter(m => this.changed().has(m.id))
      .map(m => {
        const score = liveScore(m);

        return score ? this.i18n.t('live.scoreChanged', { home: m.homeTeam, homeGoals: score[0], away: m.awayTeam, awayGoals: score[1] }) : '';
      })
      .filter(Boolean)
      .join(' '));
}