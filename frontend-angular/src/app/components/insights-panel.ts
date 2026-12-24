import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, input } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { aiScoreRows, impactRows, insightFacts, rangeView, scorerRows } from '../core/insights';
import type { ForecastResult } from '../core/types';
import { BrandLogo } from './brand-logo';

/**
 * Tahminin yanındaki ek bilgi kartları (ForecastResult.insights): yapay zekaların skoru, gol atma ihtimali, oynarsa / oynamazsa, maçın önemi, kupada yedek kadro, duran top, belirsizlik aralığı.
 * Verisi olmayan kart çıkmaz, eski tahminlerde hiçbiri yoktur. React karşılığı: frontend/src/components/Insights.tsx.
 */
@Component({
  selector: 'app-insights-panel',
  imports: [BrandLogo, NgTemplateOutlet],
  templateUrl: './insights-panel.html',
})
export class InsightsPanel {
  readonly forecast = input.required<ForecastResult>();
  protected readonly i18n = inject(I18nService);
  private readonly t = this.i18n.t.bind(this.i18n);
  protected readonly aiScores = computed(() => aiScoreRows(this.forecast(), this.t));
  /** Skorlardan biri haberden alındıysa açıklama bunu söyler. */
  protected readonly fromNews = computed(() => this.aiScores().some(r => r.url));
  protected readonly scorers = computed(() => scorerRows(this.forecast(), this.t));
  protected readonly impacts = computed(() => impactRows(this.forecast(), this.t, n => this.i18n.pct(n)));
  protected readonly facts = computed(() => insightFacts(this.forecast(), this.t, this.i18n.locale()));
  protected readonly range = computed(() => rangeView(this.forecast(), this.t));

  // Üstündeki kartlar çift sayıdaysa son kart satırda tek kalır: tam genişlik.
  protected readonly wide = computed(() => (Number(this.scorers().length > 0) + Number(this.impacts().length > 0) + this.facts().length) % 2 === 0);

  // Yüklenemeyen logo gizlenir.
  protected hide(event: Event) {
    (event.target as HTMLImageElement).hidden = true;
  }
}
