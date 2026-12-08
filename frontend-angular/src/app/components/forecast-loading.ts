import { Component, DestroyRef, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { LOADING_STEPS, loadingStepIndex, type LoadingStep } from '../core/absences';

/*
 * Analiz sürerken (henüz tahmin yokken): tipik sürelere göre ilerleyen adımlar ve tahmin sayfasının iskeleti. Gerçek ilerleme
 * değil (backend tek istekte döner); adım, bileşen açıldığından beri geçen süreye göre seçilir.
 * React karşılığı: frontend/src/components/ForecastPanel.tsx içindeki ForecastLoading
 */
@Component({
  selector: 'app-forecast-loading',
  template: `
    <section class="loading-card" aria-busy="true">
      <h3 class="section-title">{{ i18n.t('loading.title') }}</h3>
      <p class="note">{{ i18n.t('loading.note') }}</p>
      <ol class="loading-steps" aria-live="polite">
        @for (step of steps; track step.key; let i = $index) {
          <li class="loading-step" [class.is-done]="i < active()" [class.is-active]="i === active()">
            {{ label(step.key) }}
          </li>
        }
      </ol>
      <div class="skeleton" aria-hidden="true">
        <span></span><span></span><span></span><span class="skeleton-bar"></span><span class="skeleton-pick"></span><span class="skeleton-pick"></span>
      </div>
    </section>
  `,
})
export class ForecastLoading {
  protected readonly i18n = inject(I18nService);
  protected readonly steps = LOADING_STEPS;
  protected readonly active = signal(0);

  constructor() {
    const start = Date.now();
    const timer = setInterval(() => this.active.set(loadingStepIndex(Date.now() - start)), 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  protected label(key: LoadingStep): string {
    return this.i18n.t(`loading.step.${key}`);
  }
}