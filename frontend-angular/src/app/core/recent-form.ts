import { NgTemplateOutlet } from '@angular/common';
import { Component, effect, inject, input, signal, untracked } from '@angular/core';
import { TeamTabs } from '../components/team-tabs';
import { Swipe } from '../components/swipe';
import { I18nService } from './i18n/i18n.service';
import { getRecentForm } from './api';
import { FORM_LABEL, FORM_NAME, TEAM_TABS_QUERY, TRAVEL_ICONS, TRAVEL_TITLE_KEYS, swipeTeam, travelOf } from './absences';
import type { MatchRecentForm, TeamRecentMatch } from './types';

/*
 * Son 5 maç (herkese açık; misafir yalnızca bugünün izinli maçlarında): iki takımın bu maçtan önceki son 5 resmi maçı (tarih, saha, rakip, skor, sonuç). Veri API-Football'dan, formla aynı önbellekli istekten gelir; AI çağrılmaz. Asıl yetki kontrolü API'dedir (üyeye 403). Hata ya da veri yoksa bölüm çıkmaz.
 * React karşılığı: frontend/src/components/RecentForm.tsx
 */
@Component({
  selector: 'app-recent-form',
  templateUrl: './recent-form.html',
  imports: [NgTemplateOutlet, TeamTabs, Swipe],
})
export class RecentForm {
  protected readonly i18n = inject(I18nService);
  readonly matchId = input.required<number>();

  protected readonly data = signal<MatchRecentForm | null>(null);
  // Telefonda tek takımın maçları (sekme, sola / sağa kaydırma); genişte iki takım yan yana. Uçta hareket bölüm geçişine kalır.
  protected readonly active = signal(0);
  protected readonly swipe = (dir: 'left' | 'right') => {
    const next = matchMedia(TEAM_TABS_QUERY).matches ? swipeTeam(this.active(), 2, dir) : null;
    if (next !== null)
      this.active.set(next);

    return next !== null;
  };

  constructor() {
    effect(onCleanup => {
      const id = this.matchId();
      untracked(() => {
        this.data.set(null);
        this.active.set(0);
      });
      let cancelled = false;
      getRecentForm(id)
        .then(d => { if (!cancelled) this.data.set(d ?? null); })
        .catch(() => { /* bölüm gösterilmez */ });
      onCleanup(() => { cancelled = true; });
    });
  }

  protected readonly travel = travelOf;
  protected readonly travelIcons = TRAVEL_ICONS;
  protected readonly travelTitle = TRAVEL_TITLE_KEYS;

  protected resultLabel(result: TeamRecentMatch['result']) {
    return this.i18n.t(FORM_LABEL[result]);
  }

  protected resultName(result: TeamRecentMatch['result']) {
    return this.i18n.t(FORM_NAME[result]);
  }

  protected day(iso: string) {
    return new Date(iso).toLocaleDateString(this.i18n.locale(), { day: '2-digit', month: '2-digit' });
  }
}