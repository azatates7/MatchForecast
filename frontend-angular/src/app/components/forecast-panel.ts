import { NgTemplateOutlet } from '@angular/common';
import { SectionNav } from './section-nav';
import { TeamTabs } from './team-tabs';
import { Swipe } from './swipe';
import { Component, ElementRef, computed, effect, inject, input, output, signal, viewChild, type WritableSignal } from '@angular/core';
import { countdownText, countdownView } from '../core/countdown';
import { CountdownBar } from './countdown-bar';
import { I18nService } from '../core/i18n/i18n.service';
import type { AccuracySummary, ForecastResult, MatchCoaches, MatchSummary, MatchWeather, OddsMove, Prediction, ScoreChance } from '../core/types';
import { getAccuracySummary, getMatchCoaches, getSavedForecast } from '../core/api';
import {
  ABSENCE_LABEL, FORM_LABEL, POSITION_LABEL, POSITION_NAME, STRICTNESS_CLASS, STRICTNESS_LABEL, absenceFootnote, groupAbsences, hasAbsenceList,
  countryLabel, flagUrl, refereeStats, sourceLabel, teamContexts, type Absence, type FormResult, type TeamContext,
  accuracyBadge, contextRows, formTip, forecastChange, forecastChangeCard, forecastChangeText, previousMatchText, picksCollapsible, PICKS_COLLAPSED, squadShare,
  expectedGoals, matchLineups, periodSummaries, pitchRows, shortName, squadValueText, stampTime, updatedBeforeMatch, type LineupView,
  kickoffDay, playerInitials, rankLabel, teamLogo, transfermarktUrl, forecastReasons, shareScore, shareText, REASON_ICONS, type ForecastReason, reasonText, reasonsFavorite,
  absenceKeyLabel, favoriteDoubts, favoriteDoubtsText, officialLineupUpdate, swipeTeam, TEAM_TABS_QUERY,
} from '../core/absences';
import { matchUrl } from '../core/match-route';
import { ringDash, titleCase } from '../core/home';
import { MARKET_AGREEMENT, MARKET_DIVERGENCE, MARKET_LABEL, isDivergent, pickMarket } from '../core/market';
import { type AnalysisClosed, analysisClosed, finalScore, finishedLabel, halftimeScore, isFinished, isLive, liveScore, minuteLabel, severeConditions, weatherInfo } from '../core/match-status';
import { MatchEvents } from '../core/match-events';
import { MatchStats } from '../core/match-stats';
import { RecentForm } from '../core/recent-form';
import { PlayerRatings } from '../core/player-ratings';
import { RefereeRecordView } from '../core/referee-record';
import { ForecastSettlement } from '../core/forecast-settlement';
import { SecondHalfPanel } from './second-half-panel';
import { StatsTable } from './stats-table';
import { goalFlash } from '../core/goal-flash';
import { ForecastLoading } from './forecast-loading';

interface ResultBar {
  title: string;
  prefix: string;
  label: string;
  parts: { key: string; name: string; value: number; className: string }[];
}

@Component({
  selector: 'app-forecast-panel',
  imports: [NgTemplateOutlet, CountdownBar, SectionNav, TeamTabs, Swipe, StatsTable, MatchEvents, MatchStats, RecentForm, PlayerRatings, RefereeRecordView, ForecastSettlement, SecondHalfPanel, ForecastLoading],
  templateUrl: './forecast-panel.html',
})
export class ForecastPanel {
  // Eksik oyuncular (React: ForecastPanel içindeki Absences); maç günü resmi açıklamalardan, öncesinde "maç günü netleşir".
  protected readonly absenceLabel = ABSENCE_LABEL;
  protected readonly positionLabel = POSITION_LABEL;
  protected readonly positionName = POSITION_NAME;
  protected readonly matchLineups = matchLineups;
  protected readonly expectedGoals = expectedGoals;
  protected readonly updatedBeforeMatch = updatedBeforeMatch;
  protected readonly periodSummaries = periodSummaries;
  protected readonly pitchRows = pitchRows;
  protected readonly shortName = shortName;
  protected readonly teamLogo = teamLogo;
  protected readonly playerInitials = playerInitials;

