import { Component, computed, effect, inject, input, output, signal, type OnInit } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { getAccuracySummary, getFeatured } from '../core/api';
import { FEATURED_COUNT, accuracyRate, favouriteOutcome, featuredCards, teamInitials, trendPath } from '../core/home';
import { minuteLabel } from '../core/match-status';
import { matchHash } from '../core/match-route';
import type { MessageKey } from '../core/i18n/messages';
import type { AccuracySummary, FeaturedOutcome, MatchSummary, ResultOutcome } from '../core/types';

/*
 * Maç seçilmemişken sağ panel: nasıl çalışır adımları, günün öne çıkan maçları (hazır tahminin 1/X/2 olasılıkları,
 * tıklanınca analiz açılır) ve son 30 günün isabet şeridi. Veriler AI çağırmaz; alınamazsa ilgili bölüm gizlenir.
 * React karşılığı: frontend/src/components/HomePanel.tsx (seçim mantığı ortak: core/home.ts).
 */
@Component({
  selector: 'app-home-panel',
  templateUrl: './home-panel.html',
})
export class HomePanel implements OnInit {
  protected readonly i18n = inject(I18nService);
  readonly date = input.required<string>();
  readonly matches = input.required<MatchSummary[]>();
  readonly now = input.required<number>();
  // Listenin son çekilme zamanı: canlı dakika yenilemeler arasında da ilerlesin (minuteLabel).
  readonly fetchedAt = input.required<number>();
  // Misafirde false: öne çıkan maçlar popüler maçlardan seçilir, misafir popüler maçları görmez.
  readonly showFeatured = input(true);
  // Son değerlendirilen maçlar yeni sekmede açılabilir mi (misafir başka günün maçını açamaz)
  readonly linkRecent = input(true);
  protected readonly matchHash = matchHash;
  readonly select = output<number>();

  protected readonly steps: [MessageKey, MessageKey][] = [
    ['home.step1Title', 'home.step1Text'],
    ['home.step2Title', 'home.step2Text'],
    ['home.step3Title', 'home.step3Text'],
  ];

  // null: yükleniyor (kart iskeletleri gösterilir)
  private readonly outcomes = signal<FeaturedOutcome[] | null>(null);
  protected readonly featuredLoading = computed(() => this.showFeatured() && this.outcomes() === null);
  protected readonly skeletons = Array.from({ length: FEATURED_COUNT }, (_, i) => i);
  protected readonly favourite = favouriteOutcome;
  protected readonly summary = signal<AccuracySummary | null>(null);

  protected readonly cards = computed(() => featuredCards(this.matches(), this.outcomes() ?? [], this.now()));
  protected readonly rate = computed(() => accuracyRate(this.summary()));
  // İsabet kartı (React: HomePanel içindeki AccuracyCard): 14 günlük çizgi, tür etiketleri, kalibrasyon cümlesi.
  protected readonly trendW = 160;
  protected readonly trendH = 44;
  protected readonly trend = computed(() => trendPath(this.summary()?.daily, this.trendW, this.trendH));
  protected readonly trendDays = computed(() => this.summary()?.daily?.length ?? 0);
  protected readonly trendAria = computed(() => {
    this.i18n.lang();
    const values = (this.summary()?.daily ?? []).map(d => (d.hitRate == null ? '–' : this.i18n.pct(Math.round(d.hitRate)))).join(', ');
    return this.i18n.t('home.accuracyTrendAria', { days: this.trendDays(), values });
  });
  protected readonly calibration = computed(() => {
    this.i18n.lang();
    const c = this.summary()?.calibration;
    return c?.hitRate == null ? null : this.i18n.t('home.accuracyCalibration', { from: c.from, to: c.to, rate: this.i18n.pct(Math.round(c.hitRate)) });
  });

  protected readonly initials = teamInitials;
  protected readonly round = Math.round;

  constructor() {
    effect(onCleanup => {
      const date = this.date();
      if (!this.showFeatured()) {
        this.outcomes.set([]);
        return;
      }
      this.outcomes.set(null);
      let cancelled = false;
      getFeatured(date).then(data => { if (!cancelled) this.outcomes.set(data); }).catch(() => { if (!cancelled) this.outcomes.set([]); });
      onCleanup(() => { cancelled = true; });
    });
  }

  ngOnInit() {
    getAccuracySummary().then(data => this.summary.set(data)).catch(() => {});
  }

  protected minute(m: MatchSummary): string {
    this.i18n.lang();
    return minuteLabel(m, this.fetchedAt(), this.now());
  }

  protected dayMonth(iso: string): string {
    return new Date(iso).toLocaleDateString(this.i18n.locale(), { day: '2-digit', month: '2-digit' });
  }

  protected outcome(o: ResultOutcome): string {
    return this.i18n.t(`accuracy.outcome.${o}`);
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }
}