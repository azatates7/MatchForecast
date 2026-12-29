import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, effect, inject, signal, untracked, viewChild, HostListener, type ElementRef } from '@angular/core';
import { ApiError, addFavoriteLeague, addFavoriteMatch, getAuthConfig, getAnalyzed, getFavoriteLeagues, getFavoriteMatches, getFeatured, getForecast, getMatch, getMatches, getMe, getPicked, hasSession, logout, onSessionExpired, removeFavoriteLeague, removeFavoriteMatch, renewSession } from './core/api';
import { PERMISSION_REFUSED, PUSH_NOTES, enablePush, loadPushKey, resetPush, type PushSetup } from './core/push';
import { PushNote } from './components/push-note';
import { activeTab, dayLabel, forgetCollapsedLeagues, guestLeagueName, listOutcome, shownUserName, userInitials, type Tab } from './core/home';
import { GuestFavoriteNote } from './components/guest-favorite-note';
import { NotifySettings } from './components/notify-settings';
import { AskPanel } from './components/ask-panel';
import { hasPermission, type FeaturedOutcome, type ForecastResult, type ListOutcome, type MatchSummary, type MeResponse } from './core/types';
import { analysisClosed, isLive } from './core/match-status';
import { MatchList } from './components/match-list';
import { TabBar } from './components/tab-bar';
import { ForecastPanel } from './components/forecast-panel';
import { HomePanel } from './components/home-panel';
import { LeagueTable } from './core/league-table';
import { AuthPanel } from './components/auth-panel';
import { LeagueFilter } from './components/league-filter';
import { ThemeToggle } from './components/theme-toggle';
import { LanguageToggle } from './components/language-toggle';
import { BrandLogo } from './components/brand-logo';
import { SiteFooter } from './components/site-footer';
import { InstallPrompt } from './components/install-prompt';
import { AdminPanel } from './components/admin-panel';
import { AccountPanel } from './components/account-panel';
import { SecurityTab } from './components/admin-security-tab';
import { ACCOUNT_HASH, canOpenAdmin, clearRoute, parseAdminHash } from './core/admin-view';
import { MATCH_DAYS_BACK, addDays, clampMatchDate, isPlainClick, isSelectableDate, istanbulDate, currentRoute, matchPath, navigate, parseMatchPath, replaceRoute } from './core/match-route';
import { I18nService } from './core/i18n/i18n.service';
import { applyDefaultLang } from './core/i18n/i18n';
import { visibleInterval } from './core/visibility';
import { LINEUP_REFRESH_MS, WIDE_ASIDE_QUERY, lineupRefreshDue, lineupRefreshed } from './core/absences';
import { Swipe } from './components/swipe';
import { OfflineBanner } from './components/offline-banner';
import { ScoreAnnouncer } from './components/score-announcer';

// Canlı maç varken listenin arka planda yenilenme aralığı. Sunucu canlı listeyi 1 dakika ortak önbellekte tutar: kullanıcı sayısı API-Football kotasını etkilemez. Aradaki dakikalar minuteLabel içinde yerelde ilerletilir.
const LIVE_REFRESH_MS = 60_000;
// Ekrandaki dakika etiketinin güncellenme aralığı (ağ isteği yapmaz)
const CLOCK_TICK_MS = 30_000;
// Listede olmayan seçili maçın (bitince listeden düşen / başka günden açılan) canlıyken yenilenme aralığı.
// Sunucu tek maçı canlıda 1 dk önbellekte tutar; maç başına dakikada en fazla bir API-Football isteği olur.
const CURRENT_REFRESH_MS = 60_000;

const toIsoDate = (d: Date) => {
  const local = new Date(d.getTime() - d.getTimezoneOffset() * 60000);

  return local.toISOString().slice(0, 10);
};

// "Bugün" tarayıcının saat diliminden bağımsız olarak İstanbul'a göre (API ve fikstürler bu saat diliminde) YYYY-MM-DD
const todayInIstanbul = () => istanbulDate(new Date());

const shiftDate = (iso: string, days: number) => {
  const d = new Date(`${iso}T12:00:00`);
  d.setDate(d.getDate() + days);

  return toIsoDate(d);
};

const leagueKey = (m: MatchSummary) => `${m.country} / ${m.league}`;

interface LoadState { loading: boolean; error?: string }

@Component({
  selector: 'app-root',
  imports: [NgTemplateOutlet, OfflineBanner, ScoreAnnouncer, MatchList, ForecastPanel, HomePanel, LeagueTable, AuthPanel, LeagueFilter, ThemeToggle, LanguageToggle, AdminPanel, AccountPanel, SecurityTab, BrandLogo, SiteFooter, InstallPrompt, PushNote, GuestFavoriteNote, NotifySettings, AskPanel, TabBar, Swipe],
  templateUrl: './app.html',
  host: { '(window:popstate)': 'onRouteChange()', '(window:hashchange)': 'onRouteChange()', '(window:keydown.escape)': 'listOpen.set(false)' },
})
export class App {
  protected readonly i18n = inject(I18nService);

  // Kayıtlı refresh token varsa giriş yapılmış sayılır; geçersizse ilk istekte login ekranına dönülür.
  protected readonly loggedIn = signal(hasSession());

  // Puan durumu genişte maç sayfasının sağ sütununda, dar ekranda maç ayrıntılarının içinde; pencere boyutu değişince güncellenir.
  private readonly wideQuery = globalThis.matchMedia?.(WIDE_ASIDE_QUERY);
  protected readonly wideAside = signal(this.wideQuery?.matches ?? true);
  // Telefonda soldan açılan maç listesi sola kaydırınca kapanır.
  protected readonly closeListOnSwipe = (dir: 'left' | 'right') => {
    if (dir !== 'left' || !this.listOpen())
      return false;

    this.listOpen.set(false);

    return true;
  };

