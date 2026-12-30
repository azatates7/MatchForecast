import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchRatings } from '../core/api';
import { POSITION_LABEL, POSITION_NAME, bestRated, isBlankImage, playerInitials, ratingText, ratingTone, ratingsTeams, shortName, transfermarktUrl } from '../core/absences';
import { isFinished, isLive } from '../core/match-status';
import type { MatchPlayerRatings, MatchSummary, PlayerRating } from '../core/types';

/*
 * Canlı ve bitmiş maçta oyuncu puanları (herkese açık, Maçkolik kadro görünümü gibi): takım başına saha (ilk 11 dizilişe göre, kaleci üstte; puan rozeti adın altında) ve altında oyuna girenler (giriş sırasıyla). Diziliş yoksa ilk 11 de liste (kaleciden hücuma). Maçın oyuncusu ★. Oyuncu adı / fotoğrafı Transfermarkt'a gider. Maç başlamadıysa istenmez; puan yoksa ya da istek başarısızsa bölüm gizlenir. Liste yenilemesi aynı maçı yeni nesneyle getirse de yükleme yalnızca maç, durum ya da canlıda maçın 5 dakikalık dilimi değişince yeniden başlar (API önbelleği 3 dk); canlıda not gösterilir.
 * React karşılığı: frontend/src/components/PlayerRatings.tsx
 */
@Component({
  selector: 'app-player-ratings',
  templateUrl: './player-ratings.html',
  imports: [NgTemplateOutlet],
})
export class PlayerRatings {
  protected readonly isBlankImage = isBlankImage;
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  private readonly ratings = signal<MatchPlayerRatings | null>(null);
  // Canlıda maçın her 5 dakikası yeni bir istek (liste her yenilendiğinde değil); bitince son kez.
  private readonly state = computed(
    () => {
      const m = this.match();
      const live = isLive(m);

      return { id: m.id, finished: isFinished(m), live, tick: live ? Math.floor((m.elapsed ?? 0) / 5) : -1 };
    },
    { equal: (a, b) => a.id === b.id && a.finished === b.finished && a.live === b.live && a.tick === b.tick },
  );
  protected readonly live = computed(() => this.state().live);
  private lastId: number | null = null;
  protected readonly best = computed(() => { const r = this.ratings(); return r ? bestRated(r) : null; });
  protected readonly teams = computed(() => {
    const r = this.ratings();
    const s = this.state();

    return r && (s.finished || s.live) ? ratingsTeams(this.match(), r) : null;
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
      const { id, finished, live } = this.state();
      // Maç değişince eski puanlar silinir; canlı yenilemede yenisi gelene kadar öncekiler görünür.
      if (id !== this.lastId || (!finished && !live))
        untracked(() => this.ratings.set(null));

      this.lastId = id;
      if (!finished && !live)
        return;

      let cancelled = false;
      getMatchRatings(id).then(r => { if (!cancelled) this.ratings.set(r ?? null); }).catch(() => { /* önceki puanlar kalır */ });
      onCleanup(() => { cancelled = true; });
    });
  }
}