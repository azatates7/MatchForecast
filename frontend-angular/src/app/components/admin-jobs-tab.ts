import { Component, DestroyRef, effect, inject, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getDailyForecastJob, runDailyForecastJob, updateDailyForecastSchedule } from '../core/api';
import type { DailyForecastJobStatus } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';

// İş sürerken ilerleme bu aralıkla yeniden okunur.
const POLL_MS = 5000;

/*
 * Zamanlanmış işler sekmesi (jobs.manage; Admin örtük olarak sahip): gece maç analizi (DailyForecastJob, Hangfire).
 * Zamanlama, sonraki çalışma, süren çalışmanın ilerlemesi ve son çalışmanın özeti gösterilir.
 * "Şimdi çalıştır": günün Süper Lig + popüler maçlarının ✓'ini kaldırır ve tahminlerini yeniden üretir.
 * Çalışma saati buradan değiştirilir (Hangfire'da hemen, app_settings'te kalıcı).
 * Asıl yetki kontrolü API'dedir (GET/POST /api/admin/jobs/daily-forecasts).
 * React karşılığı: frontend/src/components/admin/JobsTab.tsx
 */
@Component({
  selector: 'app-jobs-tab',
  templateUrl: './admin-jobs-tab.html',
})
export class JobsTab {
  protected readonly i18n = inject(I18nService);

  protected readonly status = signal<DailyForecastJobStatus | null>(null);
  protected readonly state = signal<{ loading: boolean; error?: string }>({ loading: true });
  protected readonly action = signal<ActionState>(idle());
  protected readonly scheduleAction = signal<ActionState>(idle());
  protected readonly timeInput = signal('');

  constructor() {
    this.reload();

    // Çalışırken birkaç saniyede bir sessizce yenile; bitince (running null) durur.
    let timer: ReturnType<typeof setInterval> | undefined;
    effect(() => {
      const running = this.status()?.running != null;
      if (running && !timer) timer = setInterval(() => this.reload(true), POLL_MS);
      if (!running && timer) { clearInterval(timer); timer = undefined; }
    });
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  protected async reload(silent = false) {
    if (!silent) this.state.set({ loading: true });
    try {
      const s = await getDailyForecastJob();
      this.status.set(s);
      if (!silent) this.timeInput.set(s.time ?? '');
      this.state.set({ loading: false });
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    }
  }

  protected run() {
    if (!window.confirm(this.i18n.t('jobs.confirmRun'))) return;
    runAction(this.action, async () => {
      await runDailyForecastJob();
      // Hangfire işi bir iki saniye içinde alır; ilerleme görünsün diye kısa bir bekleme sonrası yenilenir.
      await new Promise(r => setTimeout(r, 1500));
      await this.reload(true);
    }, this.i18n.t('jobs.started'));
  }

  protected saveTime() {
    const time = this.timeInput();
    if (!time) {
      this.scheduleAction.set({ busy: false, error: this.i18n.t('jobs.timeRequired') });
      return;
    }
    runAction(this.scheduleAction, async () => {
      await updateDailyForecastSchedule(time);
      await this.reload(true);
    }, this.i18n.t('jobs.timeSaved', { time }));
  }

  protected num(n: number): string {
    return n.toLocaleString(this.i18n.locale());
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  protected minutes(from: string, to: string): number {
    return Math.max(1, Math.round((Date.parse(to) - Date.parse(from)) / 60000));
  }
}