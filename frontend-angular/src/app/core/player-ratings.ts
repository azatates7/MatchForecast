import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchRatings } from '../core/api';
import { POSITION_LABEL, POSITION_NAME, bestRated, playerInitials, ratingText, ratingTone, ratingsTeams, shortName, transfermarktUrl } from '../core/absences';
import { isFinished } from '../core/match-status';
import type { MatchPlayerRatings, MatchSummary, PlayerRating } from '../core/types';

/*
 * Bitmiş maçta oyuncu puanları (herkese açık, Maçkolik kadro görünümü gibi): takım başına saha (ilk 11 dizilişe göre,
 * kaleci üstte; puan rozeti adın altında) ve altında oyuna girenler (giriş sırasıyla). Diziliş yoksa ilk 11 de liste
 * (kaleciden hücuma). Maçın oyuncusu ★. Oyuncu adı / fotoğrafı Transfermarkt'a gider. Maç bitmediyse istenmez; puan
 * yoksa ya da istek başarısızsa bölüm gizlenir. Liste yenilemesi aynı maçı yeni nesneyle getirse de yükleme yalnızca
 * maç ya da "bitmiş" değişince yeniden başlar. React karşılığı: frontend/src/components/PlayerRatings.tsx
 */
@Component({
  selector: 'app-player-ratings',
  templateUrl: './player-ratings.html',
  imports: [NgTemplateOutlet],
})
export class PlayerRatings {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  private readonly ratings = signal<MatchPlayerRatings | null>(null);
  private readonly state = computed(
    () => ({ id: this.match().id, finished: isFinished(this.match()) }),
    { equal: (a, b) => a.id === b.id && a.finished === b.finished },
  );
  protected readonly best = computed(() => { const r = this.ratings(); return r ? bestRated(r) : null; });
  protected readonly teams = computed(() => {
    const r = this.ratings();
    return r && this.state().finished ? ratingsTeams(this.match(), r) : null;
  });

  protected readonly tone = ratingTone;
  protected readonly ratingText = ratingText;
  protected readonly initials = playerInitials;
  protected readonly shortName = shortName;

  protected tmUrl(p: PlayerRating): string {
    return transfermarktUrl('player', p.playerId, p.name, this.i18n.locale());
  }

  protected posLabel(p: PlayerRating): string {
    return p.position ? this.i18n.t(POSITION_LABEL[p.position]) : '';
  }

  protected posName(p: PlayerRating): string {
    return p.position ? this.i18n.t(POSITION_NAME[p.position]) : '';
  }

  protected pitchTitle(p: PlayerRating): string {
    return p.position ? `${p.name} · ${this.i18n.t(POSITION_NAME[p.position])}` : p.name;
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