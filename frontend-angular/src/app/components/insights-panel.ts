import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, input } from '@angular/core';
import { isBlankImage } from '../core/absences';
import { I18nService } from '../core/i18n/i18n.service';
import { aiScoreRows, impactRows, insightFacts, rangeView, scorerRows } from '../core/insights';
import type { ForecastResult } from '../core/types';
import { BrandLogo } from './brand-logo';

/**
 * Tahminin yanındaki ek bilgi kartları (ForecastResult.insights): yapay zekaların skoru, gol atma ihtimali, oynarsa / oynamazsa, maçın önemi, kupada yedek kadro, duran top.
 * Verisi olmayan kart çıkmaz, eski tahminlerde hiçbiri yoktur. React karşılığı: frontend/src/components/Insights.tsx.
 */
@Component({
  selector: 'app-insights-panel',
  imports: [BrandLogo, NgTemplateOutlet],
  templateUrl: './insights-panel.html',
})
export class InsightsPanel {
  protected readonly isBlankImage = isBlankImage;
  readonly forecast = input.required<ForecastResult>();
  protected readonly i18n = inject(I18nService);
  private readonly t = this.i18n.t.bind(this.i18n);
  protected readonly aiScores = computed(() => aiScoreRows(this.forecast(), this.t));
  /** Skorlardan biri haberden alındıysa açıklama bunu söyler. */
  protected readonly fromNews = computed(() => this.aiScores().some(r => r.url));
  protected readonly scorers = computed(() => scorerRows(this.forecast(), this.t));
  protected readonly impacts = computed(() => impactRows(this.forecast(), this.t, n => this.i18n.pct(n)));
  protected readonly facts = computed(() => insightFacts(this.forecast(), this.t, this.i18n.locale()));

  // Yüklenemeyen logo gizlenir.
  protected hide(event: Event) {
    (event.target as HTMLImageElement).hidden = true;
  }
}

/** Tahminin belirsizlik aralığı; sayfanın en altında durur. React karşılığı: Insights.tsx InsightRange. */
@Component({
  selector: 'app-insight-range',
  template: `
    @if (range(); as view) {
      <section class="insight insight-range">
        <h3>{{ i18n.t('insights.range.title') }}</h3>
        <p class="insight-note">{{ i18n.t('insights.range.note') }}</p>
        <ul class="insight-ranges">
          @for (r of view.rows; track r.key) {
            <li>
              <span class="insight-range-name">{{ r.name }}</span>
              <span class="insight-range-bar" aria-hidden="true">
                <i [style.left.%]="r.low" [style.width.%]="r.high - r.low"></i><b [style.left.%]="r.value"></b>
              </span>
              <strong>{{ i18n.pct(r.low) }} – {{ i18n.pct(r.high) }}</strong>
            </li>
          }
        </ul>
        <p class="insight-detail">{{ view.summary }}</p>
      </section>
    }
  `,
})
export class InsightRange {
  readonly forecast = input.required<ForecastResult>();
  protected readonly i18n = inject(I18nService);
  protected readonly range = computed(() => rangeView(this.forecast(), this.i18n.t.bind(this.i18n)));
}
