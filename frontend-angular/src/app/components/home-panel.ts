import { NgTemplateOutlet } from '@angular/common';
import { Component, HostListener, computed, effect, inject, input, output, signal } from '@angular/core';
import { isBlankImage } from '../core/absences';
import { I18nService } from '../core/i18n/i18n.service';
import { getAccuracyRecent, getAccuracySummary } from '../core/api';
import { FEATURED_COUNT, STRONGEST_COUNT, accuracyRate, confidenceGap, favouriteOutcome, featuredCards, rateText, strongestPicks, teamInitials, trendPath, trendPoints } from '../core/home';
import { countdownView, type CountdownView } from '../core/countdown';
import { CountdownBar } from './countdown-bar';
import { minuteLabel } from '../core/match-status';
import { isPlainClick, matchPath } from '../core/match-route';
import type { MessageKey } from '../core/i18n/messages';
import type { AccuracyMatch, AccuracySummary, FeaturedOutcome, MatchSummary, ResultOutcome } from '../core/types';

/*
 * Maç seçilmemişken sağ panel: günün en güçlü 3 tahmini, günün öne çıkan maçları (hazır tahminin 1/X/2 olasılıkları, tıklanınca analiz açılır) ve son 30 günün isabet şeridi. Veriler AI çağırmaz; alınamazsa ilgili bölüm gizlenir.
 * React karşılığı: frontend/src/components/HomePanel.tsx (seçim mantığı ortak: core/home.ts).
 */
@Component({
  selector: 'app-home-panel',
  imports: [NgTemplateOutlet, CountdownBar],
  templateUrl: './home-panel.html',
})
export class HomePanel {
  protected readonly isBlankImage = isBlankImage;
  protected readonly i18n = inject(I18nService);
  // Hazır tahminlerin 1/X/2 olasılıkları (App çeker; maç listesindeki şerit de kullanır). null: yükleniyor.
  readonly outcomes = input<FeaturedOutcome[] | null>(null);
  readonly matches = input.required<MatchSummary[]>();
  readonly now = input.required<number>();
  // Listenin son çekilme zamanı: canlı dakika yenilemeler arasında da ilerlesin (minuteLabel).
  readonly fetchedAt = input.required<number>();
  // Misafirde false: öne çıkan maçlar popüler maçlardan seçilir, misafir popüler maçları görmez.
  readonly showFeatured = input(true);
  // Son değerlendirilen maçlar yeni sekmede açılabilir mi (misafir başka günün maçını açamaz)
  readonly linkRecent = input(true);
  // Ana sayfada logoya basılınca artar (app.ts goHome): isabet özeti yeniden alınır.
  readonly refresh = input(0);
  protected readonly matchPath = matchPath;
  readonly select = output<number>();

  protected readonly steps: [MessageKey, MessageKey][] = [
    ['home.step1Title', 'home.step1Text'],
    ['home.step2Title', 'home.step2Text'],
    ['home.step3Title', 'home.step3Text'],
  ];

  protected readonly featuredLoading = computed(() => this.showFeatured() && this.outcomes() === null);
  protected readonly skeletons = Array.from({ length: FEATURED_COUNT }, (_, i) => i);
  protected readonly bestSkeletons = Array.from({ length: STRONGEST_COUNT }, (_, i) => i);
  protected readonly favourite = favouriteOutcome;
  protected readonly summary = signal<AccuracySummary | null>(null);
  // Yüklenemeyen logolar; bunlar yerine baş harfler gösterilir.
  protected readonly failedLogos = signal<ReadonlySet<string>>(new Set());

  protected logoFailed(src: string) {
    this.failedLogos.update(s => new Set(s).add(src));
  }