  protected readonly date = signal(todayInIstanbul());
  protected readonly query = signal('');
  // Seçili lig anahtarları ("Ülke / Lig"); boş dizi = "Tümü", yani lig filtresi yok.
  protected readonly leagues = signal<string[]>([]);
  // Kullanıcının favori ligleri (API'de kullanıcıya özgü saklanır)
  protected readonly favorites = signal<string[]>([]);
  // Favori maçlar (yıldız) ve yıldıza dokununca gösterilen bildirim notu (açıldı / iPhone / izin kapalı...).
  protected readonly favoriteMatches = signal<ReadonlySet<number>>(new Set());
  protected readonly pushNote = signal<PushSetup | null>(null);
  // Favori kaydedilemediğinde sunucunun mesajı (ör. listede hâlâ 90+' görünen maç sunucuda bitmiş).
  protected readonly favoriteError = signal<string | null>(null);
  private readonly shownPushNotes = new Set<PushSetup>();
  // Misafir yıldıza dokununca üyelik notu; "Ücretsiz kayıt ol" ile çıkış yapılınca giriş ekranı kayıt formuyla açılır.
  protected readonly guestFavNote = signal(false);
  protected readonly signUpNext = signal(false);
  // Misafir yasak bir bağlantıdan ana sayfaya yönlendirildi: tek maç otomatik açılmaz.
  private guestRedirected = false;
  protected readonly matches = signal<MatchSummary[]>([]);
  protected readonly fetchedAt = signal(Date.now());
  protected readonly now = signal(Date.now());
  protected readonly matchesState = signal<LoadState>({ loading: true });
  // Dar ekranda (≤ 760 px) maç listesi soldan açılan çekmecedir (Esc / arka plan / ✕ kapatır); geniş ekranda etkisiz.
  protected readonly listOpen = signal(false);

  protected readonly selectedId = signal<number | null>(null);
  protected readonly forecast = signal<ForecastResult | null>(null);
  protected readonly forecastState = signal<LoadState>({ loading: false });
  protected readonly me = signal<MeResponse | null>(null);
  // Telefondaki hesap menüsü (üst bar) ve baş harfler.
  protected readonly menuOpen = signal(false);
  // Üst barın yüksekliği --topbar-h olarak yazılır: sabit üst barın altındaki sticky liste / yan panel onun altından başlar.
  private readonly topbar = viewChild<ElementRef<HTMLElement>>('topbar');
  private readonly topbarHeight = effect(onCleanup => {
    const el = this.topbar()?.nativeElement;
    if (!el || typeof ResizeObserver === 'undefined')
      return;

    const ro = new ResizeObserver(() => document.documentElement.style.setProperty('--topbar-h', `${el.offsetHeight}px`));
    ro.observe(el);
    onCleanup(() => ro.disconnect());
  });
  // Misafirin adı arayüz dilinde: "Misafir Kullanıcı" => MK, "Guest User" => GU.
  protected readonly userName = computed(() => { const me = this.me(); return me ? shownUserName(me, this.i18n.t('guest.name')) : ''; });
  protected readonly initials = computed(() => userInitials(this.userName()) || '•');
  // /api/me başarısız olursa kısıtlı görünümde takılı kalınmasın diye (API kısıtları yine uygular)
  private readonly meFailed = signal(false);

  // Misafir: yalnızca bugünün Süper Lig (Türkiye dışından Premier League) maçları, tarih seçimi ve cache temizleme yok (API de aynı kuralları uygular).
  protected readonly isGuest = computed(() => this.me()?.roles.includes('Guest') ?? false);
  protected readonly guestLeague = computed(() => guestLeagueName(this.me()?.guestLeague));
  // "Tüm ligler" seçimi yalnızca Admin'e görünür; diğer kullanıcılarda liste hep tüm ligleri gösterir.
  protected readonly isAdmin = computed(() => this.me()?.roles.includes('Admin') ?? false);
  // Rol bilgisi gelene kadar misafire kapalı alanlar (tarih okları, cache, lig filtresi) gösterilmez; misafir onları bir an bile görmesin.
  protected readonly restricted = computed(() => this.isGuest() || (this.me() === null && !this.meFailed()));
  // Fikstür ID'leri yalnızca Admin'e gösterilir (API-Football'da maçı sorgulamak, log ve Redis anahtarlarını bulmak için).
  // Tarih seçimi: matches.any-date yetkisi (Admin dahil) yoksa yalnızca bugün ve yarın (API de aynı kuralı uygular).
  protected readonly anyDate = computed(() => hasPermission(this.me(), 'matches.any-date'));
  // Analizi kapalı maçta kayıtlı son tahmini görebilir (accuracy.view; Admin).
  // Kayıtlı (maç öncesi) analiz: Admin her maçta; üye dünün listesinde (API dün / bugün / yarın maçlarında izin verir).
  protected readonly canSeeSaved = computed(() => hasPermission(this.me(), 'accuracy.view') || (!this.restricted() && this.pastDay()));
  // Tahmini önbellekte hazır olan maçlar (listede işaretlenir); liste her yüklendiğinde yenilenir.
  protected readonly analyzed = signal<ReadonlySet<number>>(new Set());
  // Listedeki ✓ (analiz hazır) yalnızca Admin'e gösterilir.
  private static readonly NoneAnalyzed: ReadonlySet<number> = new Set();
  protected readonly visibleAnalyzed = computed(() => (this.isAdmin() ? this.analyzed() : App.NoneAnalyzed));
  // "Günün popüler maçları" filtresi açık başlar (ana sayfa önce popüler maçları gösterir); düğmeyle tüm maçlara geçilir.
  protected readonly onlyPicked = signal(true);
  // "Favorilerim": yalnızca yıldızlı maçlar. Popüler filtresiyle birlikte açık olmaz (biri seçilince diğeri kapanır).
  protected readonly onlyFavorites = signal(false);
  // Katlanmış ligler (maç listesi); tarayıcıda hatırlanır.
  // Başlığına tıklanıp varsayılanın tersine çevrilen ligler; yalnızca sayfa açıkken (leagueOpen). Eski kayıt silinir.
  protected readonly collapsedLeagues = signal<ReadonlySet<string>>((forgetCollapsedLeagues(), new Set()));
  // Hazır tahminlerin 1/X/2 olasılıkları (popüler maçlar, GET /api/matches/featured): ana sayfa kartları ve listedeki şerit.
  // null: yükleniyor. Açılan maçın olasılıkları da eklenir (openedOutcomes).
  protected readonly featured = signal<FeaturedOutcome[] | null>(null);
  private readonly openedOutcomes = signal<ReadonlyMap<number, ForecastResult>>(new Map());
  protected readonly outcomeMap = computed(() => {
    const map = new Map<number, ListOutcome>();
    for (const o of this.featured() ?? []) map.set(o.fixtureId, o);
    for (const [id, f] of this.openedOutcomes()) map.set(id, listOutcome(f));

    return map;
  });
  // "Günün popüler maçları": son gece analizi çalışmasının maçları. ✓ (analyzed) ise önbellekte hazır olan tüm maçlar.
  private readonly picked = signal<ReadonlySet<number>>(new Set());
  // Yetki bilgisi gelince (veya değişince) seçili tarih izin verilen aralığa çekilir.
  private readonly clampDateToRange = effect(() => {
    const anyDate = this.anyDate();
    untracked(() => this.date.update(d => clampMatchDate(d, anyDate)));
  });

