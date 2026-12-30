import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, inject, input, output, signal } from '@angular/core';
import { I18nService } from '../core/i18n/i18n.service';
import { isPlainClick, matchPath } from '../core/match-route';
import type { ListOutcome, MatchSummary } from '../core/types';
import { finalScore, finishedLabel, groupByLeague, isFinished, isLive, liveScore, minuteLabel } from '../core/match-status';
import { isBlankImage, teamLogo } from '../core/absences';
import { goalFlash } from '../core/goal-flash';
import { OUTCOME_SIGN, favouriteOutcome, favoriteLeaguesFirst, initialsHue, leagueOpen, listedFavorites, teamInitials, timeZoneNote } from '../core/home';

@Component({
  selector: 'app-match-list',
  imports: [NgTemplateOutlet],
  templateUrl: './match-list.html',
})
export class MatchList {
  protected readonly isBlankImage = isBlankImage;
  protected readonly matchPath = matchPath;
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
  /** Listenin günü (yyyy-mm-dd). Gece yarısını geçen, dünden devam eden maçların ligi en üstte gösterilir. */
  readonly day = input<string>();
  /** Hazır tahmini olan maçların 1/X/2 olasılıkları ve en güçlü tahmini (fixtureId => özet): takımların altında. */
  readonly outcomes = input<ReadonlyMap<number, ListOutcome>>(new Map());
  /** Başlığına tıklanıp varsayılanın tersine çevrilmiş ligler (başlık metni; core/home leagueOpen); tıklanınca toggleLeague yayılır (App kaydeder). */
  readonly collapsedLeagues = input<ReadonlySet<string>>(new Set());
  /** Kullanıcının favori ligleri ("Ülke / Lig"): listede önce gelir ve açık başlar; favori varsa diğer ligler katlı başlar. */
  readonly favoriteLeagues = input<readonly string[]>([]);
  /** Arama yapılırken katlanmış ligler de açık gösterilir (sonuç gizlenmesin). */
  readonly expandAll = input(false);
  readonly toggleLeague = output<string>();

  // İstanbul dışı saat dilimindeyse "Berlin (GMT+1)"; Türkiye'de null (not yok).
  protected readonly zone = timeZoneNote();
  readonly select = output<number>();
  readonly toggleFavorite = output<number>();

  protected readonly i18n = inject(I18nService);

  // Lig bazında grupla (Süper Lig en üstte), sıralama API'den gelen başlama saatine göre korunur
  /*
   * Lig bazında grup. Dünden devam eden maçı olan lig her şeyin üstüne alınır: başlama günü listenin gününden önce (backend MatchDay, gece 06:00'ya kadar ve yalnızca bitmemişken ekler; başlama saati İstanbul ofsetiyle gelir, ilk 10 karakter günüdür). Satırda canlı dakika / İY zaten gösterilir; bitince bir sonraki yenilemede listeden düşer.
   */
  protected readonly groups = computed(() => {
    const day = this.day();
    const carried = (m: MatchSummary) => !!day && m.kickoff.slice(0, 10) < day;
    // Dünden devam eden maçların ligi en üstte, sonra favori ligler.
    return groupByLeague(this.matches())
      .sort(favoriteLeaguesFirst(this.favoriteLeagues()))
      .sort((a, b) => Number(b[1].some(carried)) - Number(a[1].some(carried)))
      .map(([league, items]) => ({ league, items }));
  });

  protected readonly isLive = isLive;
  // Favori yıldızı: bitmiş maçta yalnızca favoriyse (çıkarmak için) görünür.
  protected showStar(m: MatchSummary): boolean {
    return (this.canFavorite() || this.favoriteGuest()) && (!isFinished(m) || this.favoriteIds().has(m.id));
  }
  // Takım logosu (API-Football id'sinden); yoksa ya da yüklenemezse yerine renkli baş harf rozeti (core/home initialsHue).
  protected readonly logo = teamLogo;
  protected readonly initials = teamInitials;
  protected initialsColor(name: string): string {
    return `hsl(${initialsHue(name)} 45% 38%)`;
  }
  // Yüklenemeyen logo adresleri: o takımda rozet gösterilir.
  protected readonly failedLogos = signal<ReadonlySet<string>>(new Set());

  // Seçili maçın ligi ve arama sonuçları katlı olsa da açık gösterilir.
  protected isOpen(league: string, items: MatchSummary[]): boolean {
    return this.expandAll() || leagueOpen(league, this.shownFavorites(), this.collapsedLeagues()) || items.some(m => m.id === this.selectedId());
  }

  // Yalnızca listede maçı olan favori ligler varsayılanı belirler (yoksa hepsi açık).
  private readonly shownFavorites = computed(() => listedFavorites(this.favoriteLeagues(), this.groups().map(g => g.league)));

  // En olası sonuç ("MS 1 %57"; üç olasılık da ekran okuyucuya okunur) ve en güçlü tahmin: hazır tahmini olan ve bitmemiş maçta (bitince sonuç zaten görünür).
  protected readonly favourite = favouriteOutcome;
  protected readonly outcomeSign = OUTCOME_SIGN;
  protected odds(m: MatchSummary): ListOutcome | null {
    const o = this.outcomes().get(m.id);

    return o && !isFinished(m) ? o : null;
  }
  // Skoru değişen canlı maç satırı birkaç saniye parlar.
  protected readonly goals = goalFlash(() => this.matches());

  protected logoFailed(src: string): void {
    this.failedLogos.update(set => new Set(set).add(src));
  }
  // Canlı maçta anlık skor; bitmiş maçta (ör. dünün listesi) son skor ve saat yerine MS / UZ / PEN.
  protected score(m: MatchSummary): [number, number] | null {
    return liveScore(m) ?? finalScore(m);
  }
  protected readonly finalScore = finalScore;

  protected finished(m: MatchSummary): string {
    this.i18n.lang();

    return finishedLabel(m);
  }

  // minuteLabel i18n.ts'teki o anki dili kullanır; lang() okunur ki dil değişince etiket yeniden hesaplansın.
  protected minute(m: MatchSummary): string {
    this.i18n.lang();

    return minuteLabel(m, this.fetchedAt(), this.now());
  }

  protected time(iso: string): string {
    return new Date(iso).toLocaleTimeString(this.i18n.locale(), { hour: '2-digit', minute: '2-digit' });
  }

  /** "Turkey / Süper Lig" => ad: Süper Lig, ülke: Turkey (başlıkta ad büyük, ülke küçük gösterilir; gruplama anahtarı değişmez). */
  protected leagueName(league: string): string {
    const i = league.indexOf(' / ');

    return i > 0 ? league.slice(i + 3) : league;
  }

  protected leagueCountry(league: string): string {
    const i = league.indexOf(' / ');

    return i > 0 ? league.slice(0, i) : '';
  }

  // Değer döndürmez: Angular, dinleyici false dönerse preventDefault çağırır ve Ctrl + tık yeni sekme açamazdı.
  protected openMatch(event: MouseEvent, id: number): void {
    if (isPlainClick(event))
      this.select.emit(id);
  }
}