  protected readonly cards = computed(() => featuredCards(this.matches(), this.outcomes() ?? [], this.now()));
  protected readonly best = computed(() => strongestPicks(this.matches(), this.outcomes() ?? [], this.now()));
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
  // Çizgi ipucu (React: HomePanel AccuracyTrend): fare / dokunma / ok tuşlarıyla gezilen günün noktası ve balonu.
  protected readonly trendPoints = computed(() => trendPoints(this.summary()?.daily, this.trendW, this.trendH));
  private readonly trendActive = signal<{ index: number; left: number } | null>(null);
  private trendFigure: HTMLElement | null = null;
  protected readonly trendDot = computed(() => {
    const a = this.trendActive();
    const p = a ? this.trendPoints()[a.index] : undefined;

    return p && p.y !== null ? { x: p.x, y: p.y } : null;
  });
  protected readonly trendTip = computed(() => {
    this.i18n.lang();
    const a = this.trendActive();
    const p = a ? this.trendPoints()[a.index] : undefined;
    if (!a || !p)
      return null;

    const date = new Date(`${p.day.date}T00:00:00`).toLocaleDateString(this.i18n.locale(), { day: '2-digit', month: '2-digit' });
    const text = p.day.hitRate == null
      ? this.i18n.t('home.accuracyTipFew', { date, picks: p.day.picks })
      : this.i18n.t('home.accuracyTip', { date, rate: rateText(p.day.hitRate, this.i18n.locale(), this.i18n.lang()), hits: p.day.hits, picks: p.day.picks });

    return { left: a.left, text };
  });

  protected trendShow(index: number, svgRef: Element, fig: HTMLElement) {
    // Şablondaki #trendSvg başvurusu Angular'ın tip denetiminde HTMLElement görünür; gerçekte SVGSVGElement'tir.
    const svg = svgRef as SVGSVGElement;
    const ctm = svg.getScreenCTM();
    const p = this.trendPoints()[index];
    if (!ctm || !p)
      return;

    const pt = svg.createSVGPoint();
    pt.x = p.x;
    pt.y = p.y ?? this.trendH;
    const rect = fig.getBoundingClientRect();
    this.trendFigure = fig;
    // Balon kartın dışına taşmasın: yarı genişliği kadar içeride tutulur.
    this.trendActive.set({ index, left: Math.min(Math.max(pt.matrixTransform(ctm).x - rect.left, 80), Math.max(80, rect.width - 80)) });
  }

  protected trendMove(e: PointerEvent, svgRef: Element, fig: HTMLElement) {
    const svg = svgRef as SVGSVGElement;
    const ctm = svg.getScreenCTM();
    const count = this.trendPoints().length;
    if (!ctm || count < 2)
      return;

    const pt = svg.createSVGPoint();
    pt.x = e.clientX;
    pt.y = e.clientY;
    const x = pt.matrixTransform(ctm.inverse()).x;
    this.trendShow(Math.min(count - 1, Math.max(0, Math.round(x / (this.trendW / (count - 1))))), svgRef, fig);
  }

  protected trendKey(e: KeyboardEvent, svgRef: Element, fig: HTMLElement) {
    const last = this.trendPoints().length - 1;
    const current = this.trendActive()?.index ?? last;
    const next = e.key === 'ArrowLeft' ? current - 1 : e.key === 'ArrowRight' ? current + 1 : e.key === 'Home' ? 0 : e.key === 'End' ? last : null;
    if (e.key === 'Escape')
      this.trendActive.set(null);

    if (next === null)
      return;

    e.preventDefault();
    this.trendShow(Math.min(last, Math.max(0, next)), svgRef, fig);
  }

  protected trendFocus(svgRef: Element, fig: HTMLElement) {
    if (!this.trendActive())
      this.trendShow(this.trendPoints().length - 1, svgRef, fig);
  }

  protected trendHide(e?: PointerEvent) {
    if (!e || e.pointerType === 'mouse')
      this.trendActive.set(null);
  }

  // Dokunmayla açılan balon, çizginin dışına dokununca kapanır.
  @HostListener('document:pointerdown', ['$event'])
  protected onDocumentPointerDown(e: PointerEvent) {
    if (this.trendActive() && !this.trendFigure?.contains(e.target as Node))
      this.trendActive.set(null);
  }
  protected readonly calibration = computed(() => {
    this.i18n.lang();
    const c = this.summary()?.calibration;

    return c?.hitRate == null ? null : this.i18n.t('home.accuracyCalibration', { from: c.from, to: c.to, rate: this.i18n.pct(Math.round(c.hitRate)) });
  });