  // Yönetim görünümü adresteki #admin[/sekme] ile açılır; yönetim yetkisi olmayan maç ekranında kalır.
  protected readonly route = signal(currentRoute());
  protected readonly adminRoute = computed(() => parseAdminHash(this.route()));
  protected readonly canAdmin = computed(() => canOpenAdmin(this.me()));
  protected readonly showAdmin = computed(() => this.adminRoute().admin && this.canAdmin());
  // "Hesabım" (#account): yalnızca üyeye (misafir ortak hesaptır, silinemez).
  protected readonly showAccount = computed(() => this.route() === ACCOUNT_HASH && !!this.me() && !this.isGuest());

  protected onRouteChange() { this.route.set(currentRoute()); }

  protected openAdmin() { navigate('/#admin'); }

  protected openAccount() { navigate(`/${ACCOUNT_HASH}`); }

  // Adresi temizler (maç seçimi de kalkar); logo ve çıkışta kullanılır.
  private resetRoute() {
    clearRoute();
    this.route.set('');
  }

  // Adresteki maç (/match/<id>): paylaşılan bağlantı ve tarayıcının geri/ileri tuşu buradan çalışır.
  protected readonly routeMatchId = computed(() => parseMatchPath(this.route()));

  // Listeden seçim adrese yazılır; seçimi adresteki değişiklik açar. Aynı maça tekrar tıklanırsa yeniden yüklenir.
  // Yönetim paneli parçası indirilemediğinde: sayfa yeni sürümle yeniden yüklenir.
  protected reload(): void {
    location.reload();
  }

  protected selectMatch(id: number) {
    this.listOpen.set(false);
    if (parseMatchPath(currentRoute()) === id)
      this.analyze(id);
    else
      navigate(matchPath(id));
  }

  // Yönetimden dönüşte açık maç varsa onun adresine dönülür, yoksa adres temizlenir.
  protected backToMatches() {
    const id = this.selectedId();
    if (id !== null)
      navigate(matchPath(id));
    else
      this.resetRoute();
  }

  // Listede olmayan seçili maçın güncel durumu; at: alındığı an (dakika etiketi buradan ilerletilir).
  private readonly current = signal<{ match: MatchSummary; at: number } | null>(null);
  // Listeden en son görülen kopya: maç bitip listeden düştüğünde güncel durum gelene kadar saat yerine skor kalsın.
  private lastListed: MatchSummary | null = null;

  /*
   * Canlı ya da başlama saati gelmiş ama listede hâlâ "NS" görünen maç varsa liste yenilenir. Önceden yalnızca canlı maç aranıyordu: liste maçlar başlamadan yüklendiyse hiç canlı maç görünmüyor, yenileme hiç başlamıyordu (sayfa yenilenene kadar saat, skor ve dakika eski kalıyordu).
   */
  protected readonly hasLive = computed(() => {
    const now = this.now();

    return this.matches().some(m => isLive(m) || (m.status === 'NS' && Date.parse(m.kickoff) <= now))
      || (this.current() !== null && isLive(this.current()!.match));
  });

  // Arama metnine uyan maçlar. Lig filtresindeki sayılar da bunlardan hesaplanır ki aramayla tutarlı olsun.
  protected readonly searched = computed(() => {
    const q = this.query().trim().toLocaleLowerCase('tr');
    if (!q)
      return this.matches();

    return this.matches().filter(m => [m.homeTeam, m.awayTeam, m.league, this.i18n.leagueName(m.league, m.country), m.country].some(s => s.toLocaleLowerCase('tr').includes(q)));
  });

  // Lig seçenekleri: aramaya uyan maçlardan, maç sayısıyla birlikte; önce favoriler, sonra alfabetik.
  // Seçili ligler aramada hiç maç içermese de listede (0) olarak kalır; yoksa seçim görünmez olurdu.
  protected readonly leagueOptions = computed(() => {
    const counts = new Map<string, number>();
    for (const m of this.searched()) counts.set(leagueKey(m), (counts.get(leagueKey(m)) ?? 0) + 1);
    for (const l of this.leagues()) if (!counts.has(l)) counts.set(l, 0);
    const favorites = this.favorites();
    const fav = (k: string) => (favorites.includes(k) ? 0 : 1);

    return [...counts].sort(([a], [b]) => fav(a) - fav(b) || a.localeCompare(b, this.i18n.lang()));
  });

  protected readonly filtered = computed(() => {
    const leagues = this.leagues();

    return leagues.length > 0 ? this.searched().filter(m => leagues.includes(leagueKey(m))) : this.searched();
  });

