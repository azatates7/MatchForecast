import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import type { ForecastResult, MatchCoaches, MatchSummary, MatchWeather, ScoreChance } from '../core/types';
import { getMatchCoaches } from '../core/api';
import {
  ABSENCE_LABEL, FORM_LABEL, FORM_NAME, POSITION_LABEL, POSITION_NAME, STRICTNESS_CLASS, STRICTNESS_LABEL, absenceFootnote, groupAbsences, hasAbsenceList,
  countryLabel, flagUrl, hasFormLine, refereeStats, sourceLabel, teamContexts, type Absence, type TeamContext,
  expectedGoals, matchLineups, periodSummaries, pitchRows, shortName, squadValueText, updatedBeforeMatch, type LineupView,
  kickoffDay, playerInitials, rankLabel, teamLogo, transfermarktUrl, forecastReasons, shareScore, REASON_ICONS, type ForecastReason, absentNamesText, reasonsFavorite, type AbsentSide,
} from '../core/absences';
import { matchUrl } from '../core/match-route';
import { ringDash } from '../core/home';
import { MARKET_DIVERGENCE, MARKET_LABEL, isDivergent } from '../core/market';
import { type AnalysisClosed, analysisClosed, finalScore, finishedLabel, halftimeScore, isFinished, isLive, liveScore, minuteLabel, severeConditions, weatherInfo } from '../core/match-status';
import { MatchEvents } from '../core/match-events';
import { MatchStats } from '../core/match-stats';
import { RecentForm } from '../core/recent-form';
import { PlayerRatings } from '../core/player-ratings';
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
  imports: [NgTemplateOutlet, StatsTable, MatchEvents, MatchStats, RecentForm, PlayerRatings, ForecastSettlement, SecondHalfPanel, ForecastLoading],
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
        form: c?.form ?? [],
        coach,
      };
    };
    return [
      side(m.homeTeam, m.homeTeamId, true, this.coaches()?.home ?? f?.coaches?.home ?? null),
      side(m.awayTeam, m.awayTeamId, false, this.coaches()?.away ?? f?.coaches?.away ?? null),
    ];
  }

  // Transfermarkt bağlantısı (oyuncu fotoğrafı / kulüp logosu); numara yoksa doğrudan arama.
  protected tmUrl(kind: 'player' | 'team', apiId: number | null, name: string): string {
    return transfermarktUrl(kind, apiId, name, this.i18n.locale());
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

  // Maçın paylaşılabilir adresini (#match/<id>) panoya kopyalar; herkese görünür. Açan kişinin yetkisini API denetler.
  protected readonly linkCopied = signal(false);
  protected copyLink(id: number) {
    navigator.clipboard?.writeText(matchUrl(id)).then(() => {
      this.linkCopied.set(true);
      setTimeout(() => this.linkCopied.set(false), 1500);
    }, () => undefined);
  }

  /*
   * Öne çıkan tahmin kartındaki gerekçe ("Juventus neden favori ?"): en belirgin 3 bilgi (veri core/absences.forecastReasons).
   * React: ForecastPanel içindeki Highlight. Ayrıntılar (bağlam, hakem, eksikler, kadrolar) aşağıda katlanır bölümde; telefonda (≤ 760px) kapalı başlar.
   */
  protected readonly detailsOpen = !globalThis.matchMedia?.('(max-width: 760px)').matches;

  // Öne çıkan tahmin kartı: olasılık halkası (yarıçap, core/home ringDash) ve "Muhtemel skor 2-1 · 10 tahminin en güçlüsü".
  protected readonly ringR = 30;
  protected readonly ringDash = ringDash;
  protected readonly reasonIcons = REASON_ICONS;
  protected highlightMeta(f: ForecastResult): string {
    const score = shareScore(f);
    const n = f.predictions.length;
    return [score ? this.i18n.t('highlight.score', { score }) : null, n > 1 ? this.i18n.t('highlight.ofN', { n }) : null]
      .filter(Boolean).join(' · ');
  }

  protected reasonsTitle(f: ForecastResult): string {
    const favorite = reasonsFavorite(f).team;
    return favorite ? this.i18n.t('reasons.titleTeam', { team: favorite }) : this.i18n.t('reasons.titleDraw');
  }

  protected reasons(f: ForecastResult): { kind: ForecastReason['kind']; text: string }[] {
    return forecastReasons(f).map(r => ({ kind: r.kind, text: this.reasonText(r) }));
  }

  private reasonText(r: ForecastReason): string {
    const t = this.i18n.t.bind(this.i18n);
    const locale = this.i18n.locale();
    switch (r.kind) {
      case 'favorite':
        return r.team ? t('reasons.favoriteTeam', { team: r.team, pct: r.pct }) : t('reasons.favoriteDraw', { pct: r.pct });
      case 'form': {
        const form = (x: typeof r.home) => t('reasons.formTally', { w: x.w, d: x.d, l: x.l });
        return t('reasons.form', { home: r.home.team, homeForm: form(r.home), away: r.away.team, awayForm: form(r.away) });
      }
      case 'absences': {
        // "Juventus 8 (Bremer, Milik, Cabal +5)"; kesin eksiği olmayan takım "… yok".
        const side = (x: AbsentSide) => x.count > 0
          ? t('reasons.absentTeam', { team: x.team, count: x.count, names: absentNamesText(x) })
          : t('reasons.absentNone', { team: x.team });
        return t('reasons.absences', { home: side(r.home), away: side(r.away) });
      }
      case 'squadValue':
        return t('reasons.squadValue', {
          home: r.home.team, homeValue: squadValueText(r.home.eur, locale), away: r.away.team, awayValue: squadValueText(r.away.eur, locale),
        });
      case 'position':
        return t('reasons.position', { home: r.home.team, homePos: r.home.position, away: r.away.team, awayPos: r.away.position });
    }
  }

  /*
   * Paylaş: telefonda sistemin paylaşım menüsü (WhatsApp, mesaj…; Web Share API), yoksa metin + bağlantı panoya kopyalanır.
   * Metin: takımlar, en olası tahmin ve muhtemel maç sonu skoru. Bağlantıyı açanın yetkisini API denetler.
   */
  protected readonly shareCopied = signal(false);
  protected share(f: ForecastResult) {
    const url = matchUrl(f.match.id);
    const teams = `${f.match.homeTeam} – ${f.match.awayTeam}`;
    const top = f.predictions[0];
    const score = shareScore(f);
    const text = [
      top ? this.i18n.t('share.text', { teams, pick: `${this.i18n.loc(top.label)} (${this.i18n.pct(top.confidence)})` }) : this.i18n.t('share.textNoPick', { teams }),
      score ? this.i18n.t('share.score', { score }) : null,
    ].filter(Boolean).join(' · ');
    if (navigator.share) {
      navigator.share({ title: teams, text, url }).catch(() => undefined); // kullanıcı kapattıysa sessiz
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
   * Maç bağlamı: takımların formu (son 5, lig sırası, sahaya göre gol ortalamaları; API-Football) ve dinlenme süresi. Eksik oyuncu
   * aramasıyla aynı aramadan gelir; yalnızca bulunan bilgiler gösterilir, hiç bilgi yoksa bölüm çıkmaz.
   */
  protected readonly formLabel = FORM_LABEL;
  protected readonly formName = FORM_NAME;

  protected context(f: ForecastResult) {
    const teams = teamContexts(f.absences, f.match);
    return { any: teams.length > 0, form: teams.filter(hasFormLine), rest: teams.filter(c => c.restDays !== null) };
  }

  protected contextDetails(c: TeamContext): string {
    const t = this.i18n.t.bind(this.i18n);
    const num = (n: number) => n.toLocaleString(this.i18n.locale(), { maximumFractionDigits: 2 });
    const parts: string[] = [];
    if (c.position !== null) parts.push(t('context.position', { n: c.position }));
    if (c.goalsFor !== null || c.goalsAgainst !== null) {
      const goals = [
        c.goalsFor !== null ? t('context.scored', { n: num(c.goalsFor) }) : null,
        c.goalsAgainst !== null ? t('context.conceded', { n: num(c.goalsAgainst) }) : null,
      ].filter(Boolean).join(' / ');
      const matches = c.venueMatches !== null ? ` ${t('context.venueMatches', { n: c.venueMatches })}` : '';
      parts.push(`${t(c.home ? 'context.venueHome' : 'context.venueAway')} ${goals}${matches}`);
    }
    if (c.squadValue !== null) parts.push(t('context.squadValue', { value: squadValueText(c.squadValue, this.i18n.locale()) }));
    return parts.join(' · ');
  }

  protected refereeNum(n: number): string {
    return n.toLocaleString(this.i18n.locale(), { maximumFractionDigits: 2 });
  }

  protected absences(f: ForecastResult) {
    return f.absences ? groupAbsences(f.match, f.absences.players) : [];
  }

  // Mevki rozetinin ipucu: tam mevki adı ve (varsa) forma numarası.
  protected positionTitle(a: Absence): string {
    const t = this.i18n.t.bind(this.i18n);
    const parts = a.position ? [t(POSITION_NAME[a.position])] : [];
    if (a.number !== null) parts.push(t('absences.number', { n: a.number }));
    return parts.join(' · ');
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
  /** true: yalnızca yöneticiye gösterilen bölümler (API-Football son 5 maç tablosu) açılır; asıl kontrol API'dedir. */
  readonly showAdminData = input(false);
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

  protected closedNote(c: AnalysisClosed): string {
    return this.i18n.t(`forecast.closed.${c}`);
  }
  /**
   * true: maç bilgisi güncel listeden geliyor; canlı skor ve dakika gösterilir. Tahmindeki maç bilgisi üretim anının
   * kopyası olduğu için (ör. başka günün bağlantısı) eski skor/dakika gösterilmesin diye false verilir.
   */
  readonly live = input(false);
  /** Maç listesinin çekildiği an ve ekran saati (ms): canlı maçın dakikasını ilerletmek için */
  readonly fetchedAt = input<number>();
  readonly now = input<number>();

  /*
   * Teknik direktör tahminden bağımsız okunur (bitmiş / analizi kapalı / tahmini olmayan maçta da görünür). Maç başlayınca
   * bir kez daha okunur: resmi 11'deki ad (maça özel) API-Football'un kariyer kaydından önce gelir.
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

  protected severe(w: MatchWeather): string {
    this.i18n.lang();
    return severeConditions(w);
  }

  // minuteLabel o anki dili kullanır; lang() okunur ki dil değişince etiket yeniden hesaplansın.
  // İkinci yarıdan itibaren skorun altında "(İY 3-1)".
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