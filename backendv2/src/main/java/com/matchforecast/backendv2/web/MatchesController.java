package com.matchforecast.backendv2.web;

import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.OptionalLong;
import java.util.Set;

import com.matchforecast.backendv2.ai.AiException;
import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.forecasts.DailyMatchLimit;
import com.matchforecast.backendv2.forecasts.FeaturedOutcomes;
import com.matchforecast.backendv2.forecasts.ForecastLiveDetails;
import com.matchforecast.backendv2.forecasts.ForecastReader;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.forecasts.ForecastSettlement;
import com.matchforecast.backendv2.forecasts.ForecastViewer;
import com.matchforecast.backendv2.forecasts.SquadValues;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.geo.CityDistances;
import com.matchforecast.backendv2.jobs.JobRunStore;
import com.matchforecast.backendv2.jobs.PickedMatches;
import com.matchforecast.backendv2.jobs.PopularLeagues;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.Coaches;
import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchDetails;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MatchCoaches;
import com.matchforecast.backendv2.models.common.match.MatchPlayerRatings;
import com.matchforecast.backendv2.models.common.match.MatchRecentForm;
import com.matchforecast.backendv2.models.common.match.MatchStatistics;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.RefereeRecord;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.models.response.match.MatchSettlementResponse;
import com.matchforecast.backendv2.ratelimit.AiRateLimit;
import com.matchforecast.backendv2.referees.RefereeRecords;
import com.matchforecast.backendv2.security.V1JwtClaims;
import jakarta.servlet.http.HttpServletRequest;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Maç listesi, tek maç ve tahminler; v1'deki /api/matches uçlarıyla aynı yanıt ve aynı erişim kuralları (MatchAccess).
 * Uçlar giriş ister (misafir de token'la gelir). Yalnızca /{id}/forecast AI çağırabilir ve günlük analiz hakkından düşer; diğerleri yalnızca okur.
 */
@RestController
@RequestMapping("/api/v2/matches")
public class MatchesController {

    public static final String ACCURACY_VIEW_PERMISSION = "accuracy.view";

    private static final Log LOG = LogFactory.getLog(MatchesController.class);
    private static final Duration LINEUP_COACH_LEAD = Duration.ofMinutes(90);
    // Toplu uçlar en fazla bu kadar maç işler: popüler tahminlerde her maç ayrı bir AI çağrısı olabilir.
    private static final int MAX_POPULAR_COUNT = 10;
    private static final String FORECAST_REFRESH_PERMISSION = "forecast.refresh";
    private static final String FORECAST_UNLIMITED_PERMISSION = "forecast.unlimited";

    private final MatchProvider matches;
    private final RateLimitProperties rateLimit;
    private final ForecastReader forecasts;
    private final ForecastViewer viewer;
    private final SquadValues squadValues;
    private final ForecastService forecastService;
    private final DailyMatchLimit dailyLimit;
    private final AiRateLimit aiRateLimit;
    private final MatchDataProvider matchData;
    private final Coaches coaches;
    private final CityDistances distances;
    private final RefereeRecords referees;
    private final JobRunStore runs;
    private final FeaturedOutcomes featured;
    private final ForecastLiveDetails liveDetails;

    /**
     * @param matches Maç sağlayıcı
     * @param rateLimit Cloudflare başlıklarına güvenilip güvenilmeyeceği buradan okunur
     * @param forecasts Hazır tahmin okuyucu
     * @param viewer Görüntüleyene göre alan filtresi
     * @param squadValues Kadro değerleri
     * @param forecastService Tahmin üretimi
     * @param dailyLimit Kullanıcı başına günlük maç sınırı
     * @param aiRateLimit AI uçlarının hız sınırı
     * @param matchData Maç detay verileri (olaylar, istatistikler, puan durumu)
     * @param coaches Teknik direktörler
     * @param distances Şehirler arası mesafe (son maçlardaki yolculuk türü)
     * @param referees Hakem özeti
     * @param runs Gece analizinin seçimleri ve popüler takımlar
     * @param featured Ana sayfa öne çıkan maç kartları
     * @param liveDetails Tahmine okunurken eklenen güncel bilgiler
     */
    public MatchesController(MatchProvider matches, RateLimitProperties rateLimit, ForecastReader forecasts, ForecastViewer viewer,
                             SquadValues squadValues, ForecastService forecastService, DailyMatchLimit dailyLimit, AiRateLimit aiRateLimit,
                             MatchDataProvider matchData, Coaches coaches, CityDistances distances,
                             RefereeRecords referees, JobRunStore runs, FeaturedOutcomes featured,
                             ForecastLiveDetails liveDetails) {
        this.matches = matches;
        this.rateLimit = rateLimit;
        this.forecasts = forecasts;
        this.viewer = viewer;
        this.squadValues = squadValues;
        this.forecastService = forecastService;
        this.dailyLimit = dailyLimit;
        this.aiRateLimit = aiRateLimit;
        this.matchData = matchData;
        this.coaches = coaches;
        this.distances = distances;
        this.referees = referees;
        this.runs = runs;
        this.featured = featured;
        this.liveDetails = liveDetails;
    }

    /**
     * Verilen günün maçları; tarih yoksa veya geçersizse bugün (İstanbul).
     * Misafir: yalnızca bugünün kendi ligindeki maçları. Matches.any-date yetkisi olmayanlar: dün, bugün ve yarın (aksi halde 400).
     * Geçmiş gün (üyede dün) kayıtlı analizlerden kurulur (skor ve durum maç sonucundan); bugünün listesinde dün akşam başlayıp hâlâ süren maçlar da var.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maçlar
     */
    @GetMapping
    public ResponseEntity<?> getMatches(@RequestParam(required = false) String date, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        List<MatchSummary> visible = visibleMatches(date, jwt, request);
        if (visible == null) {
            return dateNotAllowed();
        }

        return ResponseEntity.ok(visible);
    }

    /**
     * Tahmini önbellekte hazır olan (anında açılan) maçların numaraları; liste bunları işaretler.
     * Maç listesiyle aynı tarih ve misafir kuralı; yalnızca önbellekte anahtar varlığına bakılır, AI veya ek API-Football isteği yapılmaz.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maç numaraları
     */
    @GetMapping("/analyzed")
    public ResponseEntity<?> getAnalyzed(@RequestParam(required = false) String date, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        List<MatchSummary> visible = visibleMatches(date, jwt, request);
        if (visible == null) {
            return dateNotAllowed();
        }

        // Geçmiş günün listesi zaten yalnızca analizi kayıtlı maçlardır: hepsi işaretlenir (önbellek 24 saatte silinmiş olabilir).
        if (!MatchAccess.isGuest(jwt) && MatchAccess.onlyAnalyzed(parseDate(date, matches.today()), matches.today())) {
            return ResponseEntity.ok(visible.stream().map(MatchSummary::id).toList());
        }

        return ResponseEntity.ok(forecasts.analyzedIds(visible));
    }

    /**
     * "Günün popüler maçları": gece analizinin o gün hazırladığı maçların numaraları, bugünkü kurallarla süzülmüş (PickedMatches). Misafir yalnızca bugünün kendi maçlarını görür.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maç numaraları veya 400
     */
    @GetMapping("/picked")
    public ResponseEntity<?> getPicked(@RequestParam(required = false) String date, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        PickedMatches.Picked picked = picked(date, jwt, request);

        return picked == null ? dateNotAllowed() : ResponseEntity.ok(picked.ids());
    }

    /**
     * Ana sayfa "Günün öne çıkan maçları": popüler maçlardan (picked) tahmini hazır olanların maç sonucu olasılıkları (FeaturedOutcomes).
     * Önbellekten / kayıttan okunur; AI çağrılmaz, günlük analiz hakkından düşmez. Kartlarda hangi maçların gösterileceğini (büyüklük puanına göre) frontend maç listesine göre seçer.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Kartlar veya 400
     */
    @GetMapping("/featured")
    public ResponseEntity<?> getFeatured(@RequestParam(required = false) String date, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        PickedMatches.Picked picked = picked(date, jwt, request);
        if (picked == null) {
            return dateNotAllowed();
        }

        return ResponseEntity.ok(featured.forPicked(picked.ids(), picked.popularTeamFixtures(), forecastService::stored));
    }

    /**
     * Günün popüler maçları (popüler ligler önce, sonra başlama saati); varsayılan 10, en çok 10.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param count Kaç maç
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maçlar veya 400
     */
    @GetMapping("/popular")
    public ResponseEntity<?> getPopular(@RequestParam(required = false) String date, @RequestParam(required = false) Integer count,
                                        @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        LocalDate today = matches.today();
        if (MatchAccess.isGuest(jwt)) {
            return ResponseEntity.ok(MatchAccess.filterForGuest(popularMatches(today, clampCount(count)),
                MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader())));
        }

        LocalDate day = parseDate(date, today);
        if (!MatchAccess.isDateAllowed(jwt, day, today)) {
            return dateNotAllowed();
        }

        return ResponseEntity.ok(popularMatches(day, clampCount(count)));
    }

    /**
     * Günün popüler maçları için toplu tahmin (en çok 10 maç, her biri bir AI çağrısı olabilir); hazır tahmini olan maçta AI çağrılmaz.
     * Günlük maç sınırını atlamasın diye yalnızca forecast.unlimited yetkisi olanlara (Admin dahil) açık; misafire kapalı. AI hız sınırına tabidir. Üretilemeyen maç atlanır.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param count Kaç maç
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Tahminler, 400, 403 veya 429
     */
    @GetMapping("/popular/forecasts")
    public ResponseEntity<?> getPopularForecasts(@RequestParam(required = false) String date, @RequestParam(required = false) Integer count,
                                                 @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        if (!V1JwtClaims.hasPermission(jwt, FORECAST_UNLIMITED_PERMISSION)) {
            return problem(HttpStatus.FORBIDDEN, Lang.t("Bu işlem için yetkiniz yok.", "You do not have permission for this action."));
        }

        OptionalLong retryAfter = aiRateLimit.check(jwt, request);
        if (retryAfter.isPresent()) {
            return ResponseEntity.status(HttpStatus.TOO_MANY_REQUESTS)
                .header("Retry-After", String.valueOf(retryAfter.getAsLong()))
                .body(ProblemDetail.forStatusAndDetail(HttpStatus.TOO_MANY_REQUESTS, Lang.t(request,
                    "Çok fazla istek gönderildi. " + retryAfter.getAsLong() + " saniye sonra tekrar deneyin.",
                    "Too many requests. Please try again in " + retryAfter.getAsLong() + " seconds.",
                    "Zu viele Anfragen. Versuche es in " + retryAfter.getAsLong() + " Sekunden erneut.")));
        }

        LocalDate today = matches.today();
        LocalDate day = parseDate(date, today);
        if (!MatchAccess.isDateAllowed(jwt, day, today)) {
            return dateNotAllowed();
        }

        List<ForecastResult> results = new ArrayList<>();
        for (MatchSummary match : popularMatches(day, clampCount(count))) {
            try {
                results.add(viewer.filter(forecastService.forecast(match, initiator(jwt)), jwt));
            } catch (RuntimeException ex) {
                LOG.warn("Could not generate forecast for popular match " + match.id() + " (" + match.homeTeam() + " vs " + match.awayTeam() + "): "
                    + ex.getMessage());
            }
        }

        return ResponseEntity.ok(results);
    }

    /**
     * @param day Gün
     * @param count Kaç maç
     * @return Popüler ligler önce (PopularLeagues sırası), sonra başlama saatine göre
     */
    private List<MatchSummary> popularMatches(LocalDate day, int count) {
        return matches.getMatches(day).stream()
            .sorted(Comparator.comparingInt((MatchSummary match) -> {
                Integer rank = PopularLeagues.rank(match);

                return rank == null ? Integer.MAX_VALUE : rank;
            }).thenComparing(MatchSummary::kickoff))
            .limit(count)
            .toList();
    }

    /**
     * Popüler maçlar; tarih izinli değilse null. Maç listesi alınamazsa (misafir hariç) kayıtlı seçim olduğu gibi döner.
     *
     * @param date Gün
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Seçim veya null
     */
    PickedMatches.Picked picked(String date, Jwt jwt, HttpServletRequest request) {
        boolean guest = MatchAccess.isGuest(jwt);
        LocalDate today = matches.today();
        LocalDate day = guest ? today : parseDate(date, today);
        if (!guest && !MatchAccess.isDateAllowed(jwt, day, today)) {
            return null;
        }

        List<Integer> saved = runs.latestPicked(day);
        List<MatchSummary> list;
        try {
            list = guest ? matches.getMatches(day) : matches.getMatchesWithCarryOver(day);
        } catch (RuntimeException ex) {
            if (guest) {
                throw ex;
            }

            // Süzülemedi: kayıtlı seçim olduğu gibi.
            return new PickedMatches.Picked(saved, Set.of());
        }

        return PickedMatches.pick(saved, list, day, runs.popularTeams(), guest, MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader()));
    }

    private static int clampCount(Integer count) {
        return count == null ? MAX_POPULAR_COUNT : Math.max(1, Math.min(MAX_POPULAR_COUNT, count));
    }

    /**
     * Tek maçın güncel durumu; listede olmayan maç için (bitince listeden düşen ya da başka günden bağlantıyla açılan).
     * Misafir yalnızca bugünün kendi ligindeki maçları görür; diğerleri 404.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maç veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> getMatch(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = matches.getMatch(id).orElse(null);
        GuestLeague guestLeague = MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, guestLeague, matches.today()))) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
        }

        return ResponseEntity.ok(match);
    }

    /**
     * Canlı ya da bitmiş maçın olayları (gol, kart, oyuncu değişikliği, penaltı, VAR); başlamamış maçta boş liste.
     * Ekran canlı maçta dakikada bir sorar; önbellek canlıda 60 sn olduğu için maç başına dakikada en fazla bir API-Football isteği olur.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Olaylar veya 404
     */
    @GetMapping("/{id}/events")
    public ResponseEntity<?> getEvents(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);

        return match == null ? notFound() : ResponseEntity.ok(matchData.events(match));
    }

    /**
     * Canlı ya da bitmiş maçın takım istatistikleri (topa sahip olma, şut, xG, korner, faul, kart); başlamamış maçta 204.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return İstatistikler, 204 veya 404
     */
    @GetMapping("/{id}/statistics")
    public ResponseEntity<?> getStatistics(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);
        if (match == null) {
            return notFound();
        }

        MatchStatistics statistics = matchData.statistics(match);

        return statistics == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(statistics);
    }

    /**
     * Maçın liginin puan durumu (maçın grubu); lig usulü olmayan turnuvada ya da veri yoksa 204.
     * Canlı puan durumu: bugünün ve maç gününün listesinden ligin oynanan maçları işlenir; seçili maç kendi kaydından ayrıca eklenir. Bu adım başarısız olursa tablo canlı skorlarsız döner.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Puan durumu, 204 veya 404
     */
    @GetMapping("/{id}/standings")
    public ResponseEntity<?> getStandings(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);
        if (match == null) {
            return notFound();
        }

        LeagueStandings standings = matchData.standings(match);
        if (standings == null) {
            return ResponseEntity.noContent().build();
        }

        try {
            List<MatchSummary> league = new ArrayList<>();
            if (match.leagueId() != null) {
                for (LocalDate day : new LinkedHashSet<>(List.of(matches.today(), match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate()))) {
                    matches.getMatches(day).stream()
                        .filter(other -> match.leagueId().equals(other.leagueId())
                            && (other.season() == null || match.season() == null || other.season().equals(match.season())))
                        .forEach(league::add);
                }
            }

            // Listedeki kopya varsa o kullanılır (aynı maç bir kez işlenir); listede yoksa kendi kaydı.
            league.add(match);
            standings = MatchDetails.applyLive(standings, league);
        } catch (RuntimeException ex) {
            LOG.warn("Live scores could not be applied to the standings of fixture " + id + ": " + ex.getMessage());
        }

        return ResponseEntity.ok(standings);
    }

    /**
     * Canlı ya da bitmiş maçta oyuncu puanları; maç başlamadıysa ya da puan henüz yoksa 204.
     * Önbellek: canlıda 3 dk, bitmişte 12 saat, puan yoksa 15 dk.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Puanlar, 204 veya 404
     */
    @GetMapping("/{id}/ratings")
    public ResponseEntity<?> getPlayerRatings(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);
        if (match == null) {
            return notFound();
        }

        MatchPlayerRatings ratings = matchData.playerRatings(match);

        return ratings == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(ratings);
    }

    /**
     * İki takımın teknik direktörü (maç başlığı tahminden bağımsız gösterir); bulunamazsa 204. AI çağrılmaz.
     * Maça 90 dk kala ve sonrasında resmi 11'deki ad (maça özel), yoksa son maçın kadrosu ve teknik direktör kaydı.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Hocalar, 204 veya 404
     */
    @GetMapping("/{id}/coaches")
    public ResponseEntity<?> getCoaches(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);
        if (match == null) {
            return notFound();
        }

        // Resmi 11 bu süreden önce açıklanmaz; daha önce sorulmaz (boş cevap da API isteği harcar).
        List<TeamLineup> lineups = null;
        if (!match.kickoff().isAfter(OffsetDateTime.now().plus(LINEUP_COACH_LEAD))) {
            try {
                lineups = matchData.lineups(id);
            } catch (RuntimeException ex) {
                LOG.warn("Lineups for the coaches of fixture " + id + " could not be loaded: " + ex.getMessage());
            }
        }

        MatchCoaches result = coaches.resolve(match, lineups);

        return result == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(result);
    }

    /**
     * İki takımın maç öncesi son 5 maçı (tarih, saha, rakip, skor, sonuç, yolculuk türü); takım numarası bilinmeyen maçta 204.
     * Veri formla aynı istekten (takım başına önbellekli son maçlar); yolculuk türü şehirler arası mesafeden (Open-Meteo, 30 gün önbellek). AI çağrılmaz.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Son maçlar, 204 veya 404
     */
    @GetMapping("/{id}/recent-form")
    public ResponseEntity<?> getRecentForm(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);
        if (match == null) {
            return notFound();
        } else if (match.homeTeamId() == null || match.awayTeamId() == null) {
            return ResponseEntity.noContent().build();
        }

        List<TeamRecentMatch> home = matchData.recentMatches(match.homeTeamId());
        List<TeamRecentMatch> away = matchData.recentMatches(match.awayTeamId());

        return ResponseEntity.ok(new MatchRecentForm(
            RecentForms.withTravel(RecentForms.before(match.homeTeam(), home, match.kickoff()), home, match.venueCity(), distances::distanceKm),
            RecentForms.withTravel(RecentForms.before(match.awayTeam(), away, match.kickoff()), away, null, distances::distanceKm)));
    }

    /**
     * Hakemin bu sezon bu ligde yönettiği maçların türe göre özeti (büyük maç, güçlü – orta, güçlü – zayıf ...): sonuç, kart ve penaltı dağılımı.
     * Hakem açıklanmadıysa ya da bu ligde maçı yoksa 204. AI çağrılmaz; API-Football istekleri önbellekli (sezon maçları 12 saat, kart sayıları 30 gün).
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Özet, 204 veya 404
     */
    @GetMapping("/{id}/referee-record")
    public ResponseEntity<?> getRefereeRecord(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = visibleMatch(id, jwt, request);
        if (match == null) {
            return notFound();
        }

        // Puan durumu alınamazsa (kota, lig usulü değil) özet yine çıkarılır; takım gücü güçlü takım listesinden.
        LeagueStandings standings = null;
        try {
            standings = matchData.standings(match);
        } catch (RuntimeException ex) {
            LOG.warn("Referee record: standings unavailable for fixture " + id + ": " + ex.getMessage());
        }

        RefereeRecord record = referees.load(match, standings);

        return record == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(record);
    }

    /**
     * Bahis şirketlerinin ortalama maç öncesi oranları; şirket adı verilmez (herkese açık; misafir kuralı diğer maç uçlarıyla aynı).
     * Oranlar piyasa karşılaştırmasıyla aynı kayıttan okunur (önbellek 1 saat), ayrı API-Football isteği harcanmaz.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Oranlar; bu maça oran yoksa 204, maç yoksa ya da misafire kapalıysa 404
     */
    @GetMapping("/{id}/market-odds")
    public ResponseEntity<?> getMarketOdds(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        if (visibleMatch(id, jwt, request) == null) {
            return notFound();
        }

        MarketOdds market = matchData.marketOdds(id);

        return market == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(market);
    }

    /**
     * Misafir yalnızca bugünün kendi ligindeki maçları görür; diğerleri yokmuş gibi 404 (v1'deki ortak kural).
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maç; yoksa ya da misafire kapalıysa null
     */
    private MatchSummary visibleMatch(int id, Jwt jwt, HttpServletRequest request) {
        MatchSummary match = matches.getMatch(id).orElse(null);
        GuestLeague guestLeague = MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, guestLeague, matches.today()))) {
            return null;
        }

        return match;
    }

    private static ResponseEntity<?> notFound() {
        return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
    }

    /**
     * Maçın kayıtlı son tahmini; analizi kapalı maçta da (bitti, 60. dk geçti, ertelendi).
     * Bitmiş ya da 60. dakikayı geçmiş maçta herkese açıktır (canSeeSaved); accuracy.view yetkisi (Admin) her maçta görür. Kayıt yoksa 204.
     * V1 önce kendi önbelleğine bakar; v2 doğrudan veritabanından okur (tahmin üretilir üretilmez kaydedildiği için içerik aynıdır).
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Tahmin, 204 veya 403
     */
    @GetMapping("/{id}/forecast/saved")
    public ResponseEntity<?> getSavedForecast(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        if (!V1JwtClaims.hasPermission(jwt, ACCURACY_VIEW_PERMISSION)) {
            MatchSummary match = matches.getMatch(id).orElse(null);
            GuestLeague guestLeague = MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader());
            if (match == null || !canSeeSaved(match, jwt, guestLeague, matches.today(), OffsetDateTime.now(MatchProvider.ISTANBUL))) {
                return problem(HttpStatus.FORBIDDEN, Lang.t("Bu maçın kayıtlı analizini görme yetkin yok.", "You do not have access to this match's saved analysis."));
            }
        }

        ForecastResult saved = forecasts.saved(id).orElse(null);
        if (saved == null) {
            return ResponseEntity.noContent().build();
        }

        if (saved.match() != null) {
            saved = squadValues.apply(saved, saved.match().homeTeam(), saved.match().awayTeam());
        }

        return ResponseEntity.ok(viewer.filter(saved, jwt));
    }

    /**
     * Kayıtlı analizi görebilir mi (v1 ile aynı kural): bitmiş ya da 60. dakikayı geçmiş maçta herkes, misafir yalnızca bugünün kendi ligindeki maçlarda.
     * Diğer maçlarda üyenin listede görebildiği gün (dün, bugün, yarın) gerekir.
     *
     * @param match Maç
     * @param jwt Doğrulanmış token
     * @param guestLeague Misafirin ligi
     * @param today İstanbul'a göre bugün
     * @param now Şimdi
     * @return Görebiliyorsa true
     */
    static boolean canSeeSaved(MatchSummary match, Jwt jwt, GuestLeague guestLeague, LocalDate today, OffsetDateTime now) {
        boolean open = ForecastService.isSavedPublic(match, now);
        if (MatchAccess.isGuest(jwt)) {
            return open && MatchAccess.isGuestAllowedToday(match, guestLeague, today);
        }

        return open || MatchAccess.isDateAllowed(jwt, match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate(), today);
    }

    /**
     * Bitmiş maçta kayıtlı tahminin sonucu ("Tahmin nasıl sonuçlandı ?"): seçilen tahminler tek tek tuttu / tutmadı.
     * Misafir kuralı diğer maç uçlarıyla aynı. Maç bitmediyse, tahmini yoksa ya da skor henüz yoksa 204.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Değerlendirme, 204 veya 404
     */
    @GetMapping("/{id}/settlement")
    public ResponseEntity<?> getSettlement(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        MatchSummary match = matches.getMatch(id).orElse(null);
        GuestLeague guestLeague = MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, guestLeague, matches.today()))) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
        }

        if (!MatchStatus.isFinished(match.status())) {
            return ResponseEntity.noContent().build();
        }

        ForecastSettlement.StoredForecast forecast = forecasts.storedForecast(id).orElse(null);
        if (forecast == null) {
            return ResponseEntity.noContent().build();
        }

        ForecastSettlement.Result result = forecasts.matchResult(id).orElseGet(() -> ForecastSettlement.fromMatch(match));
        MatchSettlementResponse settlement = result == null ? null : ForecastSettlement.build(forecast, result);

        return settlement == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(settlement);
    }

    /**
     * Maçın analizi; v1'deki GET /api/matches/{id}/forecast ile aynı kurallar.
     * - AI hız sınırı (kullanıcı başına, misafir IP'ye göre; v1 ile ortak sayaç) => 429 + Retry-After.
     * - Misafir yalnızca bugünün kendi ligindeki maçları açabilir; diğerleri yokmuş gibi 404.
     * - Günlük maç sınırı: bugün açılmış maç tekrar açılabilir; tahmini önbellekte olan (v1'de ya da v2'de yeni üretilmiş) açık maç ve kapalı maç sayılmaz. Hak yalnızca tahmin başarıyla dönünce düşer.
     * - Hazır tahmin varsa o döner (AI çağrılmaz); yoksa üretilir. Yanıt görüntüleyenin yetkisine göre filtrelenir.
     * - Okunurken güncel bilgiler eklenir (ForecastLiveDetails): skor, sonradan açıklanan 11, form, yayıncı, maç öncesi yenileme zamanı.
     * - refresh=true ("Yeniden analiz et", forecast.refresh yetkisi): hazır tahmin ve önbellekteki girdiler kullanılmaz, günlük hakka her zaman sayılır. Yetkisi olmayanda yok sayılır.
     *
     * @param id Maç numarası
     * @param refresh Yeniden analiz et
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Tahmin, 404, 409, 429 veya 502 / 503
     */
    @GetMapping("/{id}/forecast")
    public ResponseEntity<?> getForecast(@PathVariable int id, @RequestParam(defaultValue = "false") boolean refresh, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        OptionalLong retryAfter = aiRateLimit.check(jwt, request);
        if (retryAfter.isPresent()) {
            long seconds = retryAfter.getAsLong();

            return ResponseEntity.status(HttpStatus.TOO_MANY_REQUESTS)
                .header("Retry-After", String.valueOf(seconds))
                .body(ProblemDetail.forStatusAndDetail(HttpStatus.TOO_MANY_REQUESTS, Lang.t(request,
                    "Çok fazla istek gönderildi. " + seconds + " saniye sonra tekrar deneyin.",
                    "Too many requests. Please try again in " + seconds + " seconds.",
                    "Zu viele Anfragen. Versuche es in " + seconds + " Sekunden erneut.")));
        }

        MatchSummary match = matches.getMatch(id).orElse(null);
        GuestLeague guestLeague = MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, guestLeague, matches.today()))) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
        }

        boolean reanalyze = refresh && V1JwtClaims.hasPermission(jwt, FORECAST_REFRESH_PERMISSION);
        boolean counted = reanalyze ? !dailyLimit.isExempt(jwt) : countsTowardsDailyLimit(match, jwt);
        if (counted && !dailyLimit.canOpen(jwt, id)) {
            int limit = dailyLimit.limit();

            return problem(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                "Günlük analiz hakkın doldu (" + limit + "/" + limit + "). Bugün açtığın maçları tekrar görüntüleyebilirsin; yeni maçlar gece yarısı (TSİ) açılır.",
                "You have used all your daily analyses (" + limit + "/" + limit + "). You can still view the matches you opened today; new matches unlock at midnight (Istanbul time)."));
        }

        ForecastResult result = reanalyze ? forecastService.reanalyze(match, initiator(jwt)) : forecastService.forecast(match, initiator(jwt));
        if (counted) {
            dailyLimit.record(jwt, id);
        }

        return ResponseEntity.ok(viewer.filter(liveDetails.apply(result), jwt));
    }

    /**
     * İkinci yarı analizi: devre arasında maç başına bir kez üretilir (yalnızca HT; sonra değişmez). Üretilmişse aynısı döner; v1'deki CreateSecondHalf.
     * Günlük analiz hakkına sayılmaz (maç başına tek AI çağrısı, herkes aynısını görür). Erişim: Forecast__SecondHalfOpenToAll açıkken herkes; kapalıyken forecast.second-half yetkisi. Misafir yalnızca kendi maçlarında.
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return İkinci yarı analizini içeren tahmin; 403 / 404 / 409 / 429
     */
    @PostMapping("/{id}/second-half")
    public ResponseEntity<?> createSecondHalf(@PathVariable int id, @AuthenticationPrincipal Jwt jwt, HttpServletRequest request) {
        OptionalLong retryAfter = aiRateLimit.check(jwt, request);
        if (retryAfter.isPresent()) {
            long seconds = retryAfter.getAsLong();

            return ResponseEntity.status(HttpStatus.TOO_MANY_REQUESTS)
                .header("Retry-After", String.valueOf(seconds))
                .body(ProblemDetail.forStatusAndDetail(HttpStatus.TOO_MANY_REQUESTS, Lang.t(request,
                    "Çok fazla istek gönderildi. " + seconds + " saniye sonra tekrar deneyin.",
                    "Too many requests. Please try again in " + seconds + " seconds.",
                    "Zu viele Anfragen. Versuche es in " + seconds + " Sekunden erneut.")));
        }

        if (!viewer.canSeeSecondHalf(jwt)) {
            return problem(HttpStatus.FORBIDDEN, Lang.t("İkinci yarı analizi için yetkin yok.", "You do not have access to the second-half analysis."));
        }

        if (!viewer.secondHalfEnabled()) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("İkinci yarı analizi kapalı.", "Second-half analysis is disabled."));
        }

        if (MatchAccess.isGuest(jwt)) {
            MatchSummary match = matches.getMatch(id).orElse(null);
            GuestLeague guestLeague = MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader());
            if (match == null || !MatchAccess.isGuestAllowedToday(match, guestLeague, matches.today())) {
                return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
            }
        }

        ForecastResult result = forecastService.secondHalf(id, initiator(jwt));

        return ResponseEntity.ok(viewer.filter(liveDetails.apply(result), jwt));
    }

    /**
     * Tahmin üretilemedi (maç kapalı, AI cevabı okunamadı vb.); mesaj kullanıcıya gösterilir.
     *
     * @param ex Hata
     * @return Hata yanıtı
     */
    @ExceptionHandler(ForecastException.class)
    public ResponseEntity<ProblemDetail> onForecastError(ForecastException ex) {
        return problem(ex.getStatus(), ex.getMessage());
    }

    /**
     * AI sağlayıcı hatası ya da günlük AI kapasitesi doldu.
     *
     * @param ex Hata
     * @return Hata yanıtı
     */
    @ExceptionHandler(AiException.class)
    public ResponseEntity<ProblemDetail> onAiError(AiException ex) {
        return problem(ex.getStatus(), ex.getMessage());
    }

    /**
     * API-Football hataları (kota, plan kısıtı, erişilemiyor) kullanıcıya anlaşılır mesajla döner.
     *
     * @param ex Hata
     * @return Hata yanıtı
     */
    @ExceptionHandler(ApiFootballException.class)
    public ResponseEntity<ProblemDetail> onApiFootballError(ApiFootballException ex) {
        return ResponseEntity.status(ex.getStatus()).body(ProblemDetail.forStatusAndDetail(ex.getStatus(), ex.getMessage()));
    }

    /**
     * Kullanıcının görebileceği maçlar; liste ve "analyzed" uçlarının ortak kuralı.
     * Misafir: bugünün kendi ligindeki maçları (tarih yok sayılır). Diğerleri: istenen gün (izin varsa), dünden devam eden maçlarla.
     *
     * @param date Gün (yyyy-MM-dd)
     * @param jwt Doğrulanmış token
     * @param request İstek
     * @return Maçlar; tarih izinli değilse null
     */
    private List<MatchSummary> visibleMatches(String date, Jwt jwt, HttpServletRequest request) {
        LocalDate today = matches.today();
        if (MatchAccess.isGuest(jwt)) {
            return MatchAccess.filterForGuest(matches.getMatches(today), MatchAccess.guestLeague(request, rateLimit.trustCloudflareHeader()));
        }

        LocalDate day = parseDate(date, today);
        if (!MatchAccess.isDateAllowed(jwt, day, today)) {
            return null;
        }

        // Geçmiş gün: API-Football listesi bitmiş maçları elediği için liste kayıtlı analizlerden kurulur (skorlarıyla).
        if (MatchAccess.onlyAnalyzed(day, today)) {
            return forecasts.analyzedOnDay(day, matches::getMatch);
        }

        return matches.getMatchesWithCarryOver(day);
    }

    /**
     * Günlük hakka sayılır mı (v1'deki CountsTowardsDailyLimitAsync):
     * - Muaf kullanıcıda (Admin, misafir, forecast.unlimited) sayılmaz.
     * - Tahmin (v1 ile ortak) önbellekteyse sayılmaz; yoksa her yeni maç sayılır (kayıttan gösterilse de).
     * - Kapalı maç sayılmaz: analiz üretilmez, kapalı mesajı döner.
     *
     * @param match Maç
     * @param jwt Doğrulanmış token
     * @return Sayılacaksa true
     */
    private boolean countsTowardsDailyLimit(MatchSummary match, Jwt jwt) {
        if (dailyLimit.isExempt(jwt)) {
            return false;
        }

        if (forecasts.analyzedIds(List.of(match)).contains(match.id())) {
            return false;
        }

        return ForecastService.closedReason(match, OffsetDateTime.now(MatchProvider.ISTANBUL)) == null;
    }

    /**
     * İşlem kaydındaki kullanıcı adı; v1'deki Initiator gibi adı yoksa "guest".
     *
     * @param jwt Doğrulanmış token
     * @return Kullanıcı adı
     */
    private static String initiator(Jwt jwt) {
        String name = jwt.getClaimAsString(V1JwtClaims.NAME);

        return name == null || name.isEmpty() ? "guest" : name;
    }

    /**
     * @return Tarih izinli değil (400)
     */
    private static ResponseEntity<ProblemDetail> dateNotAllowed() {
        return problem(HttpStatus.BAD_REQUEST,
            Lang.t("Yalnızca dünün, bugünün ve yarının maçları görüntülenebilir.", "Only yesterday's, today's and tomorrow's matches can be viewed."));
    }

    /**
     * @param date Gün (yyyy-MM-dd)
     * @param today Bugün
     * @return Gün; yoksa veya geçersizse bugün
     */
    private static LocalDate parseDate(String date, LocalDate today) {
        if (date == null || date.isBlank()) {
            return today;
        }

        try {
            return LocalDate.parse(date.trim());
        } catch (DateTimeParseException ex) {
            return today;
        }
    }

    /**
     * @param status HTTP durumu
     * @param detail Kullanıcıya gösterilecek metin
     * @return Hata yanıtı
     */
    private static ResponseEntity<ProblemDetail> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }
}