  protected readonly pickedCount = computed(() => this.filtered().filter(m => this.picked().has(m.id)).length);
  // Misafir popüler maç filtresini görmez (listesi zaten bugünün tek liginin maçları; popüler seçimi diğer kullanıcılarınkinden farklı ve kafa karıştırıcı olurdu): her zaman tüm listesini görür.
  protected readonly favoritesFilter = computed(() => this.onlyFavorites() && !this.restricted());
  // Admin dışındaki üyeler tüm maç listesini açamaz: Favorilerim seçili değilse liste her zaman popüler maçlardır.
  // Admin popüler filtresini kapatıp günün bütün maçlarını görebilir.
  // Geçmiş gün (üyede dün): API zaten yalnızca analizi olan maçları döner; popüler süzgeci uygulanmaz (açılmış diğer analizler de görünsün).
  protected readonly pastDay = computed(() => this.date() < todayInIstanbul());
  protected readonly pickedFilter = computed(() => !this.isGuest() && !this.favoritesFilter() && (this.onlyPicked() || !this.isAdmin())
    && !(this.pastDay() && !this.anyDate()));
  protected readonly favoritesCount = computed(() => this.filtered().filter(m => this.favoriteMatches().has(m.id)).length);
  // Popüler filtresinde favori maçlar da görünür (kullanıcı yıldızladığı maçı listede bulabilsin).
  protected readonly shown = computed(() =>
    this.favoritesFilter() ? this.filtered().filter(m => this.favoriteMatches().has(m.id))
      : this.pickedFilter() ? this.filtered().filter(m => this.picked().has(m.id) || this.favoriteMatches().has(m.id)) : this.filtered());
  // Üst bardaki "Canlı" kısayolu: listede görünen canlı maçlar; canlı maç kalmayınca süzgeç kendiliğinden kalkar.
  protected readonly liveOnly = signal(false);
  private readonly liveMatches = computed(() => this.shown().filter(isLive));
  protected readonly liveCount = computed(() => this.liveMatches().length);
  protected readonly liveFilter = computed(() => this.liveOnly() && this.liveCount() > 0);
  protected readonly listedMatches = computed(() => (this.liveFilter() ? this.liveMatches() : this.shown()));

  // Telefondaki alt menü. Yönetim / hesap ekranında liste olmadığı için önce maç ekranına dönülür.
  protected readonly askOpen = signal(false);
  private readonly matchOpen = computed(() => this.selectedId() !== null || this.routeMatchId() !== null);
  protected readonly tab = computed(() => activeTab({
    ask: this.askOpen(), list: this.listOpen(), favorites: this.favoritesFilter(), account: this.showAccount(), admin: this.showAdmin(), match: this.matchOpen(),
  }));

  protected openTab(next: Tab) {
    const wasOpen = this.tab() === next;
    const covered = this.listOpen() || this.askOpen();
    const otherScreen = this.showAdmin() || this.showAccount();
    this.menuOpen.set(false);
    this.askOpen.set(false);
    this.listOpen.set(false);
    if (next === 'home') {
      // Ana sayfanın üstünde yalnızca liste ya da sohbet açıksa onları kapatmak yeter; sayfa yenilenmez.
      if (covered && !otherScreen && !this.matchOpen())
        return;

      this.liveOnly.set(false);
      this.showToday();

      return;
    }

    if (next === 'account') {
      if (this.isGuest())
        this.menuOpen.set(true);
      else
        this.openAccount();

      return;
    }

    if (otherScreen)
      this.backToMatches();

    if (next === 'ask') {
      this.askOpen.set(true);

      return;
    }

    // Aynı sekmeye tekrar dokunmak listeyi kapatır.
    if (wasOpen)
      return;

    // "Maçlar" ve "Favoriler" bütün listeyi açar; canlı süzgeci üst bardan yeniden seçilir.
    this.liveOnly.set(false);
    if (next === 'favorites' && this.isGuest())
      this.guestFavNote.set(true);
    else if (next === 'favorites') {
      this.onlyFavorites.set(true);
      this.onlyPicked.set(false);
    } else if (this.favoritesFilter()) {
      this.onlyFavorites.set(false);
      this.onlyPicked.set(true);
    }

    // Misafirde o gün maç yoksa liste çekmece değil, sayfanın kendisidir.
    if (!this.guestEmpty())
      this.listOpen.set(true);
  }

  protected togglePicked() {
    if (!this.isAdmin() && this.pickedFilter())
      return; // Üyede popüler filtresi kapatılamaz (yalnızca Favorilerim'e geçilir)

    this.onlyPicked.set(this.isAdmin() ? !this.pickedFilter() : true);
    this.onlyFavorites.set(false);
  }

  protected toggleFavorites() {
    const on = !this.favoritesFilter();
    this.onlyFavorites.set(on);
    if (on)
      this.onlyPicked.set(false);
  }

  // Üst bar kısayolları: süzgeci açınca telefonda maç listesi çekmecesi de açılır; tekrar tıklamak süzgeci kaldırır.
  protected toggleLiveShortcut() {
    const on = !this.liveFilter();
    this.liveOnly.set(on);
    if (on)
      this.listOpen.set(true);
  }

  protected toggleFavoritesShortcut() {
    const on = !this.favoritesFilter();
    this.toggleFavorites();
    if (on)
      this.listOpen.set(true);
  }

  protected toggleLeagueOpen(league: string) {
    const next = new Set(this.collapsedLeagues());
    if (!next.delete(league))
      next.add(league);

    this.collapsedLeagues.set(next);
  }

  // Ana sayfadayken logoya / site adına basınca artar: maç listesi, öne çıkanlar ve isabet özeti yeniden alınır.
  protected readonly homeRefresh = signal(0);

  // Öne çıkan maç olasılıkları: gün değişince (veya giriş durumu değişince) yeniden alınır; AI çağırmaz.
  // Misafir de alır (API yalnızca bugünün izinli ligindeki maçları döner): listedeki sonuç şeritleri sayfa yenilenince de görünsün. Ana sayfa kartları misafirde yine gizli (home-panel showFeatured).
  private readonly featuredLoader = effect(onCleanup => {
    const date = this.date();
    this.homeRefresh();
    if (!this.loggedIn()) {
      this.featured.set([]);

      return;
    }

    this.featured.set(null);
    let cancelled = false;
    getFeatured(date).then(data => { if (!cancelled) this.featured.set(data); }).catch(() => { if (!cancelled) this.featured.set([]); });
    onCleanup(() => { cancelled = true; });
  });

