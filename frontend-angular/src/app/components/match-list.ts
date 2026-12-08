import { Component, computed, inject, input, output } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import type { MatchSummary } from '../core/types';
import { groupByLeague, isFinished, isLive, liveScore, minuteLabel } from '../core/match-status';
import { teamLogo } from '../core/absences';
import { goalFlash } from '../core/goal-flash';

@Component({
  selector: 'app-match-list',
  templateUrl: './match-list.html',
})
export class MatchList {
  readonly matches = input.required<MatchSummary[]>();
  readonly loading = input(false);
  readonly error = input<string>();
  readonly selectedId = input<number | null>(null);
  /** Listenin API'den çekildiği an (ms); canlı dakikayı ilerletmek için */
  readonly fetchedAt = input.required<number>();
  /** Ekrandaki saat (ms); App tarafından periyodik güncellenir */
  readonly now = input.required<number>();

  /** Liste boşken gösterilecek metin (misafir gün/lig seçemediği için ona özel metin verilir) */
  readonly emptyText = input<string>();
  /** Tahmini önbellekte hazır (anında açılan) maçlar; sağda küçük bir işaretle gösterilir */
  readonly analyzedIds = input<ReadonlySet<number>>(new Set());
  /** Admin: takım adının yanında API-Football takım numarası (Popüler takımlar listesine eklemek için) */
  readonly showTeamIds = input(false);
  /** Favori maçlar (yıldız dolu). canFavorite false ise (misafir) yıldız gösterilmez. */
  readonly favoriteIds = input<ReadonlySet<number>>(new Set());
  readonly canFavorite = input(false);
  /** Misafir: yıldız soluk görünür; dokununca favori yerine üyelik notu (App, toggleFavorite yine yayılır). */
  readonly favoriteGuest = input(false);
  readonly select = output<number>();
  readonly toggleFavorite = output<number>();

  protected readonly i18n = inject(I18nService);

  // Lig bazında grupla (Süper Lig en üstte), sıralama API'den gelen başlama saatine göre korunur
  protected readonly groups = computed(() => groupByLeague(this.matches()).map(([league, items]) => ({ league, items })));

  protected readonly isLive = isLive;
  // Favori yıldızı: bitmiş maçta yalnızca favoriyse (çıkarmak için) görünür.
  protected showStar(m: MatchSummary): boolean {
    return (this.canFavorite() || this.favoriteGuest()) && (!isFinished(m) || this.favoriteIds().has(m.id));
  }
  // Takım logosu (API-Football id'sinden); yüklenemezse gizlenir (hideLogo).
  protected readonly logo = teamLogo;
  // Skoru değişen canlı maç satırı birkaç saniye parlar.
  protected readonly goals = goalFlash(() => this.matches());

  protected hideLogo(e: Event): void {
    (e.target as HTMLElement).style.visibility = 'hidden';
  }
  protected readonly liveScore = liveScore;

  // minuteLabel i18n.ts'teki o anki dili kullanır; lang() okunur ki dil değişince etiket yeniden hesaplansın.
  protected minute(m: MatchSummary): string {
    this.i18n.lang();
    return minuteLabel(m, this.fetchedAt(), this.now());
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }
}