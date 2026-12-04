import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchStatistics } from '../core/api';
import { isFinished, isLive, statisticsRows } from '../core/match-status';
import type { MatchStatistics, MatchSummary } from '../core/types';

// Canlı maçta istatistikler bu aralıkla yeniden sorulur (backend önbelleği maç olaylarıyla aynı; dakikada en fazla 1 API isteği).
const STATS_REFRESH_MS = 60_000;

/*
 * Maç istatistikleri (kadroların altında): iki takımı karşılaştıran çubuklar (topa sahip olma, şut, xG, korner, faul,
 * kart). Şimdilik yalnızca Admin (panel canStats verir; API de diğerlerine 403 döner). Canlı ya da bitmiş maçta
 * gösterilir, canlıda dakikada bir yenilenir. Hata olursa veya veri yoksa bölüm gizli kalır. Liste yenilemesi aynı
 * maçı yeni nesneyle getirse de yükleme yalnızca maç, "canlı" ya da "bitmiş" değişince yeniden başlar.
 * React karşılığı: frontend/src/components/MatchStats.tsx
 */
@Component({
  selector: 'app-match-stats',
  templateUrl: './match-stats.html',
})
export class MatchStats {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  private readonly stats = signal<MatchStatistics | null>(null);
  private readonly state = computed(
    () => {
      const m = this.match();
      return { id: m.id, active: isLive(m) || isFinished(m), live: isLive(m) };
    },
    { equal: (a, b) => a.id === b.id && a.active === b.active && a.live === b.live },
  );
  protected readonly live = computed(() => this.state().live);
  protected readonly rows = computed(() => {
    const s = this.stats();
    return s && this.state().active ? statisticsRows(s) : [];
  });

  constructor() {
    effect(onCleanup => {
      const { id, active, live } = this.state();
      untracked(() => this.stats.set(null));
      if (!active) return;
      let cancelled = false;
      const load = () =>
        getMatchStatistics(id)
          .then(s => { if (!cancelled) this.stats.set(s ?? null); })
          .catch(() => { /* bölüm gizli kalır */ });
      void load();
      const timer = live ? setInterval(load, STATS_REFRESH_MS) : undefined;
      onCleanup(() => { cancelled = true; clearInterval(timer); });
    });
  }
}