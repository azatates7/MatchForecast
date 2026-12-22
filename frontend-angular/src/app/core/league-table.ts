import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchStandings } from '../core/api';
import { liveScoreTone, standingZone, standingZones, type StandingZone } from '../core/absences';
import { isLive } from './match-status';
import { visibleInterval } from './visibility';
import type { LeagueStandings, MatchSummary, StandingRow } from '../core/types';

/*
 * Seçili maçın liginin puan durumu (maçın grubu): geniş ekranda ayrıntının sağında, dar ekranda altında. Maçın iki takımı vurgulu; sol şerit bölgeyi gösterir. Lig usulü olmayan turnuvada (kupa) ya da veri gelmezse bölüm görünmez.
 * Canlı puan durumu: ligde oynanan maç varsa backend anlık skorları işler (live); oynayan takımın yanında skor rozeti, sıra değişiminde ok görünür. Maç değişince tablo boşaltılıp yüklenir; aynı maçta skor / durum değişince ya da tablo canlıyken ya da seçili maç oynanırken dakikada bir yerinde yenilenir (liste yenilemesi aynı maçı yeni nesneyle getirse de istek tekrarlanmaz; ilk istek canlı skorlar işlenmeden dönmüş olsa da tablo yakalar).
 * Kaynak notu (API-Football · 15 dk) yalnızca Admin'e (showSource); canlı notu herkese.
 * React karşılığı: frontend/src/components/LeagueTable.tsx
 */
// Canlı puan durumunun yenilenme aralığı (backend maç listesi canlıyken 1 dk önbellekli).
const LIVE_STANDINGS_MS = 60_000;

@Component({
  selector: 'app-league-table',
  templateUrl: './league-table.html',
})
export class LeagueTable {
  protected readonly i18n = inject(I18nService);
  readonly match = input.required<MatchSummary>();
  readonly showSource = input(false);

  // undefined: yükleniyor (iskelet); null: puan durumu yok (kupa / veri yok), bölüm gizli
  protected readonly standings = signal<LeagueStandings | null | undefined>(undefined);
  protected readonly zones = computed(() => standingZones(this.standings()?.rows.map(r => r.description) ?? []));
  protected readonly skeletonRows = Array.from({ length: 12 }, (_, i) => i);
  protected readonly live = computed(() => this.standings()?.live ?? false);
  private readonly playing = computed(() => isLive(this.match()));
  private readonly key = computed(() => {
    const m = this.match();

    return `${m.id}|${m.status}|${m.homeGoals ?? ''}|${m.awayGoals ?? ''}`;
  });
  private shownId: number | null = null;
  protected readonly scoreTone = liveScoreTone;

  protected isMatchTeam(r: StandingRow): boolean {
    const m = this.match();

    return (r.teamId !== null && (r.teamId === m.homeTeamId || r.teamId === m.awayTeamId)) || r.team === m.homeTeam || r.team === m.awayTeam;
  }

  protected zoneLabel(z: StandingZone): string {
    return this.i18n.t(`standings.zone.${z}`);
  }

  protected rankClass(r: StandingRow): string {
    const zone = standingZone(r.description);

    return zone ? `standings-rank zone-${zone}` : 'standings-rank';
  }

  protected liveTitle(r: StandingRow): string {
    return this.i18n.t('standings.liveTitle', { team: r.team, score: r.liveScore ?? '', vs: r.liveVs ?? '', min: r.liveMinute ?? '' });
  }

  protected moveTitle(change: number): string {
    return this.i18n.t(change > 0 ? 'standings.up' : 'standings.down', { n: Math.abs(change) });
  }

  constructor() {
    effect(onCleanup => {
      this.key();
      const live = this.live() || this.playing();
      const id = untracked(() => this.match().id);
      if (this.shownId !== id)
        untracked(() => this.standings.set(undefined));

      this.shownId = id;
      let cancelled = false;
      const load = () => getMatchStandings(id).then(s => { if (!cancelled) this.standings.set(s ?? null); })
        .catch(() => { if (!cancelled) this.standings.update(prev => prev ?? null); /* ilk yükleme başarısızsa bölüm gizlenir */ });
      load();
      const stopPolling = live ? visibleInterval(load, LIVE_STANDINGS_MS) : undefined;
      onCleanup(() => { cancelled = true; stopPolling?.(); });
    });
  }
}