  /*
   * Başlıktaki takım sütunları: logo (yoksa baş harfler), lig sırası, teknik direktör ve son 5 maç.
   * Sıra ve form eksik oyuncu aramasından gelir; tahmin yüklenmeden önce yalnızca logo ve ad görünür.
   */
  protected sides(m: MatchSummary, f: ForecastResult | null) {
    const contexts = f?.absences ? teamContexts(f.absences, f.match) : [];
    const side = (name: string, teamId: number | null | undefined, home: boolean, coach: string | null) => {
      const c = contexts.find(x => x.home === home);
      return {
        name,
        teamId: teamId ?? null,
        logo: teamLogo(teamId),
        initials: playerInitials(name),
        rank: c?.position != null ? rankLabel(c.position, this.i18n.locale()) : null,
        context: c ?? null,
        coach,
      };
    };
    return [
      side(m.homeTeam, m.homeTeamId, true, this.coaches()?.home ?? f?.coaches?.home ?? null),
      side(m.awayTeam, m.awayTeamId, false, this.coaches()?.away ?? f?.coaches?.away ?? null),
    ];
  }

  // Transfermarkt bağlantısı (oyuncu fotoğrafı, kulüp logosu, hoca adı); kulüp ve hoca backend'e, numarasız oyuncu doğrudan aramaya gider.
  protected tmUrl(kind: 'player' | 'team' | 'coach', apiId: number | null, name: string): string {
    return transfermarktUrl(kind, apiId, name, this.i18n.locale());
  }

  // Başlamamış maçta kalan süre ("Başlamasına 38 dk"); canlı / bitmiş / 12 saatten uzakta null.
  protected untilKickoff(m: MatchSummary): string | null {
    return this.score(m) || this.finalScore(m) ? null : countdownText(m.kickoff, this.now() ?? Date.now(), (k, p) => this.i18n.t(k, p));
  }

  // Köşe rozeti ve aşama çubuğu (başlamamış maçta, 12 saat kala başlar).
  protected countdown(m: MatchSummary) {
    if (!this.untilKickoff(m)) return null;
    const f = this.forecast();
    const official = (f?.lineups ?? []).some(l => l.kind === 'Official');
    return countdownView(m.kickoff, this.now() ?? Date.now(), (k, p) => this.i18n.t(k, p), iso => this.checkedAt(iso),
      { published: official, updatedAt: official && !f?.lineupsAfterForecast ? f?.generatedAt : null });
  }

  // Ortadaki gün etiketi: Bugün / Yarın / kısa tarih.
  protected kickoffDayLabel(m: MatchSummary): string {
    const d = kickoffDay(m.kickoff, this.now() ?? Date.now(), this.i18n.locale());
    return 'key' in d ? this.i18n.t(d.key) : d.text;
  }
  protected hasProbable(lineups: LineupView[]): boolean {
    return lineups.some(l => l.kind === 'Probable');
  }

  protected noLineups(lineups: LineupView[]): boolean {
    return lineups.every(l => l.kind === null);
  }

  // Muhtemel skor satırları: önce ilk yarı (varsa), sonra maç sonu.
  protected likelyRows(f: ForecastResult): { title: string; scores: ScoreChance[] }[] {
    const rows: { title: string; scores: ScoreChance[] }[] = [];
    if (f.outcomes.likelyFirstHalfScores?.length) rows.push({ title: this.i18n.t('outcome.firstHalf'), scores: f.outcomes.likelyFirstHalfScores });
    if (f.outcomes.likelyScores?.length) rows.push({ title: this.i18n.t('outcome.fullTime'), scores: f.outcomes.likelyScores });
    return rows;
  }

