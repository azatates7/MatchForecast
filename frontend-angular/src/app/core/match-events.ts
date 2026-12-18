import { Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { toLineupView, transfermarktUrl, type LineupView } from '../core/absences';
import {
  benchAt, commentary, eventHalf, filterCommentary, flowMarkers, halftimePct, isEventPlayer, lineupAt,
  type CommentaryFilter, type CommentaryItem, type FlowPlayer,
} from './match-flow';
import { I18nService } from '../core/i18n/i18n.service';
import { getMatchEvents, getMatchLineups } from '../core/api';
import { isFinished, isLive, timelineRows, type TimelinePlayer } from '../core/match-status';
import { visibleInterval } from './visibility';
import type { MatchEvent, MatchSummary } from '../core/types';

// Canlı maçta olaylar bu aralıkla yeniden sorulur (backend 60 sn önbellekler; maç başına dakikada en fazla 1 API isteği).
const EVENTS_REFRESH_MS = 60_000;

// Olayları oynatırken bir olaydan sonrakine geçiş süresi.
const PLAY_STEP_MS = 1600;

/*
 * Canlı / bitmiş maçın olayları üç görünümde: Maç akışı (zaman şeridi + seçili dakikadaki saha), Anlatım (olaylardan kalıp cümleler) ve Olay çizelgesi (iki yanlı liste).
 * Yalnızca canlı veya bitmiş maçta gösterilir; canlıda dakikada bir yenilenir ve şerit son olayı izler (kullanıcı bir olay seçmediyse). Hata olursa bölüm sessizce gizlenir.
 * Saha resmi 11 ve dizilişten çizilir (/lineups; canlıda açıklanmadıysa olaylarla birlikte yeniden sorulur); resmi 11 yoksa yalnızca şerit gösterilir.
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
  private readonly lineups = signal<LineupView[]>([]);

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
  protected readonly eventList = computed(() => this.events() ?? []);

  // Seçili olay; null iken son olay (canlıda yeni olay gelince onu izler).
  private readonly selected = signal<number | null>(null);
  protected readonly view = signal<'commentary' | 'timeline'>('commentary');
  protected readonly filter = signal<CommentaryFilter>('all');
  protected readonly filters: CommentaryFilter[] = ['all', 'important', 'goals'];
  protected readonly filterKey = { all: 'commentary.all', important: 'commentary.important', goals: 'commentary.goals' } as const;
  protected readonly playing = signal(false);
  private timer: ReturnType<typeof setInterval> | undefined;

  protected readonly index = computed(() => {
    const n = this.eventList().length;
    return Math.min(this.selected() ?? n - 1, n - 1);
  });
  protected readonly items = computed<CommentaryItem[]>(() => {
    this.i18n.lang();
    const events = this.events();
    return events ? commentary(this.match(), events, (k, p) => this.i18n.t(k, p)) : [];
  });
  protected readonly shownItems = computed(() => filterCommentary(this.items(), this.filter()));
  protected readonly markers = computed(() => flowMarkers(this.match(), this.eventList()));
  protected readonly htPct = computed(() => halftimePct(this.match(), this.eventList()));
  protected readonly current = computed(() => this.eventList()[this.index()]);
  protected readonly half = computed(() => (this.current() ? eventHalf(this.current()!) : 1));
  protected readonly currentItem = computed(() => this.items().find(i => i.kind === 'event' && i.index === this.index()) ?? null);
  // Resmi 11'ler seçili olaydan sonraki haliyle (değişiklikler uygulanmış); iki takımın da 11'i yoksa saha çizilmez.
  protected readonly pitch = computed(() => {
    const m = this.match();
    const official = this.lineups().filter(l => l.kind === 'Official');
    const home = official.find(l => l.team === m.homeTeam);
    const away = official.find(l => l.team === m.awayTeam);
    const h = home ? lineupAt(home, 'home', this.eventList(), this.index()) : null;
    const a = away ? lineupAt(away, 'away', this.eventList(), this.index()) : null;
    if (!home || !away || !h || !a)
      return null;

    // Yedekler: seçili olaya kadar oyuna girenler işaretli.
    const bench = [
      { team: home.team, side: 'home' as const, players: benchAt(home, 'home', this.eventList(), this.index()) },
      { team: away.team, side: 'away' as const, players: benchAt(away, 'away', this.eventList(), this.index()) },
    ];
    return { home: h, away: a, bench: bench.some(b => b.players.length > 0) ? bench : [] };
  });

  protected select(index: number): void {
    this.stop();
    this.selected.set(index);
  }

  protected goHalf(half: 1 | 2): void {
    const at = this.eventList().findIndex(e => eventHalf(e) === half);
    if (at >= 0)
      this.select(at);
  }

  // Oynatma: sondaysa baştan başlar, son olayda durur.
  protected togglePlay(): void {
    if (this.playing()) {
      this.stop();
      return;
    }

    if (this.index() >= this.eventList().length - 1)
      this.selected.set(0);

    this.playing.set(true);
    this.timer = setInterval(() => {
      const next = this.index() + 1;
      if (next < this.eventList().length)
        this.selected.set(next);

      if (next >= this.eventList().length - 1)
        this.stop();
    }, PLAY_STEP_MS);
  }

  private stop(): void {
    clearInterval(this.timer);
    this.timer = undefined;
    this.playing.set(false);
  }

  protected spotClass(p: FlowPlayer, side: 'home' | 'away'): string {
    return `flow-spot side-${side}${p.sentOff ? ' is-off' : ''}${p.subbedIn ? ' is-in' : ''}${isEventPlayer(p, this.current(), side) ? ' is-active' : ''}`;
  }

  // Sahada kısa ad: "Kylian Mbappé" → "K. Mbappé"; tek kelime ya da zaten kısaltılmış ad olduğu gibi.
  protected shortName(name: string): string {
    const words = name.trim().split(/\s+/);
    return words.length < 2 || words[0].endsWith('.') ? name : `${words[0][0]}. ${words.slice(1).join(' ')}`;
  }

  protected tmUrl(player: TimelinePlayer): string {
    return transfermarktUrl('player', player.id, player.name, this.i18n.locale());
  }

  constructor() {
    effect(onCleanup => {
      const { id, active, live } = this.state();
      untracked(() => { this.events.set(null); this.lineups.set([]); this.selected.set(null); this.stop(); });
      if (!active) return;
      let cancelled = false;
      let haveLineups = false;
      const load = () => {
        getMatchEvents(id)
          .then(e => { if (!cancelled) this.events.set(e); })
          .catch(() => { /* bölüm gizli kalır */ });
        // Resmi 11 bir kez alınınca değişmez; alınamadıysa (henüz açıklanmadı / hata) sonraki yenilemede tekrar sorulur.
        if (!haveLineups)
          getMatchLineups(id)
            .then(l => {
              if (cancelled || l.length < 2) return;
              haveLineups = true;
              this.lineups.set(l.map(toLineupView));
            })
            .catch(() => { /* saha gösterilmez */ });
      };
      load();
      const stopPolling = live ? visibleInterval(load, EVENTS_REFRESH_MS) : undefined;
      onCleanup(() => { cancelled = true; stopPolling?.(); this.stop(); });
    });
  }
}