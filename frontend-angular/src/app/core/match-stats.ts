import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchStatistics } from '../core/api';
import { isFinished, isLive, statisticsRows } from '../core/match-status';
import { visibleInterval } from './visibility';
import type { MatchStatistics, MatchSummary } from '../core/types';

// Canlı maçta istatistikler bu aralıkla yeniden sorulur (backend önbelleği maç olaylarıyla aynı; dakikada en fazla 1 API isteği).
const STATS_REFRESH_MS = 60_000;

/*
 * Maç istatistikleri (maç olaylarının altında): iki takımı karşılaştıran çubuklar (topa sahip olma, şut, xG, korner, faul, kart). Canlı (devre arası ve duraklama dahil) ya da bitmiş maçta herkese açık; canlıda dakikada bir yenilenir.
 * Veri gelmezse "henüz yok" notu çıkar. Panel yalnızca canlı / bitmiş maçta ekler; "maç başlayınca görünecek" notu başka bir yerden başlamamış maçla çağrılırsa diye kalır. Liste yenilemesi aynı maçı yeni nesneyle getirse de yükleme yalnızca maç, "canlı" ya da "bitmiş" değişince yeniden başlar.
 * React karşılığı: frontend/src/components/MatchStats.tsx
 */
@Component({
  selector: 'app-match-stats',
  templateUrl: './match-stats.html',
  imports: [NgTemplateOutlet],
})
export class MatchStats {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  private readonly stats = signal<MatchStatistics | null>(null);
  protected readonly loaded = signal(false);
  private readonly state = computed(
    () => {
      const m = this.match();

      return { id: m.id, active: isLive(m) || isFinished(m), live: isLive(m) };
    },
    { equal: (a, b) => a.id === b.id && a.active === b.active && a.live === b.live },
  );
  protected readonly live = computed(() => this.state().live);
  protected readonly active = computed(() => this.state().active);
  protected readonly rows = computed(() => {
    const s = this.stats();

    return s && this.state().active ? statisticsRows(s) : [];
  });

  constructor() {
    effect(onCleanup => {
      const { id, active, live } = this.state();
      untracked(() => { this.stats.set(null); this.loaded.set(false); });
      if (!active)
        return;

      let cancelled = false;
      const load = () =>
        getMatchStatistics(id)
          .then(s => { if (!cancelled) this.stats.set(s ?? null); })
          .catch(() => { /* "henüz yok" notu gösterilir */ })
          .finally(() => { if (!cancelled) this.loaded.set(true); });
      void load();
      const stopPolling = live ? visibleInterval(load, STATS_REFRESH_MS) : undefined;
      onCleanup(() => { cancelled = true; stopPolling?.(); });
    });
  }
}