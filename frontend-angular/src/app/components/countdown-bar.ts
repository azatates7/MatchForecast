import { Component, inject, input } from '@angular/core';
import type { CountdownView } from '../core/countdown';
import { I18nService } from '../core/i18n/i18n.service';

/*
 * Maça kalan süre (OSM tarzı): sol üst köşede süre rozeti, altında analizin tipini yazan renkli çubuk (ana sayfa kartında compact: tek satır). Rozet, saran karta göre konumlanır (.has-countdown). 12 saatten uzak maçta rozet, analizi hazır olmayan bugünkü maçta çubuk yoktur.
 * Süre ve aşama core/countdown.ts > countdownView'den gelir. Maç başlayınca ikisi de gösterilmez.
 * React karşılığı: frontend/src/components/CountdownBar.tsx
 */
@Component({
  selector: 'app-countdown-bar',
  host: { style: 'display: contents' },
  template: `
    @let v = view();
    @if (v.left) {
      <span [class]="'countdown-badge is-' + v.kind" role="img" [attr.aria-label]="v.label" [attr.title]="v.label">
        <svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round">
          <circle cx="12" cy="12" r="9" /><path [attr.d]="v.kind === 'lineup' ? 'm8 12.5 2.7 2.7L16 9.6' : 'M12 7v5l3 2'" />
        </svg>
        {{ v.left }}
      </span>
    }
    @if (v.text) {
      <span [class]="'countdown-bar is-' + v.kind + (compact() ? ' is-compact' : '')" [attr.title]="compact() ? v.text : v.hint ? i18n.t(v.hint) : null">{{ compact() ? v.short : v.text }}</span>
    }
  `,
})
export class CountdownBar {
  protected readonly i18n = inject(I18nService);
  readonly view = input.required<CountdownView>();
  readonly compact = input(false);
}