  // Liste yenilendikçe kartlar da sessizce yenilenir: tahmin resmi 11'lerle güncellenince açık duran ana sayfada da görünsün. İlk yükleme yukarıda yapılır.
  private readonly featuredRefresher = effect(onCleanup => {
    this.fetchedAt();
    const date = untracked(this.date);
    if (!untracked(this.loggedIn) || !untracked(this.featured)?.length)
      return;

    let cancelled = false;
    getFeatured(date).then(data => { if (!cancelled && untracked(this.date) === date) this.featured.set(data); }).catch(() => undefined);
    onCleanup(() => { cancelled = true; });
  });

  // Açılan maçın olasılıkları listeye de yansır (popüler olmasa da, yeni analiz edilse de).
  private readonly openedOutcomeTracker = effect(() => {
    const f = this.forecast();
    if (!f)
      return;

    untracked(() => {
      if (this.openedOutcomes().get(f.match.id) !== f)
        this.openedOutcomes.set(new Map(this.openedOutcomes()).set(f.match.id, f));
    });
  });

  /*
   * Seçili maçın bilgisi, en güncelden başlayarak: güncel liste => tek maç sorgusu (listede yoksa) => listeden son görülen kopya => tahmindeki kopya (üretim anının durumu; ör. maç öncesi "NS"). Maç bitince liste onu çıkarır; o zaman tek maç sorgusu sonucu getirir ve başlıkta saat yerine skor + MS + İY görünür.
   */
  private readonly listed = computed(() => this.matches().find(m => m.id === this.selectedId()));
  private readonly source = computed(() => {
    const id = this.selectedId();
    const listed = this.listed();
    if (listed) {
      this.lastListed = listed;

      return { match: listed, fresh: true, at: this.fetchedAt() };
    }

    const cur = this.current();
    if (cur?.match.id === id)
      return { match: cur.match, fresh: true, at: cur.at };

    if (this.lastListed?.id === id)
      return { match: this.lastListed, fresh: true, at: this.fetchedAt() };

    const f = this.forecast();

    return f?.match.id === id ? { match: f.match, fresh: false, at: this.fetchedAt() } : null;
  });
  protected readonly selected = computed(() => this.source()?.match ?? null);
  // Canlı skor/dakika yalnızca güncel kaynaktan (liste ya da tek maç sorgusu) gelen maç için gösterilir.
  protected readonly selectedFresh = computed(() => this.source()?.fresh ?? false);
  protected readonly selectedFetchedAt = computed(() => this.source()?.at ?? this.fetchedAt());
  // Listede olmayan maç: başlama saati geçmişse ya da hiç bilinmiyorsa (bağlantıyla açılan, tahmini olmayan bitmiş maç: analiz 409 döner, başlık tek maç sorgusuyla çizilir) tek maç sorgusu yapılır.
  private readonly unlistedStarted = computed(() => {
    const id = this.selectedId();
    if (id == null || this.listed())
      return null;

    const known = this.lastListed?.id === id ? this.lastListed : this.forecast()?.match.id === id ? this.forecast()!.match : null;

    return !known || Date.parse(known.kickoff) <= Date.now() ? id : null;
  });

  // Hızlı art arda tıklamalarda eski cevabın yenisini ezmemesi için
  private requestSeq = 0;

