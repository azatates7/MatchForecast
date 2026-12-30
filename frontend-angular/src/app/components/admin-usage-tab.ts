import { Component, inject, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getAiUsage } from '../core/api';
import { costByPurpose } from '../core/ai-usage';
import type { AiUsagePurpose, AiUsageReport, AiUsageRun, AiUsageSearchMonth, ApiFootballQuota } from '../core/types';
import type { MessageKey } from '../core/i18n/messages';

const PURPOSE_LABEL: Record<AiUsagePurpose, MessageKey> = {
  Forecast: 'admin.usage.purpose.Forecast',
  Absences: 'admin.usage.purpose.Absences',
  SecondHalf: 'admin.usage.purpose.SecondHalf',
  Ask: 'admin.usage.purpose.Ask',
};

/*
 * AI kullanımı sekmesi (ai-usage.view; Admin örtük olarak sahip). Seçilen dönemin toplamları ve gün/tür/sağlayıcı/model kırılımı salt okunurdur. Tür: tahmin üretimi veya eksik oyuncu araması (Google araması sayısıyla). Asıl yetki kontrolü API'dedir (GET /api/ai-usage).
 * React karşılığı: frontend/src/components/admin/UsageTab.tsx
 */
@Component({
  selector: 'app-usage-tab',
  templateUrl: './admin-usage-tab.html',
})
export class UsageTab implements OnInit {
  protected readonly i18n = inject(I18nService);
  protected readonly ranges = [7, 30, 90] as const;
  protected readonly costByPurpose = costByPurpose;

  // Çalışmalar tablosu 10'ar satır sayfalanır (React: RunsTable); dönem değişince / yenilenince ilk sayfaya dönülür.
  protected readonly runsPageSize = 10;
  protected readonly runsPage = signal(0);
  protected readonly days = signal(30);
  protected readonly report = signal<AiUsageReport | null>(null);
  protected readonly state = signal<{ loading: boolean; error?: string }>({ loading: true });

  ngOnInit() {
    this.reload();
  }

  protected setDays(value: string) {
    this.days.set(Number(value));
    this.reload();
  }

  protected async reload() {
    this.state.set({ loading: true });
    this.runsPage.set(0);
    try {
      this.report.set(await getAiUsage(this.days()));
      this.state.set({ loading: false });
    } catch (e) {
      this.state.set({ loading: false, error: (e as Error).message });
    }
  }

  protected num(n: number): string {
    return n.toLocaleString(this.i18n.locale());
  }

