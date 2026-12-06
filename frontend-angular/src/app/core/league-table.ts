import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchStandings } from '../core/api';
import { standingZone } from '../core/absences';
import type { LeagueStandings, MatchSummary, StandingRow } from '../core/types';

/*
 * Seçili maçın liginin puan durumu (maçın grubu): geniş ekranda ayrıntının sağında, dar ekranda altında. Maçın iki takımı
 * vurgulu; sol şerit bölgeyi gösterir. Lig usulü olmayan turnuvada (kupa) ya da veri gelmezse bölüm görünmez. Liste
 * yenilemesi aynı maçı yeni nesneyle getirse de yükleme yalnızca maç değişince yeniden başlar.
 * React karşılığı: frontend/src/components/LeagueTable.tsx
 */
@Component({
  selector: 'app-league-table',
  templateUrl: './league-table.html',
})
export class LeagueTable {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();

  protected readonly standings = signal<LeagueStandings | null>(null);
  private readonly id = computed(() => this.match().id);

  protected isMatchTeam(r: StandingRow): boolean {
    const m = this.match();
    return (r.teamId !== null && (r.teamId === m.homeTeamId || r.teamId === m.awayTeamId)) || r.team === m.homeTeam || r.team === m.awayTeam;
  }

  protected rankClass(r: StandingRow): string {
    const zone = standingZone(r.description);
    return zone ? `standings-rank zone-${zone}` : 'standings-rank';
  }

  constructor() {
    effect(onCleanup => {
      const id = this.id();
      untracked(() => this.standings.set(null));
      let cancelled = false;
      getMatchStandings(id).then(s => { if (!cancelled) this.standings.set(s ?? null); }).catch(() => { /* bölüm gizli kalır */ });
      onCleanup(() => { cancelled = true; });
    });
  }
}