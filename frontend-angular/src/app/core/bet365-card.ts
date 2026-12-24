import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { getBet365Odds } from './api';
import { I18nService } from './i18n/i18n.service';
import type { MessageKey } from './i18n/messages';
import { bet365Markets } from './market';
import type { Bet365Odds } from './types';

/*
 * Bet365'in maç öncesi oranları; yalnızca Admin (uç da Admin dışına 403 döner). Oran yoksa bilgi satırı, istek başarısızsa hiçbir şey gösterilmez.
 * React karşılığı: frontend/src/components/Bet365Card.tsx
 */
@Component({
  selector: 'app-bet365-card',
  template: `
    @let o = odds();
    @if (o !== undefined) {
      <section class="market">
        <h3 class="section-title">
          {{ i18n.t('bet365.title') }}
          <span class="absence-tag market-admin-tag">{{ i18n.t('bet365.adminOnly') }}</span>
        </h3>
        @if (o === null) {
          <p class="stats-note">{{ i18n.t('bet365.none') }}</p>
        } @else {
          <div class="bet365-markets">
            @for (m of markets(o); track m.key) {
              <div class="bet365-market">
                <h4>{{ i18n.t(m.key) }}</h4>
                <ul>
                  @for (x of m.options; track x.label) {
                    <li><span>{{ label(x.label) }}</span><strong>{{ text(x.odd) }}</strong></li>
                  }
                </ul>
              </div>
            }
          </div>
          @if (o.updatedAt) {
            <p class="stats-note">{{ i18n.t('bet365.updated', { time: time(o.updatedAt) }) }}</p>
          }
        }
      </section>
    }
  `,
})
export class Bet365Card {
  protected readonly i18n = inject(I18nService);
  readonly matchId = input.required<number>();
  // undefined: yükleniyor ya da alınamadı; null: bet365 oran vermedi.
  protected readonly odds = signal<Bet365Odds | null | undefined>(undefined);
  protected readonly markets = bet365Markets;

  constructor() {
    effect(onCleanup => {
      const id = this.matchId();
      untracked(() => this.odds.set(undefined));
      let cancelled = false;
      onCleanup(() => { cancelled = true; });
      getBet365Odds(id).then(o => { if (!cancelled) this.odds.set(o ?? null); }).catch(() => { /* kart gizli kalır */ });
    });
  }

  protected label(label: string): string {
    return label.length === 1 ? label : this.i18n.t(label as MessageKey);
  }

  protected text(n: number | null): string {
    return n === null ? '–' : n.toLocaleString(this.i18n.locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { dateStyle: 'short', timeStyle: 'short' });
  }
}