  constructor() {
    // Türkiye dışından bağlantıda (VPN dahil) dil seçilmemişse varsayılan İngilizce; giriş yapmış kullanıcıda da aynı kural (i18n.applyDefaultLang).
    getAuthConfig().then(c => { if (c.defaultLang) applyDefaultLang(c.defaultLang); }).catch(() => undefined);
    this.wideQuery?.addEventListener('change', e => this.wideAside.set(e.matches));
    // Refresh token da geçersizse (süresi doldu, iptal edildi) api.ts haber verir: login ekranına dön.
    onSessionExpired(() => this.loggedIn.set(false));

    // Giriş yapılınca üst barda gösterilecek ad ve roller alınır
    effect(onCleanup => {
      if (!this.loggedIn())
        return;

      let cancelled = false;
      getMe().then(data => { if (!cancelled) this.me.set(data); }).catch(() => { if (!cancelled) this.meFailed.set(true); });
      onCleanup(() => { cancelled = true; });
    });

    // Favori ligler kullanıcıya özgüdür; misafirde (paylaşılan hesap) yoktur. Yüklenemezse filtre favorisiz çalışır.
    effect(onCleanup => {
      if (!this.me() || this.isGuest())
        return;

      let cancelled = false;
      getFavoriteLeagues().then(data => { if (!cancelled) this.favorites.set(data); }).catch(() => {});
      getFavoriteMatches().then(data => { if (!cancelled) this.favoriteMatches.set(new Set(data)); }).catch(() => {});
      // Bildirim anahtarı önceden alınır: yıldıza dokununca izin penceresi beklemeden açılsın.
      void loadPushKey();
      onCleanup(() => { cancelled = true; });
    });

    // Misafir her zaman bugünü görür (önceki oturumda başka bir tarih seçilmiş olabilir)
    effect(() => {
      if (this.isGuest())
        this.date.set(todayInIstanbul());
    });

    // Tarih değişince (veya giriş yapılınca) listeyi yükle ve lig filtresini sıfırla (yeni tarihte o lig olmayabilir)
    effect(onCleanup => {
      if (!this.loggedIn())
        return;

      const date = this.date();
      let cancelled = false;
      this.leagues.set([]);
      this.loadMatches(date, false, () => cancelled);
      onCleanup(() => { cancelled = true; });
    });

    /*
     * Misafir yalnızca bugünün listesindeki maçları açabilir. Başka bir maçın (ya da yönetim sayfasının) bağlantısıyla gelirse hata yerine ana sayfaya yönlendirilir; geri tuşu yasak adrese dönmesin diye adres değiştirilir (geçmişe eklenmez).
     * Yönlendirmeden sonra ana sayfa kalır: tek maç otomatik açılmaz (guestRedirected).
     */
    effect(() => {
      const state = this.matchesState();
      if (!this.isGuest() || state.loading || state.error)
        return;

      const id = this.routeMatchId();
      const foreign = this.adminRoute().admin || (id !== null && !this.matches().some(m => m.id === id));
      if (!foreign)
        return;

      untracked(() => {
        this.guestRedirected = true;
        replaceRoute('/' + location.search);
        this.route.set('');
        this.clearSelection();
      });
    });

    // Misafirin bugün tek maçı varsa beklemeden o maçın tahmini açılır (listeden seçim gerekmez).
    // Yalnızca hiç maç seçilmemişken çalışır; arama sonucu tek maça düşünce tetiklenmesin diye tüm liste (matches) kullanılır.
    effect(() => {
      const state = this.matchesState();
      const matches = this.matches();
      if (!this.isGuest() || this.guestRedirected || state.loading || state.error || this.selectedId() !== null || this.routeMatchId() !== null || matches.length !== 1)
        return;

      // Geçmişe kayıt eklenmez: geri tuşu kullanıcıyı boş ekrana değil, bir önceki sayfaya götürsün.
      replaceRoute(matchPath(matches[0].id));
      this.route.set(currentRoute());
    });

    // Adres değişince ekran ona uyar: /match/<id> o maçı açar; adres boşalırsa (geri tuşu) seçim kalkar.
    // Yönetim açıkken (#admin) seçim korunur ki geri dönüldüğünde aynı maç görünsün.
    // Misafir (ya da kim olduğu henüz bilinmeyen kullanıcı) için analiz, maç listesi yüklenip maç listede görülmeden başlamaz: listede olmayan maçın bağlantısında "analiz ediliyor" hiç görünmeden ana sayfaya yönlendirilir (yukarıdaki effect).
    effect(() => {
      if (!this.loggedIn())
        return;

      const id = this.routeMatchId();
      const admin = this.adminRoute().admin;
      if (id !== null && this.restricted() && (this.matchesState().loading || !this.matches().some(m => m.id === id)))
        return;

      untracked(() => {
        if (id !== null) {
          if (id !== this.selectedId())
            this.analyze(id);
        } else if (!admin && this.selectedId() !== null) {
          this.clearSelection();
        }
      });
    });

    // Listede olmayan ve başlamış seçili maçın güncel durumu: canlıyken (ya da gecikmeli başlamada) dakikada bir sorulur, bitince / ertelenince durur.
    effect(onCleanup => {
      const id = this.unlistedStarted();
      if (!this.loggedIn() || id == null)
        return;

      let cancelled = false;
      let timer: ReturnType<typeof setTimeout> | undefined;
      const load = () => getMatch(id)
        .then(m => {
          if (cancelled)
            return;

          this.current.set({ match: m, at: Date.now() });
          this.now.set(Date.now());
          if (isLive(m) || m.status === 'NS')
            timer = setTimeout(load, CURRENT_REFRESH_MS);
        })
        .catch(() => { /* bulunamadı / ağ hatası: tahmindeki bilgiyle kalınır */ });
      untracked(load);
      onCleanup(() => { cancelled = true; clearTimeout(timer); });
    });

    // Açık analiz: maça 45 dakika kaladan (resmi 11 eksikse maç boyunca) resmi 11 ve onunla yenilenen tahmin, sayfa yenilenmeden gelir (kayıtlı tahmin okunur, AI çağrılmaz). Hata yok sayılır; sonraki turda yeniden denenir.
    effect(onCleanup => {
      const forecast = this.forecast();
      if (!this.loggedIn() || !forecast || forecast.match.id !== this.selectedId())
        return;

      let cancelled = false;
      const stop = visibleInterval(() => {
        if (!lineupRefreshDue(forecast, Date.now()))
          return;

        getForecast(forecast.match.id)
          .then(next => { if (!cancelled && lineupRefreshed(forecast, next)) this.forecast.set(next); })
          .catch(() => { /* ağ hatası: ekrandaki tahmin kalır */ });
      }, LINEUP_REFRESH_MS);
      onCleanup(() => { cancelled = true; stop(); });
    });

    // Sıradaki başlama saatinde liste bir kez yenilenir; maç hâlâ "NS" görünüyorsa aşağıdaki yenileme devralır.
    effect(onCleanup => {
      if (!this.loggedIn())
        return;

      const nowMs = Date.now();
      const next = Math.min(...this.matches().filter(m => m.status === 'NS').map(m => Date.parse(m.kickoff)).filter(t => t > nowMs));
      if (!Number.isFinite(next))
        return;

      let cancelled = false;
      const timer = setTimeout(() => {
        this.now.set(Date.now());
        this.loadMatches(untracked(this.date), true, () => cancelled);
      }, Math.min(next - nowMs + 5_000, 2 ** 31 - 1));
      onCleanup(() => { cancelled = true; clearTimeout(timer); });
    });

    // Canlı (ya da başlaması gereken) maç varsa: listeyi periyodik yenile ve dakika etiketini ilerlet
    effect(onCleanup => {
      if (!this.loggedIn() || !this.hasLive())
        return;

      let cancelled = false;
      const stopRefresh = visibleInterval(() => this.loadMatches(this.date(), true, () => cancelled), LIVE_REFRESH_MS);
      const stopTick = visibleInterval(() => this.now.set(Date.now()), CLOCK_TICK_MS);
      onCleanup(() => { cancelled = true; stopRefresh(); stopTick(); });
    });
  }

  // Giriş, kayıt veya Google ile giriş başarılı olunca AuthPanel haber verir.
  // Paneldeki bir eylem (Yönetim, Önbelleği Sil, Çıkış) menüyü kapatır; dil / tema değişikliği açık bırakır.
  protected onMenuClick(e: Event) {
    const target = e.target as Element;
    if (target.closest('button') && !target.closest('.top-menu-prefs'))
      this.menuOpen.set(false);
  }

