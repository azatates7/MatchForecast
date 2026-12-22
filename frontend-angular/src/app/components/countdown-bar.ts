import { Component, inject, input } from '@angular/core';
import type { CountdownView } from '../core/countdown';
import { I18nService } from '../core/i18n/i18n.service';

/*
 * Maça kalan süre (OSM tarzı): sol üst köşede süre rozeti, altında resmi 11 aşamasını yazan ilerleme çubuğu. Rozet, saran karta göre konumlanır (.has-countdown).
 * Süre ve aşama core/countdown.ts > countdownView'den gelir. steps verilirse (maç başlığı) çubuğun altında analiz / resmi 11 / başlangıç saatleri de yazar.
 * React karşılığı: frontend/src/components/CountdownBar.tsx
 */
@Component({
  selector: 'app-countdown-bar',
  host: { style: 'display: contents' },
  template: `
    @let v = view();
    <span [class]="'countdown-badge is-' + v.stage" role="img" [attr.aria-label]="v.label" [title]="v.label">
      <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
        <circle cx="12" cy="12" r="9" /><path [attr.d]="v.stage === 'official' ? 'm8 12.5 2.7 2.7L16 9.6' : 'M12 7v5l3 2'" />
      </svg>
      {{ v.left }}
    </span>
    <span [class]="'countdown-bar is-' + v.stage" [title]="i18n.t(v.hint)">
      <span class="countdown-fill" [style.width.%]="v.percent"></span>
      @if (v.stage !== 'official') {
        <span class="countdown-mark"></span>
      }
      <span class="countdown-text">{{ v.text }}</span>
    </span>
    @if (steps(); as s) {
      <span class="countdown-steps">
        <span>{{ i18n.t('countdown.step.analysis') }}{{ s.analysis ? ' ' + s.analysis : '' }}</span>
        <span>{{ i18n.t('countdown.step.lineups') }} {{ s.lineups }}</span>
        <span>{{ i18n.t('countdown.step.kickoff') }} {{ s.kickoff }}</span>
      </span>
    }
  `,
})
export class CountdownBar {
  protected readonly i18n = inject(I18nService);
  readonly view = input.required<CountdownView>();
  readonly steps = input<{ analysis: string | null; lineups: string; kickoff: string } | null>(null);
}