  protected xgNum(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  protected readonly absenceFootnote = absenceFootnote;
  protected readonly hasAbsenceList = hasAbsenceList;
  protected readonly sourceLabel = sourceLabel;

  /*
   * Öne çıkan tahmin kartındaki gerekçe ("Juventus neden favori ?"): favoriyi üstün kılan en belirgin 3 bilgi (veri ve metin core/absences).
   * React: ForecastPanel içindeki Highlight. Ayrıntılar (bağlam, hakem, eksikler, kadrolar) aşağıda, her zaman açık.
   */

  // Öne çıkan tahmin kartı: olasılık halkası (yarıçap, core/home ringDash) ve "Muhtemel skor 2-1 · 10 tahminin en güçlüsü".
  protected readonly ringR = 30;
  protected readonly ringDash = ringDash;
  protected readonly reasonIcons = REASON_ICONS;
  protected highlightMeta(f: ForecastResult): string[] {
    const score = shareScore(f);
    const n = f.predictions.length;
    return [score ? this.i18n.t('highlight.score', { score }) : null, n > 1 ? this.i18n.t('highlight.ofN', { n }) : null]
      .filter((x): x is string => !!x);
  }

  protected reasonsTitle(f: ForecastResult): string {
    const favorite = reasonsFavorite(f).team;
    return favorite ? this.i18n.t('reasons.titleTeam', { team: favorite }) : this.i18n.t('reasons.titleDraw');
  }

  protected reasons(f: ForecastResult): { kind: ForecastReason['kind']; text: string }[] {
    return forecastReasons(f).map(r => ({ kind: r.kind, text: reasonText(r, this.i18n.t.bind(this.i18n)) }));
  }

  /**
   * Favorinin şüpheli kilit oyuncuları için "Belirsiz" notu; şüpheli kilit oyuncu yoksa null.
   */
  protected doubtsText(f: ForecastResult): string | null {
    const d = favoriteDoubts(f);

    return d ? favoriteDoubtsText(d, this.i18n.t.bind(this.i18n)) : null;
  }

  /*
   * Paylaş: telefonda sistemin paylaşım menüsü (WhatsApp, mesaj…; Web Share API), yoksa metin + bağlantı panoya kopyalanır.
   * Metin (core/absences shareText): maç adı, bugün / yarın ve saat, muhtemel maç sonu skoru. Bağlantıyı açanın yetkisini API denetler.
   */
  protected readonly shareCopied = signal(false);
  protected share(f: ForecastResult) {
    const url = matchUrl(f.match.id);
    const teams = `${f.match.homeTeam} – ${f.match.awayTeam}`;
    const text = shareText(f, this.i18n.t.bind(this.i18n), this.i18n.locale());
    if (navigator.share) {
      navigator.share({ title: teams, text, url }).catch(() => undefined); // Kullanıcı kapattıysa sessiz
      return;
    }
    navigator.clipboard?.writeText(`${text}\n${url}`).then(() => {
      this.shareCopied.set(true);
      setTimeout(() => this.shareCopied.set(false), 1500);
    }, () => undefined);
  }

  // Piyasa karşılaştırması (React: ForecastPanel içindeki Market); deneme aşaması, yalnızca Admin'e gelir.
  protected readonly marketLabel = MARKET_LABEL;
  protected readonly marketDivergence = MARKET_DIVERGENCE;
  protected readonly isDivergent = isDivergent;
  protected odd(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  // Hakem ve kart eğilimi (React: ForecastPanel içindeki Referee). Yalnızca bulunan bilgiler gösterilir.
  protected readonly strictnessLabel = STRICTNESS_LABEL;
  protected readonly strictnessClass = STRICTNESS_CLASS;
  protected readonly refereeStats = refereeStats;
  protected readonly flagUrl = flagUrl;
  protected readonly countryLabel = countryLabel;

  /*
   * Maç bağlamı: takımların formu (son 5, lig sırası, sahaya göre gol ortalamaları; API-Football) ve dinlenme süresi. Eksik oyuncu aramasıyla aynı aramadan gelir; yalnızca bulunan bilgiler gösterilir, hiç bilgi yoksa bölüm çıkmaz.
   */

  protected context(f: ForecastResult) {
    const teams = teamContexts(f.absences, f.match);
    if (teams.length === 0) return null;
    const home = teams.find(c => c.home);
    const away = teams.find(c => !c.home);
    const rows = contextRows(home, away, this.i18n.t.bind(this.i18n), this.i18n.locale());
    return {
      home, away,
      top: rows.filter(r => r.key === 'context.row.position'),
      rest: rows.filter(r => r.key !== 'context.row.position' && r.key !== 'context.row.next'),
      next: rows.filter(r => r.key === 'context.row.next'), // Dinlenme satırından sonra gösterilir
      hasForm: teams.some(c => c.form.length > 0),
      hasRest: teams.some(c => c.restDays !== null),
      squad: squadShare(home, away),
    };
  }

  protected readonly forecastChange = forecastChange;
  protected previousText(c: TeamContext): string | null {
    return previousMatchText(c, this.i18n.t.bind(this.i18n));
  }

  protected changeCard(f: ForecastResult) {
    return forecastChangeCard(f, this.i18n.t.bind(this.i18n), n => this.i18n.pct(n));
  }

  protected changeText(f: ForecastResult): string | null {
    return forecastChangeText(f, this.i18n.t.bind(this.i18n), n => this.i18n.pct(n));
  }

  protected formLetter(r: FormResult): string {
    return this.i18n.t(FORM_LABEL[r]);
  }

  protected formTip(r: FormResult, m: TeamContext['recent'][number] | undefined): string {
    return formTip(r, m, this.i18n.t.bind(this.i18n), this.i18n.locale());
  }

  protected squadText(eur: number): string {
    return squadValueText(eur, this.i18n.locale());
  }

  // En olası tahminler: uzun listede ilk 3 (maç değişince yeniden kapanır, matchReset); piyasa satırı (misafir dışında herkes).
  protected readonly picksCollapsible = picksCollapsible;
  protected readonly picksCollapsed = PICKS_COLLAPSED;
  protected readonly picksOpen = signal(false);
  protected readonly pickMarket = pickMarket;
  protected readonly marketAgreement = MARKET_AGREEMENT;
  protected hasPickMarket(f: ForecastResult): boolean {
    return f.predictions.some(p => pickMarket(p, f.market) !== null);
  }
  protected oddText(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }
  protected marketTag(diff: number): string {
    return Math.abs(diff) < MARKET_AGREEMENT
      ? this.i18n.t('market.pickAgree')
      : this.i18n.t('market.pickDiff', { n: `${diff > 0 ? '+' : '−'}${Math.abs(diff)}` });
  }

  // İsabet rozeti: ana sayfa isabet özeti sayfa başına bir kez okunur (backend 1 saat önbellekte tutar); hata: rozet yok.
  private static accuracyRequest: Promise<AccuracySummary | null> | null = null;
  private readonly accuracySummary = signal<AccuracySummary | null>(null);
  protected accuracy(top: Prediction | undefined) {
    return accuracyBadge(this.accuracySummary(), top);
  }

  constructor() {
    ForecastPanel.accuracyRequest ??= getAccuracySummary().catch(() => null);
    ForecastPanel.accuracyRequest.then(s => this.accuracySummary.set(s));
  }

  // Maç değişince tahmin listesi yeniden kısalır, takım sekmeleri ilk takıma döner.
  private readonly picksReset = effect(() => {
    this.match()?.id;
    this.picksOpen.set(false);
    this.absenceTeam.set(0);
    this.lineupTeam.set(0);
  });

  /*
   * Sabit başlık: maç başlığı ekranın üstünden çıkmaya başlar başlamaz (aşağı kaydırma başlayınca) görünür; threshold 1 ile başlığın tamamı görünürken gizli (CSS telefonda ve geniş masaüstünde gösterir).
   * Başlık maç değişince yeniden çizildiği için gözlemci her başlık öğesine yeniden bağlanır.
   */
  private readonly fixtureHead = viewChild<ElementRef<HTMLElement>>('fixtureHead');
  protected readonly stuck = signal(false);
  private readonly stickyObserver = effect(onCleanup => {
    const el = this.fixtureHead()?.nativeElement;
    if (!el || typeof IntersectionObserver === 'undefined') return;
    const io = new IntersectionObserver(([e]) => this.stuck.set(e.intersectionRatio < 1 && e.boundingClientRect.top < 0), { threshold: [0, 1] });
    io.observe(el);
    onCleanup(() => { io.disconnect(); this.stuck.set(false); });
  });

  protected stickyMain(m: MatchSummary): string {
    const f = finalScore(m) ?? this.score(m);
    return f ? `${f[0]} – ${f[1]}` : this.checkedAt(m.kickoff);
  }

  protected stickySub(m: MatchSummary): string {
    return finalScore(m) ? this.finished(m) : this.score(m) ? this.minute(m) : this.untilKickoff(m) ?? this.kickoffDayLabel(m);
  }

  protected refereeNum(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { maximumFractionDigits: 2 });
  }

  protected absences(f: ForecastResult) {
    return f.absences ? groupAbsences(f.match, f.absences.players, f.absences.form) : [];
  }

  // Telefonda gösterilen takım (eksik oyuncular ve ilk 11 sekmeleri); genişte iki takım birlikte görünür. Maç değişince ilk takıma döner (picksReset).
  protected readonly absenceTeam = signal(0);
  protected readonly lineupTeam = signal(0);

  protected absenceTabs(groups: { team: string; absences: Absence[] }[]) {
    return groups.map(g => ({ name: g.team, badge: g.absences.length || null }));
  }

  // Telefonda sola / sağa kaydırınca diğer takım; uçta hareket bölüm geçişine kalır (Swipe).
  private teamSwipe(team: WritableSignal<number>) {
    return (dir: 'left' | 'right') => {
      const next = matchMedia(TEAM_TABS_QUERY).matches ? swipeTeam(team(), 2, dir) : null;
      if (next !== null)
        team.set(next);

      return next !== null;
    };
  }

  protected readonly absenceSwipe = this.teamSwipe(this.absenceTeam);
  protected readonly lineupSwipe = this.teamSwipe(this.lineupTeam);
  protected readonly officialLineupUpdate = officialLineupUpdate;

  protected lineupTabs(lineups: LineupView[]) {
    return lineups.map(l => ({ name: l.team, badge: l.formation }));
  }

  protected outAbsences(list: Absence[]): Absence[] {
    return list.filter(a => a.kind !== 'doubtful');
  }

  protected doubtfulAbsences(list: Absence[]): Absence[] {
    return list.filter(a => a.kind === 'doubtful');
  }

  // Şablon bağlamından gelen listeyi türler (ngTemplateOutlet bağlamı any).
  protected asAbsences(list: unknown): Absence[] {
    return list as Absence[];
  }

  // Takım başlığındaki özet: "4 eksik · 1 şüpheli"; sıfır olan atlanır.
  protected absenceCounts(list: Absence[]): string {
    const out = this.outAbsences(list).length;
    const doubtful = list.length - out;

    return [out > 0 ? this.i18n.t('absences.countOut', { n: out }) : null, doubtful > 0 ? this.i18n.t('absences.countDoubtful', { n: doubtful }) : null]
      .filter(Boolean).join(' · ');
  }

  protected keyLabel(a: Absence): string | null {
    return absenceKeyLabel(a, this.i18n.t.bind(this.i18n));
  }

  // Mevki rozetinin ipucu: tam mevki adı ve (varsa) forma numarası.
  protected positionTitle(a: Absence): string {
    const t = this.i18n.t.bind(this.i18n);
    const parts = a.position ? [t(POSITION_NAME[a.position])] : [];
    if (a.number !== null) parts.push(t('absences.number', { n: a.number }));
    return parts.join(' · ');
  }

  // Oran hareketi: yalnızca resmi 11 açıklandıktan sonra (tahmin yenilenince) ve ilk orandan değişen satırlar için.
  protected oddsMoves(f: ForecastResult): OddsMove[] {
    return (f.lineups ?? []).some(l => l.kind === 'Official') ? f.market?.movement ?? [] : [];
  }

  protected moveOf(moves: OddsMove[], key: string): OddsMove | undefined {
    return moves.find(x => x.key === key);
  }

  // Eksik taraması / resmi 11 saati; bugünden eskiyse gün-ay ile (gece taraması bugünün saati sanılmasın).
  protected stamp(iso: string): string {
    return stampTime(iso, this.i18n.locale());
  }

  protected checkedAt(iso: string): string {
    return new Date(iso).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }

  readonly match = input<MatchSummary | null>(null);
  readonly forecast = input<ForecastResult | null>(null);
  readonly loading = input(false);
  readonly error = input<string>();
  /** false: hata sonrası "Tekrar dene" gizlenir (misafir) */
  readonly canRetry = input(true);
  /** true: "Yeniden analiz et" gösterilir (yalnızca Admin; tahmini yeniden üretir, AI maliyeti var) */
  readonly canReanalyze = input(false);
  /** true: analizi kapalı maçta (bitti, 60. dk geçti…) kayıtlı son tahmin istenebilir (accuracy.view; Admin) */
  readonly canSeeSaved = input(false);
  // Adreste bir maç var (bağlantı / sayfa yenileme) ama bilgisi henüz gelmedi: boş ekran yerine "yükleniyor".
  readonly pending = input(false);
  // Bitmiş / ertelenmiş / 60. dakikayı geçmiş maçta analiz yok: yalnızca olaylar ve not; düğmeler gizlenir.
  protected readonly isFinished = isFinished;
  protected readonly isLive = isLive;

  protected readonly closed = computed(() => {
    const m = this.match();
    return m ? analysisClosed(m, this.now() ?? Date.now()) : null;
  });
  protected readonly retryable = computed(() => this.canRetry() && !this.closed());

  /*
   * Analizi kapalı maçta Admin'in istediği kayıtlı son tahmin, maç numarasıyla (maç değişince geçersiz); f null: kayıt yok.
   * Gösterilen tahmin (shown): açık maçta güncel tahmin, kapalı maçta kayıtlı tahmin (istendiyse). React: ForecastPanel savedState.
   */
  private readonly savedState = signal<{ id: number; f: ForecastResult | null; loading: boolean } | null>(null);
  protected readonly savedFor = computed(() => {
    const s = this.savedState();
    return s && s.id === this.match()?.id ? s : null;
  });
  protected readonly shown = computed(() => (this.closed() ? this.savedFor()?.f ?? null : this.forecast()));

  protected loadSaved(id: number) {
    this.savedState.set({ id, f: null, loading: true });
    const done = (f: ForecastResult | null) => this.savedState.update(cur => (cur?.id === id ? { id, f, loading: false } : cur));
    getSavedForecast(id).then(r => done(r ?? null), () => done(null));
  }

  protected dateTime(iso: string): string {
    return new Date(iso).toLocaleString(this.i18n.locale(), { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
  }

  protected closedNote(c: AnalysisClosed): string {
    return this.i18n.t(`forecast.closed.${c}`);
  }
  /**
   * true: maç bilgisi güncel listeden geliyor; canlı skor ve dakika gösterilir. Tahmindeki maç bilgisi üretim anının kopyası olduğu için (ör. başka günün bağlantısı) eski skor/dakika gösterilmesin diye false verilir.
   */
  readonly live = input(false);
  /** Maç listesinin çekildiği an ve ekran saati (ms): canlı maçın dakikasını ilerletmek için */
  readonly fetchedAt = input<number>();
  readonly now = input<number>();

  /*
   * Teknik direktör tahminden bağımsız okunur (bitmiş / analizi kapalı / tahmini olmayan maçta da görünür). Maç başlayınca bir kez daha okunur: resmi 11'deki ad (maça özel) API-Football'un kariyer kaydından önce gelir.
   */
  protected readonly coaches = signal<MatchCoaches | null>(null);
  private readonly coachKey = computed(() => {
    const m = this.match();
    return m ? `${m.id}:${m.status !== 'NS' && m.status !== 'TBD'}` : null;
  });
  private readonly coachLoader = effect(onCleanup => {
    const key = this.coachKey();
    if (key === null) return;
    let cancelled = false;
    getMatchCoaches(Number(key.split(':')[0])).then(c => { if (!cancelled) this.coaches.set(c ?? null); }).catch(() => { /* tahmindeki ad kalır */ });
    onCleanup(() => { cancelled = true; this.coaches.set(null); });
  });

  // Canlı skor değişince başlıktaki skor birkaç saniye büyüyüp küçülür ve "Gol!" rozeti görünür.
  private readonly goals = goalFlash(() => {
    const m = this.match();
    return m && this.live() ? [m] : [];
  });
  protected readonly goal = computed(() => this.goals().size > 0);

  protected score(m: MatchSummary) {
    return this.live() ? liveScore(m) : null;
  }

  // Bitmiş maç: saat yerine skor, altında "MS" ve İY skoru (canlı durumundan bağımsız; bağlantıyla açılan maçta da).
  protected readonly finalScore = finalScore;

  protected finished(m: MatchSummary): string {
    this.i18n.lang();
    return finishedLabel(m);
  }

  // Başlama saatindeki hava (tahminle gelir): simge + metin, rüzgâr, yağış; zorlu koşullar ayrı etiket.
  protected weatherLine(w: MatchWeather): string {
    const info = weatherInfo(w.weatherCode);
    const parts = [`${info.icon} ${Math.round(w.temperature)}°C`, this.i18n.t(info.key), this.i18n.t('weather.wind', { speed: Math.round(w.windSpeed) })];
    if (w.precipitation > 0) parts.push(this.i18n.t('weather.rain', { mm: w.precipitation.toLocaleString(this.i18n.locale()) }));
    return parts.join(' · ');
  }

  // Uyarı rozetinde başlık yazımı: "Zorlu Hava: Aşırı Soğuk"; açıklama cümlesinde (title) küçük harf kalır.
  protected severeTitle(w: MatchWeather): string {
    return titleCase(severeConditions(w), this.i18n.locale());
  }

  protected severe(w: MatchWeather): string {
    this.i18n.lang();
    return severeConditions(w);
  }

  // minuteLabel o anki dili kullanır; lang() okunur ki dil değişince etiket yeniden hesaplansın.
  // İkinci yarıdan itibaren skorun altında "(İY 3-1)".
  // Bitmiş maçın başlangıç günü (ör. 16 Aralık 2026).
  protected startDate(m: MatchSummary): string {
    return new Date(m.kickoff).toLocaleDateString(this.i18n.locale(), { day: 'numeric', month: 'long', year: 'numeric' });
  }

  protected halftime(m: MatchSummary): string | null {
    const score = halftimeScore(m);
    return score ? this.i18n.t('fixture.halftime', { score }) : null;
  }

  protected minute(m: MatchSummary): string {
    this.i18n.lang();
    return minuteLabel(m, this.fetchedAt() ?? Date.now(), this.now() ?? Date.now());
  }

  readonly retry = output<void>();
  // İkinci yarı analizi üretilince güncel tahmin üst bileşene verilir (ekrandaki tahmin yenilenir).
  readonly forecastUpdate = output<ForecastResult>();

  protected readonly i18n = inject(I18nService);

  /*
   * 1 / X / 2 olasılıkları tek çubukta; parçalar toplamı 100 olduğu için yan yana dizilir.
   * Dar parçaya yazı sığmadığı için (%12 altı) çubuğun altında üç değeri de gösteren bir satır her zaman bulunur.
   */
  protected resultBars(f: ForecastResult): ResultBar[] {
    const o = f.outcomes;
    const i18n = this.i18n;
    const bar = (title: string, prefix: string, home: number, draw: number, away: number): ResultBar => ({
      title,
      prefix,
      label: `${title}: ${prefix} 1 ${i18n.pct(home)}, ${prefix} X ${i18n.pct(draw)}, ${prefix} 2 ${i18n.pct(away)}`,
      parts: [
        { key: '1', name: i18n.t('outcome.home'), value: home, className: 'seg-home' },
        { key: 'X', name: i18n.t('outcome.draw'), value: draw, className: 'seg-draw' },
        { key: '2', name: i18n.t('outcome.away'), value: away, className: 'seg-away' },
      ],
    });

    // Zaman sırasıyla: önce ilk yarı, sonra maç sonucu.
    const bars: ResultBar[] = [];
    if (o.firstHalfHome != null && o.firstHalfDraw != null && o.firstHalfAway != null)
      bars.push(bar(i18n.t('outcome.firstHalf'), i18n.t('outcome.firstHalfShort'), o.firstHalfHome, o.firstHalfDraw, o.firstHalfAway));
    bars.push(bar(i18n.t('outcome.fullTime'), i18n.t('outcome.fullTimeShort'), o.home, o.draw, o.away));
    return bars;
  }
}