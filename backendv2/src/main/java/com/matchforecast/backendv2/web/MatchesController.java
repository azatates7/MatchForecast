package com.matchforecast.backendv2.web;

import java.time.LocalDate;
import java.time.format.DateTimeParseException;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.config.RateLimitProperties;
import com.matchforecast.backendv2.forecasts.ForecastReader;
import com.matchforecast.backendv2.forecasts.ForecastSettlement;
import com.matchforecast.backendv2.forecasts.ForecastViewer;
import com.matchforecast.backendv2.forecasts.SquadValues;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.matches.MatchSummary;
import com.matchforecast.backendv2.security.V1JwtClaims;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.ExceptionHandler;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Maç listesi, tek maç ve hazır tahminler; v1'deki /api/matches uçlarıyla aynı yanıt ve aynı erişim kuralları (MatchAccess).
 * Uçlar giriş ister (misafir de token'la gelir). Buradaki uçlar AI çağırmaz ve günlük analiz hakkından düşmez.
 */
@RestController
@RequestMapping("/api/v2/matches")
public class MatchesController {

    public static final String ACCURACY_VIEW_PERMISSION = "accuracy.view";

    private final MatchProvider matches;
    private final RateLimitProperties rateLimit;
    private final ForecastReader forecasts;
    private final ForecastViewer viewer;
    private final SquadValues squadValues;

    /**
     * @param matches Maç sağlayıcı
     * @param rateLimit Cloudflare başlıklarına güvenilip güvenilmeyeceği buradan okunur
     * @param forecasts Hazır tahmin okuyucu
     * @param viewer Görüntüleyene göre alan filtresi
     * @param squadValues Kadro değerleri
     */
    public MatchesController(MatchProvider matches, RateLimitProperties rateLimit, ForecastReader forecasts, ForecastViewer viewer,
                             SquadValues squadValues) {
        this.matches = matches;
        this.rateLimit = rateLimit;
        this.forecasts = forecasts;
        this.viewer = viewer;
        this.squadValues = squadValues;
    }

    /**
     * Verilen günün maçları; tarih yoksa veya geçersizse bugün (İstanbul).
     * Misafir: yalnızca bugünün kendi ligindeki maçları. Matches.any-date yetkisi olmayanlar: bugün ve yarın (aksi halde 400).
     * Bugünün listesinde dün akşam başlayıp hâlâ süren maçlar da var.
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

        return ResponseEntity.ok(forecasts.analyzedIds(visible));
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
        boolean abroad = MatchAccess.isAbroad(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, abroad, matches.today()))) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
        }

        return ResponseEntity.ok(match);
    }

    /**
     * Maçın kayıtlı son tahmini; analizi kapalı maçta da (bitti, 60. dk geçti, ertelendi).
     * Yalnızca accuracy.view yetkisi (Admin): normal akışta kapalı maçta eski analiz gösterilmez. Kayıt yoksa 204.
     * V1 önce kendi önbelleğine bakar; v2 doğrudan veritabanından okur (tahmin üretilir üretilmez kaydedildiği için içerik aynıdır).
     *
     * @param id Maç numarası
     * @param jwt Doğrulanmış token
     * @return Tahmin, 204 veya 403
     */
    @GetMapping("/{id}/forecast/saved")
    public ResponseEntity<?> getSavedForecast(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        if (!V1JwtClaims.hasPermission(jwt, ACCURACY_VIEW_PERMISSION)) {
            return problem(HttpStatus.FORBIDDEN, Lang.t("Bu işlem için yetkiniz yok.", "You do not have permission for this action."));
        }

        Map<String, Object> saved = forecasts.saved(id).orElse(null);
        if (saved == null) {
            return ResponseEntity.noContent().build();
        }

        if (saved.get("match") instanceof Map<?, ?> match) {
            squadValues.apply(saved, String.valueOf(match.get("homeTeam")), String.valueOf(match.get("awayTeam")));
        }

        viewer.filter(saved, jwt);

        return ResponseEntity.ok(saved);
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
        boolean abroad = MatchAccess.isAbroad(request, rateLimit.trustCloudflareHeader());
        if (match == null || (MatchAccess.isGuest(jwt) && !MatchAccess.isGuestAllowedToday(match, abroad, matches.today()))) {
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
        ForecastSettlement.Response settlement = result == null ? null : ForecastSettlement.build(forecast, result);

        return settlement == null ? ResponseEntity.noContent().build() : ResponseEntity.ok(settlement);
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
            return MatchAccess.filterForGuest(matches.getMatches(today), MatchAccess.isAbroad(request, rateLimit.trustCloudflareHeader()));
        }

        LocalDate day = parseDate(date, today);
        if (!MatchAccess.isDateAllowed(jwt, day, today)) {
            return null;
        }

        return matches.getMatchesWithCarryOver(day);
    }

    /**
     * @return Tarih izinli değil (400)
     */
    private static ResponseEntity<ProblemDetail> dateNotAllowed() {
        return problem(HttpStatus.BAD_REQUEST,
            Lang.t("Yalnızca bugünün ve yarının maçları görüntülenebilir.", "Only today's and tomorrow's matches can be viewed."));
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