  protected readonly initials = teamInitials;
  protected readonly round = Math.round;

  // Ortalamalar / tür tabloları: sayı, oran ("%74,6" / "74.6%") ve gerçekleşme − güven farkı (React: HomePanel AccuracyTables).
  protected num(n: number): string {
    return n.toLocaleString(this.i18n.locale());
  }

  protected rateText(v: number | null): string {
    if (v === null)
      return '–';

    const n = v.toLocaleString(this.i18n.locale(), { maximumFractionDigits: 1 });

    return this.i18n.lang() === 'en' ? `${n}%` : `%${n}`;
  }

  protected gapText(hitRate: number | null, confidence: number | null): string {
    const g = confidenceGap(hitRate, confidence);

    return g ? `${g.gap > 0 ? '+' : ''}${g.gap.toLocaleString(this.i18n.locale())}` : '–';
  }

  protected gapClass(hitRate: number | null, confidence: number | null): string {
    return `usage-num ${confidenceGap(hitRate, confidence)?.cls ?? ''}`;
  }

  private readonly summaryLoader = effect(onCleanup => {
    this.refresh();
    let cancelled = false;
    getAccuracySummary().then(data => {
      if (cancelled)
        return;

      this.summary.set(data);
      // Özet yenilenince "Son değerlendirilen maçlar" ilk sayfaya döner.
      this.recentPage.set({ items: data.recent, next: data.recentNext ?? null });
      this.recentCursors.set([null]);
    }).catch(() => {});
    onCleanup(() => { cancelled = true; });
  });

  /*
   * Son değerlendirilen maçlar: 5'erli sayfalar; altta "Önceki" (ilk sayfada yok), sayfa numarası ve "Sonraki" (son sayfada yok).
   * Sayfalama imleçlidir: her sayfa bir önceki sayfanın son satırından sonrasını ister (backend AccuracySummaryController.Page).
   * Açılan sayfaların imleçleri saklanır; "Önceki" bu imleçle sayfayı yeniden ister. Bu arada yeni maç değerlendirildiyse yalnızca ilk sayfaya eklenir, diğer sayfalar kaymaz; silinen satır yalnızca kendi sayfasından düşer.
   * İstek başarısız olursa mevcut sayfa kalır. React karşılığı: HomePanel içindeki RecentMatches.
   */
  protected readonly recentPage = signal<{ items: AccuracyMatch[]; next: string | null }>({ items: [], next: null });
  // recentCursors[i]: (i + 1). sayfayı isteyen imleç; ilk sayfanınki null.
  protected readonly recentCursors = signal<(string | null)[]>([null]);
  protected readonly recentLoading = signal(false);

  protected loadRecent(stack: (string | null)[], section: HTMLElement) {
    this.recentLoading.set(true);
    getAccuracyRecent(stack[stack.length - 1])
      .then(p => {
        this.recentPage.set({ items: p.items, next: p.nextCursor });
        this.recentCursors.set(stack);
        // Uzun sayfanın altındaki düğmeye basıldıysa tablonun başı görünür kalsın.
        if (section.getBoundingClientRect().top < 0)
          section.scrollIntoView({ block: 'start' });
      })
      .catch(() => { /* mevcut sayfa kalır */ })
      .finally(() => this.recentLoading.set(false));
  }

  // Başlamamış maçta köşe rozeti ve aşama çubuğu; canlıda ya da 12 saatten uzakta null.
  protected countdown(c: { match: MatchSummary; outcome: FeaturedOutcome; live: boolean }): CountdownView | null {
    return c.live ? null : countdownView(c.match.kickoff, this.now(), (k, p) => this.i18n.t(k, p), { ready: true, updated: c.outcome.withLineups });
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

  // Değer döndürmez: Angular, dinleyici false dönerse preventDefault çağırır ve Ctrl + tık yeni sekme açamazdı.
  protected openMatch(event: MouseEvent, id: number): void {
    if (isPlainClick(event))
      this.select.emit(id);
  }
}