  @HostListener('document:keydown.escape')
  protected closeMenu() {
    this.menuOpen.set(false);
  }

  protected onAuthenticated() {
    this.signUpNext.set(false);
    this.loggedIn.set(true);
  }

  // Misafir üyelik notundaki "Ücretsiz kayıt ol": misafir oturumu kapanır, giriş ekranı kayıt formuyla açılır.
  protected signUp() {
    this.signUpNext.set(true);
    void this.handleLogout();
  }

  // Ekrandaki veriler temizlenir; başka bir kullanıcı giriş yaparsa önceki oturumun verisini görmesin.
  // Admin 2FA'yı açtı: yeni token Admin rolünü ve yetkileri taşır; me yenilenince kutu kapanır, Yönetim düğmesi çıkar.
  protected async finishTwoFactor() {
    await renewSession();
    getMe().then(data => this.me.set(data)).catch(() => undefined);
  }

  protected async handleLogout() {
    await logout();
    this.resetRoute();
    this.loggedIn.set(false);
    this.me.set(null);
    this.meFailed.set(false);
    this.favorites.set([]);
    this.favoriteMatches.set(new Set());
    this.pushNote.set(null);
    this.favoriteError.set(null);
    this.shownPushNotes.clear();
    this.guestFavNote.set(false);
    this.guestRedirected = false;
    resetPush();
    this.matches.set([]);
    this.selectedId.set(null);
    this.forecast.set(null);
  }

  // silent=true: arka plan yenilemesi; listeyi "yükleniyor" durumuna sokmaz, hata olursa eski listeyi korur.
  private loadMatches(date: string, silent: boolean, isCancelled: () => boolean = () => false) {
    if (!silent)
      this.matchesState.set({ loading: true });

    // Popüler maç listesi maçlarla birlikte beklenir: filtre varsayılan açık olduğu için ayrı gelirse liste bir an "bu gün için maç yok" görünürdü. Alınamazsa (null) önceki liste korunur.
    Promise.all([getMatches(date), getPicked(date).catch(() => null)])
      .then(([data, pickedIds]) => {
        if (isCancelled())
          return;

        this.matches.set(data);
        if (pickedIds)
          this.picked.set(new Set(pickedIds));

        this.fetchedAt.set(Date.now());
        this.now.set(Date.now());
        this.matchesState.set({ loading: false });
        // İşaret yalnızca görünüm içindir; alınamazsa liste işaretsiz kalır.
        getAnalyzed(date).then(ids => { if (!isCancelled()) this.analyzed.set(new Set(ids)); }).catch(() => {});
      })
      .catch((e: Error) => {
        if (isCancelled() || silent)
          return;

        this.matchesState.set({ loading: false, error: e.message });
      });
  }

  // Logo/site adı: admin panelinden çıkar, bugünün maçlarına döner, seçimi ve aramayı sıfırlar.
  // Lig filtresi ve favoriler korunur (kullanıcının kendi tercihi). Devam eden analiz cevabı yok sayılır.
  // Zaten ana sayfadaysa (bugün, maç / yönetim açık değil) sayfa yenilenir: maç listesi, öne çıkanlar ve isabet özeti yeniden alınır, sayfa başa kayar.
  // Ctrl / Cmd / Shift ile ya da orta tuşla tıklamada karışılmaz: tarayıcı ana sayfayı yeni sekmede / pencerede açar, bu sekme olduğu gibi kalır.
  protected goHome(e: MouseEvent) {
    if (isPlainClick(e))
      this.showToday();
  }

  private showToday() {
    if (!this.showAdmin() && this.selectedId() === null && this.routeMatchId() === null && this.date() === todayInIstanbul()) {
      this.loadMatches(this.date(), false);
      this.homeRefresh.update(n => n + 1);
      window.scrollTo({ top: 0, behavior: 'smooth' });
    }

    this.resetRoute();
    this.clearSelection();
    this.date.set(todayInIstanbul());
    this.query.set('');
  }

  // Seçili maç kapatılır; devam eden analiz cevabı gelirse yok sayılır.
  private clearSelection() {
    this.requestSeq++;
    this.selectedId.set(null);
    this.forecast.set(null);
    this.forecastState.set({ loading: false });
  }

  // Tarih seçici yalnızca "her tarihe bakabilir" yetkisinde (Admin). Üye oklarla dün ve bugün arasında geçer (memberDay); misafir yalnızca günü görür.
  protected readonly dayText = computed(() => dayLabel(this.date(), this.i18n.locale()));
  protected readonly onYesterday = computed(() => this.date() <= addDays(todayInIstanbul(), -MATCH_DAYS_BACK));
  protected readonly onToday = computed(() => this.date() >= todayInIstanbul());
  // Misafir ve o gün maç yok: arama gizlenir, telefonda liste paneli "Bir maç seçin" yerine doğrudan görünür (CSS .guest-empty).
  protected readonly guestEmpty = computed(() => {
    const state = this.matchesState();

    return this.isGuest() && !state.loading && !state.error && this.matches().length === 0;
  });

  // Üye: dün (-1) ya da bugün (+1). Dünün listesi yalnızca analizi olan, çoğu bitmiş maçlardır (skorlarıyla).
  protected memberDay(direction: -1 | 1) {
    const today = todayInIstanbul();
    this.date.set(direction < 0 ? addDays(today, -MATCH_DAYS_BACK) : today);
  }

  protected shiftDay(days: number) {
    this.date.update(d => clampMatchDate(shiftDate(d, days), this.anyDate()));
  }

  // Elle aralık dışı bir tarih yazılırsa en yakın seçilebilir güne çekilir; input da düzeltilen değeri göstersin diye ayrıca yazılır.
  protected onDateInput(input: HTMLInputElement) {
    if (!input.value)
      return;

    const value = clampMatchDate(input.value, this.anyDate());
    input.value = value;
    this.date.set(value);
  }