  // Büyük token sayıları kartta kısaltılır (3,73 Mn); tam değer ipucunda.
  protected compact(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { notation: 'compact', maximumFractionDigits: 2 });
  }

  // Kota çubukları: API-Football ve kullanıldıysa Bzzoiro (günlük sınırı bildirilmediyse çubuk çizilemez).
  protected quotas(r: AiUsageReport) {
    const rows = [
      { quota: r.apiFootball, title: 'admin.usage.quota.apiFootball', low: 'admin.usage.apiFootballLow', empty: 'admin.usage.apiFootballEmpty' },
      { quota: r.bzzoiro?.limit ? r.bzzoiro : null, title: 'admin.usage.quota.bzzoiro', low: 'admin.usage.bzzoiroLow', empty: 'admin.usage.bzzoiroEmpty' },
    ] as const;

    return rows.flatMap(x => x.quota ? [{ ...x, quota: x.quota }] : []);
  }

  protected requestLogs(r: AiUsageReport) {
    const rows = [
      { log: r.apiFootballRequests, title: 'admin.usage.af.title', note: 'admin.usage.af.note' },
      { log: r.bzzoiroRequests, title: 'admin.usage.bzzoiro.title', note: 'admin.usage.bzzoiro.note' },
    ] as const;

    return rows.flatMap(x => x.log ? [{ ...x, log: x.log }] : []);
  }

  // Bugün kullanılan istek (limit − kalan).
  protected usedOf(q: ApiFootballQuota): number {
    return Math.max(0, q.limit - q.remaining);
  }

  // Kota çubuğunun doluluğu (0–100).
  protected percent(value: number, total: number): number {
    return total > 0 ? Math.min(100, Math.max(0, Math.round((value / total) * 100))) : 0;
  }

  // Küçük tutarlar ($0,0012 gibi) yuvarlanıp 0 görünmesin diye sabit 4 ondalık (kolon hizalı kalır); 0 ise $0,00.
  protected usd(n: number): string {
    const digits = n === 0 ? 2 : 4;

    return n.toLocaleString(this.i18n.locale(), { style: 'currency', currency: 'USD', minimumFractionDigits: digits, maximumFractionDigits: digits });
  }

  /*
   * API-Football günlük istek kotası: kalan %20'ye inince uyarı, bitince "doldu" (backend aynı eşikle günde bir kez mail atar: OddsProvider:QuotaWarnPercent).
   */
  protected quotaLevel(q: ApiFootballQuota): 'ok' | 'near' | 'full' {
    return q.remaining <= 0 ? 'full' : q.remaining * 100 <= q.limit * 20 ? 'near' : 'ok';
  }

  protected quotaTime(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  }

  protected date(d: string): string {
    return new Date(`${d}T00:00:00`).toLocaleDateString(this.i18n.locale());
  }

  // Bu ayın Google araması sayacı: sınırın %90'ına gelince uyarı, dolunca arama durur (Absences:MonthlySearchLimit).
  protected monthLevel(m: AiUsageSearchMonth): 'ok' | 'near' | 'full' {
    return m.limit <= 0 ? 'ok' : m.used >= m.limit ? 'full' : m.used >= m.limit * 0.9 ? 'near' : 'ok';
  }

  protected purpose(p: AiUsagePurpose): string {
    return PURPOSE_LABEL[p] ? this.i18n.t(PURPOSE_LABEL[p]) : p;
  }

  // Toplam maliyetteki pay (0-100), dile göre yazılır (%40 / 40%).
  protected share(n: number): string {
    return (n / 100).toLocaleString(this.i18n.locale(), { style: 'percent' });
  }

  protected ms(n: number): string {
    return `${this.num(n)} ms`;
  }

  protected requestTime(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit' });
  }

  protected seconds(ms: number): string {
    return this.num(Math.round(ms / 100) / 10);
  }

  /*
   * Çalışma satırları (React: UsageTab RunsTable). Tekil: istek zamanı; toplu: başlangıç – bitiş, farklı günlere sarkarsa bitişe de tarih eklenir.
   */
  protected runRange(r: AiUsageRun): string {
    const locale = this.i18n.locale();
    const start = new Date(r.start);
    const end = new Date(r.end);
    const day = (d: Date) => d.toLocaleDateString(locale);
    const clock = (d: Date) => d.toLocaleTimeString(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit' });
    if (r.calls === 1)
      return `${day(start)} ${clock(start)}`;

    return day(start) === day(end) ? `${day(start)} ${clock(start)} – ${clock(end)}` : `${day(start)} ${clock(start)} – ${day(end)} ${clock(end)}`;
  }

  protected pagedRuns(runs: AiUsageRun[] | null | undefined): AiUsageRun[] {
    return (runs ?? []).slice(this.runsPage() * this.runsPageSize, (this.runsPage() + 1) * this.runsPageSize);
  }

  protected runPages(runs: AiUsageRun[] | null | undefined): number {
    return Math.max(1, Math.ceil((runs ?? []).length / this.runsPageSize));
  }

  protected duration(ms: number): string {
    const total = Math.round(ms / 1000);
    if (total >= 3600)
      return this.i18n.t('admin.usage.dur.hm', { h: Math.floor(total / 3600), m: Math.floor((total % 3600) / 60) });

    if (total >= 60)
      return this.i18n.t('admin.usage.dur.ms', { m: Math.floor(total / 60), s: total % 60 });

    return this.i18n.t('admin.usage.dur.s', { s: total });
  }
}