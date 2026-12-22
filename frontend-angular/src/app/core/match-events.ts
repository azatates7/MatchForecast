import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { transfermarktUrl } from '../core/absences';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchEvents } from '../core/api';
import { isFinished, isLive, timelineRows, type TimelinePlayer } from '../core/match-status';
import { visibleInterval } from './visibility';
import type { MatchEvent, MatchSummary } from '../core/types';

// Canlı maçta olaylar bu aralıkla yeniden sorulur (backend 60 sn önbellekler; maç başına dakikada en fazla 1 API isteği).
const EVENTS_REFRESH_MS = 60_000;

/*
 * Maç olayları (Maçkolik tarzı zaman çizelgesi): gol (skor, asist), kart, oyuncu değişikliği, penaltı, VAR.
 * Yalnızca canlı veya bitmiş maçta gösterilir; canlıda dakikada bir yenilenir. Hata olursa bölüm sessizce gizlenir.
 * Maç listesi yenilendikçe aynı maç yeni nesneyle gelir: yükleme yalnızca maç, "canlı" ya da "bitmiş" değişince yeniden başlar (liste yenilemesi ekranı boşaltmaz). React karşılığı: frontend/src/components/MatchEvents.tsx
 */
@Component({
  selector: 'app-match-events',
  templateUrl: './match-events.html',
  imports: [NgTemplateOutlet],
})
export class MatchEvents {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  private readonly events = signal<MatchEvent[] | null>(null);
  private readonly state = computed(
    () => {
      const m = this.match();

      return { id: m.id, active: isLive(m) || isFinished(m), live: isLive(m) };
    },
    { equal: (a, b) => a.id === b.id && a.active === b.active && a.live === b.live },
  );

  // Dil değişince metinler yeniden üretilsin diye lang() okunur.
  protected readonly rows = computed(() => {
    this.i18n.lang();
    const events = this.events();

    return events && this.state().active ? timelineRows(this.match(), events) : null;
  });
  protected readonly empty = computed(() => this.events()?.length === 0);

  protected tmUrl(player: TimelinePlayer): string {
    return transfermarktUrl('player', player.id, player.name, this.i18n.locale());
  }

  constructor() {
    effect(onCleanup => {
      const { id, active, live } = this.state();
      untracked(() => this.events.set(null));
      if (!active)
        return;

      let cancelled = false;
      const load = () =>
        getMatchEvents(id)
          .then(e => { if (!cancelled) this.events.set(e); })
          .catch(() => { /* bölüm gizli kalır */ });
      void load();
      const stopPolling = live ? visibleInterval(load, EVENTS_REFRESH_MS) : undefined;
      onCleanup(() => { cancelled = true; stopPolling?.(); });
    });
  }
}