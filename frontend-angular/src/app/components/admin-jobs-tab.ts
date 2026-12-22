import { Component, DestroyRef, effect, inject, signal, type OnInit } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { I18nService } from '../core/i18n/i18n.service';
import { getDailyForecastJob, runDailyForecastJob, runHalfTimeJob, updateDailyForecastSchedule } from '../core/api';
import type { DailyForecastJobStatus } from '../core/types';
import { idle, runAction, type ActionState } from './admin-action';
import { PopularTeamsSection } from './admin-popular-teams';

// İş sürerken ilerleme bu aralıkla yeniden okunur.
const POLL_MS = 5000;
// Backend sınırı (DailyForecastSchedule.MaxTimes) ile aynı.
const MAX_TIMES = 6;
const pad = (n: number) => String(n).padStart(2, '0');

/*
 * Zamanlanmış işler sekmesi (jobs.manage; Admin örtük olarak sahip): gece maç analizi (DailyForecastJob, Hangfire).
 * - Çalışma saatleri: saat + dakika seçilip eklenir, × ile kaldırılır; her değişiklik hemen kaydedilir. Cron'a backend çevirir, her saat ayrı bir job olur (aynı iş günde birden fazla kez çalışabilir).
 * - Durum: süren çalışmanın ilerlemesi ve başlatan. Son çalışma: başlangıç, süre, başlatan, maç sayıları.
 * - "Şimdi çalıştır": günün Süper Lig + popüler maçlarının ✓'ini kaldırır ve tahminlerini yeniden üretir.
 * - Popüler takımlar: her zaman alınacak takımlar (admin-popular-teams).
 * Asıl yetki kontrolü API'dedir (/api/admin/jobs/daily-forecasts). React karşılığı: frontend/src/components/admin/JobsTab.tsx
 */
@Component({
  selector: 'app-jobs-tab',
  templateUrl: './admin-jobs-tab.html',
  imports: [NgTemplateOutlet, PopularTeamsSection],
})
export class JobsTab implements OnInit {
  protected readonly i18n = inject(I18nService);

  protected readonly hours = Array.from({ length: 24 }, (_, i) => pad(i));
  protected readonly minutesList = Array.from({ length: 12 }, (_, i) => pad(i * 5));

  protected readonly status = signal<DailyForecastJobStatus | null>(null);
  protected readonly state = signal<{ loading: boolean; error?: string }>({ loading: true });
  protected readonly action = signal<ActionState>(idle());
  protected readonly scheduleAction = signal<ActionState>(idle());
  protected readonly hour = signal('00');
  protected readonly minute = signal('15');

  constructor() {
    // Çalışırken birkaç saniyede bir sessizce yenile; bitince (running null) durur.
    let timer: ReturnType<typeof setInterval> | undefined;
    effect(() => {
      const running = this.status()?.running != null;
      if (running && !timer)
        timer = setInterval(() => this.reload(true), POLL_MS);

      if (!running && timer) { clearInterval(timer); timer = undefined; }
    });
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
  }

  ngOnInit() {
    this.reload();
  }

  protected async reload(silent = false) {
    if (!silent)
      this.state.set({ loading: true });

    try {
      this.status.set(await getDailyForecastJob());
      this.state.set({ loading: false });
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    }
  }

  // force=false: "Eksikleri tamamla" (hedefleri yeniden seçer, yalnızca tahmini olmayanları üretir)
  protected run(force = true) {
    if (!window.confirm(this.i18n.t(force ? 'jobs.confirmRun' : 'jobs.confirmRunMissing')))
      return;

    runAction(this.action, async () => {
      await runDailyForecastJob(force);
      // Hangfire işi bir iki saniye içinde alır; ilerleme görünsün diye kısa bir bekleme sonrası yenilenir.
      await new Promise(r => setTimeout(r, 1500));
      await this.reload(true);
    }, this.i18n.t('jobs.started'));
  }

  // İkinci yarı analizi zamanlanmaz; devre arasındaki maçlar için buradan elle başlatılır.
  protected runHalfTime() {
    if (!window.confirm(this.i18n.t('jobs.confirmHalfTime')))
      return;

    runAction(this.action, () => runHalfTimeJob(), this.i18n.t('jobs.halfTimeStarted'));
  }

  // Saat listesini kaydeder; doğrulama hatası API'ye gitmeden gösterilir.
  private saveTimes(times: string[], error?: string) {
    if (error) {
      this.scheduleAction.set({ busy: false, error });

      return;
    }

    runAction(this.scheduleAction, async () => {
      await updateDailyForecastSchedule(times);
      await this.reload(true);
    }, this.i18n.t('jobs.scheduleSaved', { times: [...times].sort((a, b) => a.localeCompare(b)).join(', ') }));
  }

  protected addTime() {
    const current = this.status()?.times ?? [];
    const value = `${this.hour()}:${this.minute()}`;
    this.saveTimes([...current, value],
      current.includes(value) ? this.i18n.t('jobs.timeExists', { time: value })
        : current.length >= MAX_TIMES ? this.i18n.t('jobs.maxTimes', { n: MAX_TIMES })
        : undefined);
  }

  protected removeTime(value: string) {
    const rest = (this.status()?.times ?? []).filter(x => x !== value);
    this.saveTimes(rest, rest.length === 0 ? this.i18n.t('jobs.lastTime') : undefined);
  }

  protected who(user: string | null): string {
    return user ? this.i18n.t('jobs.byUser', { user }) : this.i18n.t('jobs.byScheduler');
  }

  protected percent(done: number, total: number): number {
    return total ? Math.round((done / total) * 100) : 0;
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