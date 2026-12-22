import { Component, computed, inject, input, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { createSecondHalf } from '../core/api';
import type { MessageKey } from '../core/i18n/messages';
import type { ForecastResult, MatchSummary, SecondHalfForecast, TeamMatchStats } from '../core/types';

/*
 * İkinci yarı analizi. Devre arasında bir kez üretilir (sonra değişmez; kullanıcı ya da otomatik iş üretebilir):
 * - Üretildiyse: son güncelleme, ilk yarı istatistikleri, 2Y gol, güncel maç sonucu, sonraki gol, korner ve kart.
 * - Devre arasındaysa ve yoksa: "oluştur" düğmesi. İlk yarıda: "devre arasında açılır". Sonrasında: "üretilmedi".
 * React karşılığı: frontend/src/components/ForecastPanel.tsx (SecondHalf, SecondHalfCard, FirstHalfStats)
 */
@Component({
  selector: 'app-second-half-panel',
  templateUrl: './second-half-panel.html',
})
export class SecondHalfPanel {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();
  readonly forecast = input.required<ForecastResult>();
  readonly updated = output<ForecastResult>();

  protected readonly state = signal<{ loading: boolean; error?: string }>({ loading: false });
  protected readonly sh = computed(() => this.forecast().secondHalf ?? null);

  // Analiz yokken gösterilecek durum: 'create' (devre arası), 'opens' (ilk yarı), 'missed' (sonrası), null (başlamamış).
  protected readonly mode = computed<'create' | 'opens' | 'missed' | null>(() => {
    const status = this.match().status;
    if (status === 'HT')
      return 'create';

    if (status === '1H')
      return 'opens';

    return ['2H', 'ET', 'BT', 'P', 'FT', 'AET', 'PEN'].includes(status) ? 'missed' : null;
  });

  protected create(): void {
    this.state.set({ loading: true });
    createSecondHalf(this.match().id)
      .then(f => { this.state.set({ loading: false }); this.updated.emit(f); })
      .catch((e: Error) => this.state.set({ loading: false, error: e.message }));
  }

  protected time(sh: SecondHalfForecast): string {
    return new Date(sh.generatedAt).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }

  protected num(n: number, digits = 1): string {
    return n.toLocaleString(this.i18n.locale(), { minimumFractionDigits: digits, maximumFractionDigits: digits });
  }

  protected bar(sh: SecondHalfForecast) {
    const i18n = this.i18n;
    const title = i18n.t('secondHalf.final');
    const prefix = i18n.t('outcome.fullTimeShort');

    return {
      title,
      prefix,
      label: `${title}: ${prefix} 1 ${i18n.pct(sh.finalHome)}, ${prefix} X ${i18n.pct(sh.finalDraw)}, ${prefix} 2 ${i18n.pct(sh.finalAway)}`,
      parts: [
        { key: '1', name: i18n.t('outcome.home'), value: sh.finalHome, className: 'seg-home' },
        { key: 'X', name: i18n.t('outcome.draw'), value: sh.finalDraw, className: 'seg-draw' },
        { key: '2', name: i18n.t('outcome.away'), value: sh.finalAway, className: 'seg-away' },
      ],
    };
  }

  // İlk yarı istatistikleri: "Şut 11-3 · İsabetli 5-1 · Topa sahip olma %62-38 · Korner 6-1 · xG 1,43-0,21".
  protected firstHalf(home: TeamMatchStats, away: TeamMatchStats): { key: string; value: string }[] {
    const rows: { key: string; value: string }[] = [];
    const add = (key: MessageKey, h: number | null, a: number | null, f: (n: number) => string = String) => {
      if (h != null && a != null)
        rows.push({ key: this.i18n.t(key), value: `${f(h)}-${f(a)}` });
    };
    add('secondHalf.stat.shots', home.shots, away.shots);
    add('secondHalf.stat.onTarget', home.shotsOnTarget, away.shotsOnTarget);
    add('secondHalf.stat.possession', home.possession, away.possession, n => `%${n}`);
    add('secondHalf.stat.corners', home.corners, away.corners);
    add('secondHalf.stat.xg', home.expectedGoals, away.expectedGoals, n => this.num(n, 2));

    return rows;
  }
}