  // Bir lig seçilince/kaldırılınca. Hiç lig kalmazsa veya listedeki tüm ligler seçilirse "Tümü"ye dönülür (filtre kalkar).
  protected toggleLeague(key: string) {
    this.leagues.update(prev => {
      const next = prev.includes(key) ? prev.filter(l => l !== key) : [...prev, key];

      return this.leagueOptions().every(([k]) => next.includes(k)) ? [] : next;
    });
  }

  // Yıldız: ekranda hemen güncellenir; API hata verirse eski haline döner.
  protected toggleFavorite(key: string) {
    const wasFavorite = this.favorites().includes(key);
    this.favorites.update(prev => (wasFavorite ? prev.filter(l => l !== key) : [...prev, key]));
    (wasFavorite ? removeFavoriteLeague(key) : addFavoriteLeague(key))
      .then(data => this.favorites.set(data))
      .catch(() => this.favorites.update(prev => (wasFavorite ? [...prev, key] : prev.filter(l => l !== key))));
  }

  /*
   * Favori maç yıldızı: ekranda hemen güncellenir, API hata verirse geri alınır. Eklemede bildirim açılır (ilk seferde tarayıcı izin ister; bu dokunuşun içinde çağrılmalı). İzin verilmezse favori geri alınır ve not bunu söyler. Not yalnızca söylenecek bir şey varsa ve oturumda bir kez.
   */
  // Bildirim panelindeki ×: yalnızca favoriyse çıkarır (toggle eklemeye dönmesin).
  protected unfavorite(id: number) {
    if (this.favoriteMatches().has(id))
      this.toggleFavoriteMatch(id);
  }

  protected toggleFavoriteMatch(id: number) {
    const wasFavorite = this.favoriteMatches().has(id);
    const flip = (set: ReadonlySet<number>, on: boolean) => {
      const next = new Set(set);
      if (on)
        next.add(id);
      else
        next.delete(id);

      return next;
    };
    this.favoriteMatches.update(prev => flip(prev, !wasFavorite));
    const saved = wasFavorite ? removeFavoriteMatch(id) : addFavoriteMatch(id);
    saved
      .then(ids => this.favoriteMatches.set(new Set(ids)))
      .catch((e: unknown) => {
        this.favoriteMatches.update(prev => flip(prev, wasFavorite));
        this.favoriteError.set((e as Error).message);
        // Maç listesi 5 dakikada bir yenilenir; sunucu maçı bitmiş saydıysa (400) liste hemen yenilenir ki yıldız kalksın ve skor güncellensin.
        if (e instanceof ApiError && e.status === 400)
          this.loadMatches(this.date(), true);
      });
    if (!wasFavorite)
      void enablePush(this.i18n.lang()).then(result => {
        // İzin verilmedi (reddedildi / pencere kapatıldı): bildirimsiz favorinin anlamı yok, yıldız geri alınır. Ekleme isteği bitmeden silinirse sıra karışır; bu yüzden eklemenin sonucu beklenir (ekleme başarısızsa silinecek bir şey yok).
        if (PERMISSION_REFUSED.includes(result)) {
          this.favoriteMatches.update(prev => flip(prev, false));
          saved.then(() => removeFavoriteMatch(id)).then(ids => this.favoriteMatches.set(new Set(ids)), () => undefined);
        }

        if (!PUSH_NOTES.includes(result) || this.shownPushNotes.has(result))
          return;

        this.shownPushNotes.add(result);
        this.pushNote.set(result);
      });
  }

  /*
   * Analizi kapalı maç (bitti, ertelendi, 60. dakika geçti; analysisClosed) için analiz istenmez: "analiz ediliyor" yazısı çıkmaz, Gemini / arama çalışmaz; panel yalnızca olayları ve notu gösterir. Maç listede yoksa (bağlantıyla açılan) durumu önce tek maç sorgusuyla öğrenilir (önbellekli, hızlı); sorgu başarısız olursa analiz istenir, backend yine 409 döner.
   */
  protected async analyze(id: number, refresh = false) {
    const seq = ++this.requestSeq;
    this.selectedId.set(id);
    this.forecast.set(null);
    this.forecastState.set({ loading: false });

    const cur = this.current();
    let known = this.matches().find(m => m.id === id) ?? (cur?.match.id === id ? cur.match : undefined);
    if (!known) {
      try {
        known = await getMatch(id);
        if (seq !== this.requestSeq)
          return;

        this.current.set({ match: known, at: Date.now() });
      } catch {
        // Durum öğrenilemedi: analiz istenir.
      }
      // Bu sırada seçim değiştiyse (ör. misafir ana sayfaya yönlendirildi) eski istek ekranı "analiz ediliyor"a döndürmesin.
      if (seq !== this.requestSeq)
        return;
    }

    if (known && analysisClosed(known, Date.now())) {
      const day = istanbulDate(new Date(known.kickoff));
      // Geçmiş günün listesine geçilmez: maç listesi bitmiş maçları göstermez, o gün boş görünürdü (bağlantıyla açılan eski maç).
      if (!refresh && day >= todayInIstanbul() && isSelectableDate(day, this.anyDate()) && this.date() !== day)
        this.date.set(day);

      return;
    }

    this.forecastState.set({ loading: true });
    try {
      const result = await getForecast(id, refresh);
      if (seq !== this.requestSeq)
        return;

      this.forecast.set(result);
      this.forecastState.set({ loading: false });
      this.analyzed.update(prev => (prev.has(result.match.id) ? prev : new Set(prev).add(result.match.id)));
      // Bağlantı veya geri tuşuyla başka günün maçı açıldıysa liste o güne geçer (maç listede seçili görünsün).
      // O gün seçilebilir değilse (ör. normal kullanıcıya geçmiş bir maçın bağlantısı) maç açılır, liste olduğu günde kalır.
      if (!refresh) {
        const day = istanbulDate(new Date(result.match.kickoff));
        if (isSelectableDate(day, this.anyDate()) && this.date() !== day)
          this.date.set(day);
      }
    } catch (e) {
      if (seq !== this.requestSeq)
        return;

      this.forecastState.set({ loading: false, error: (e as Error).message });
    }
  }

  protected retry() {
    const id = this.selectedId();
    if (id)
      this.analyze(id, true);
  }
}