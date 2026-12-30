import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { getMarketOdds } from './api';
import { I18nService } from './i18n/i18n.service';
import { isDivergent, marketGroups, widestGap, type MarketOption } from './market';
import type { ForecastResult, MarketOdds } from './types';

/*
 * Piyasa oranları: bahis şirketlerinin ortalama oranı, piyasa olasılığı ve tahminimiz. Oran yoksa bilgi satırı; istek başarısızsa tahminle saklanan ortalamalar, onlar da yoksa hiçbir şey gösterilmez.
 * React karşılığı: frontend/src/components/MarketCard.tsx
 */
@Component({
  selector: 'app-market-card',
  template: `
    @if (odds() !== undefined || groups().length > 0) {
      <section class="market">
        <h3 class="section-title">{{ i18n.t('market.title') }}</h3>
        <p class="stats-note">{{ groups().length > 0 && bookmakers() ? (bookmakers()! > 1 ? i18n.t('market.average', { n: bookmakers()! }) : i18n.t('market.averageOnly')) + ' · ' : '' }}{{ i18n.t('market.note') }}</p>
        @if (groups().length === 0) {
          <p class="stats-note">{{ i18n.t('market.none') }}</p>
        } @else {
          <div class="market-groups">
            @for (g of groups(); track g.key) {
              <div class="market-group">
                <h4>{{ i18n.t(g.key) }}</h4>
                <ul>
                  @for (x of g.options; track x.label) {
                    <li [class.is-divergent]="isDivergent(x)">
                      <span>{{ label(x) }}</span>
                      <strong>{{ text(x.odd) }}</strong>
                      @if (x.move; as m) {
                        <small class="odds-move" [class.is-down]="m.to < m.from" [class.is-up]="m.to >= m.from" [title]="i18n.t('market.movementHint', { time: clock(m.fromAt) })">
                          {{ text(m.from) }} {{ m.to < m.from ? '▼' : '▲' }}
                        </small>
                      }
                      @if (x.market !== null) {
                        <small>{{ i18n.t('market.prob', { p: i18n.pct(x.market) }) }}</small>
                      }
                      @if (x.ours !== null) {
                        <b>{{ i18n.t('market.ours', { p: i18n.pct(x.ours) }) }}</b>
                      }
                    </li>
                  }
                </ul>
              </div>
            }
          </div>
          @if (gapText(); as gap) {
            <p class="market-gap">{{ gap }}</p>
          }
          <p class="stats-note">{{ i18n.t('market.source') }}{{ odds()?.updatedAt ? ' ' + i18n.t('market.updated', { time: time(odds()!.updatedAt!) }) : '' }}</p>
        }
      </section>
    }
  `,
})
export class MarketCard {
  protected readonly i18n = inject(I18nService);
  readonly forecast = input.required<ForecastResult>();
  // undefined: yükleniyor ya da alınamadı; null: bu maça oran yok.
  protected readonly odds = signal<MarketOdds | null | undefined>(undefined);
  protected readonly groups = computed(() => marketGroups(this.forecast(), this.odds()));
  protected readonly bookmakers = computed(() => this.odds()?.bookmakers ?? this.forecast().market?.bookmakers);
  protected readonly isDivergent = isDivergent;
  protected readonly gapText = computed(() => {
    const gap = widestGap(this.groups());

    return gap && this.i18n.t(gap.diff > 0 ? 'market.gapHigher' : 'market.gapLower', { market: this.i18n.t(gap.group.key), option: this.label(gap.option), n: Math.abs(gap.diff) });
  });
  private readonly id = computed(() => this.forecast().match.id);
  private readonly generatedAt = computed(() => this.forecast().generatedAt);

  constructor() {
    effect(onCleanup => {
      const id = this.id();
      this.generatedAt(); // Tahmin yenilenince (resmi 11 sonrası) oranlar da yeniden okunur.
      untracked(() => this.odds.set(undefined));
      let cancelled = false;
      onCleanup(() => { cancelled = true; });
      getMarketOdds(id).then(o => { if (!cancelled) this.odds.set(o ?? null); }).catch(() => { /* saklanan ortalamalar kalır */ });
    });
  }

  protected label(x: MarketOption): string {
    return x.label.length === 1 ? x.label : this.i18n.t(x.label as 'market.over');
  }

  protected text(n: number | null): string {
    return n === null ? '–' : n.toLocaleString(this.i18n.locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  protected clock(iso: string): string {
    return new Date(iso).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { dateStyle: 'short', timeStyle: 'short' });
  }
}
