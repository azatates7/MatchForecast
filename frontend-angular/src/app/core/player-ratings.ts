import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchRatings } from '../core/api';
import { POSITION_LABEL, POSITION_NAME, bestRated, ratingTone, transfermarktUrl } from '../core/absences';
import { isFinished } from '../core/match-status';
import type { MatchPlayerRatings, MatchSummary, PlayerRating } from '../core/types';

/*
 * Bitmiş maçta oyuncu puanları (herkese açık): iki takım yan yana, puana göre sıralı; maçın oyuncusu yıldızlı. Oyuncu
 * adı Transfermarkt'a gider. Maç bitmediyse istenmez; puan yoksa ya da istek başarısızsa bölüm gizlenir. Liste
 * yenilemesi aynı maçı yeni nesneyle getirse de yükleme yalnızca maç ya da "bitmiş" değişince yeniden başlar.
 * React karşılığı: frontend/src/components/PlayerRatings.tsx
 */
@Component({
  selector: 'app-player-ratings',
  templateUrl: './player-ratings.html',
})
export class PlayerRatings {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  protected readonly ratings = signal<MatchPlayerRatings | null>(null);
  private readonly state = computed(
    () => ({ id: this.match().id, finished: isFinished(this.match()) }),
    { equal: (a, b) => a.id === b.id && a.finished === b.finished },
  );
  protected readonly best = computed(() => { const r = this.ratings(); return r ? bestRated(r) : null; });
  protected readonly teams = computed(() => {
    const r = this.ratings();
    const m = this.match();
    return r && this.state().finished ? [{ team: m.homeTeam, players: r.home }, { team: m.awayTeam, players: r.away }] : null;
  });

  protected readonly tone = ratingTone;
  protected readonly positionLabel = POSITION_LABEL;
  protected readonly positionName = POSITION_NAME;

  protected tmUrl(p: PlayerRating): string {
    return transfermarktUrl('player', p.playerId, p.name, this.i18n.locale());
  }

  constructor() {
    effect(onCleanup => {
      const { id, finished } = this.state();
      untracked(() => this.ratings.set(null));
      if (!finished) return;
      let cancelled = false;
      getMatchRatings(id).then(r => { if (!cancelled) this.ratings.set(r ?? null); }).catch(() => { /* bölüm gizli kalır */ });
      onCleanup(() => { cancelled = true; });
    });
  }
}