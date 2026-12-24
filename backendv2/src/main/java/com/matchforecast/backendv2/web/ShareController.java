package com.matchforecast.backendv2.web;

import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZonedDateTime;
import java.time.format.DateTimeFormatter;
import java.time.temporal.ChronoUnit;
import java.util.Locale;

import com.matchforecast.backendv2.forecasts.ForecastReader;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.http.CacheControl;
import org.springframework.http.MediaType;
import org.springframework.http.ResponseEntity;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Paylaşım önizlemesi: GET /api/v2/share/{id}; v1'deki ShareController (nginx /m/{id} adresini buraya yönlendirir).
 * WhatsApp, Telegram, X gibi uygulamalar bağlantının önizlemesi için sayfayı okur ama JavaScript çalıştırmaz; bu yüzden paylaşılan adres /m/{id}'dir.
 * Nginx /match/{id} adresini açan bilinen önizleme botlarını da buraya gönderir (preview=true: yönlendirme yazılmaz, yoksa bot aynı adrese dönerdi).
 * Dönen küçük HTML'de maça özel Open Graph etiketleri (başlık: takımlar; açıklama: lig, gün, saat) ve genel görsel (/og-image.png) vardır; tarayıcı sayfayı açınca hemen uygulamadaki maça (/match/{id}) geçer.
 * Anonimdir (önizleme botları giriş yapmaz), bu yüzden API-Football'a ve yapay zekaya hiç gitmez: maç önbellekteki fikstürden, yoksa kayıtlı tahmindeki maçtan okunur; ikisi de yoksa genel önizleme döner.
 * Tahmin içeriği (skor, olasılık) yazılmaz: misafir sınırları ve günlük hak bu yoldan aşılmasın.
 */
@RestController
public class ShareController {

    private static final Locale TURKISH = Locale.forLanguageTag("tr-TR");
    private static final DateTimeFormatter WEEKDAY = DateTimeFormatter.ofPattern("EEEE", TURKISH);
    private static final DateTimeFormatter DAY_MONTH = DateTimeFormatter.ofPattern("d MMMM", TURKISH);
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("HH:mm", TURKISH);

    private final MatchProvider matches;
    private final ForecastReader forecasts;
    private final Clock clock;

    /**
     * @param matches Maç sağlayıcı (yalnızca önbellek)
     * @param forecasts Kayıtlı tahminler
     * @param clock Saat ("Bugün" / "Yarın" için)
     */
    public ShareController(MatchProvider matches, ForecastReader forecasts, Clock clock) {
        this.matches = matches;
        this.forecasts = forecasts;
        this.clock = clock;
    }

    /**
     * Maçın paylaşım önizlemesi (Open Graph etiketli HTML); tarayıcıyı uygulamadaki maça yönlendirir.
     *
     * @param id Maç numarası
     * @param request İstek (sitenin adresi: nginx'in ilettiği Host ve X-Forwarded-Proto)
     * @param preview true: /match/{id} adresini okuyan önizleme botu; yönlendirme yazılmaz ve ortak önbelleğe alınmaz (aynı adres tarayıcıya uygulamayı verir)
     * @return text/html sayfa (5 dakika önbelleklenebilir)
     */
    @GetMapping("/api/v2/share/{id}")
    public ResponseEntity<String> preview(@PathVariable int id, HttpServletRequest request,
                                          @RequestParam(defaultValue = "false") boolean preview) {
        MatchSummary match = matches.cachedMatch(id).or(() -> forecasts.storedMatch(id)).orElse(null);

        CacheControl cache = CacheControl.maxAge(Duration.ofMinutes(5));

        return ResponseEntity.ok()
            .cacheControl(preview ? cache.cachePrivate() : cache.cachePublic())
            .contentType(new MediaType(MediaType.TEXT_HTML, StandardCharsets.UTF_8))
            .body(html(match, id, origin(request), OffsetDateTime.now(clock), !preview));
    }

    /**
     * @param request İstek
     * @return Sitenin adresi ("https://matchforecast.online"); Open Graph görsel ve adreste tam adres ister
     */
    static String origin(HttpServletRequest request) {
        String forwardedProto = request.getHeader("X-Forwarded-Proto");
        String scheme = forwardedProto != null && !forwardedProto.isEmpty() ? forwardedProto : request.getScheme();
        String host = request.getHeader("Host");

        return scheme + "://" + (host != null && !host.isEmpty() ? host : request.getServerName());
    }

    /**
     * Önizleme sayfası: maç bilinmiyorsa genel başlık ve açıklama.
     *
     * @param match Maç; bilinmiyorsa null
     * @param id Maç numarası (yönlendirme adresi)
     * @param origin Sitenin adresi
     * @param now Şimdiki an
     * @param redirect Tarayıcı uygulamadaki maça yönlendirilsin mi
     * @return HTML metni
     */
    static String html(MatchSummary match, int id, String origin, OffsetDateTime now, boolean redirect) {
        String title = match == null ? "Maç Analiz" : match.homeTeam() + " – " + match.awayTeam();
        String description = match == null
            ? "Yapay zeka destekli maç analizi: form, eksikler, hakem ve en olası tahminler."
            : match.league() + " · " + when(match.kickoff(), now) + " · Yapay zeka destekli maç analizi";
        String app = "/match/" + id;
        String refresh = redirect ? "<meta http-equiv=\"refresh\" content=\"0;url=" + app + "\">\n" : "";

        return """
            <!doctype html>
            <html lang="tr">
            <head>
            <meta charset="utf-8">
            <title>%1$s · Maç Analiz</title>
            <meta name="description" content="%2$s">
            <meta property="og:type" content="website">
            <meta property="og:site_name" content="Maç Analiz">
            <meta property="og:title" content="%1$s">
            <meta property="og:description" content="%2$s">
            <meta property="og:url" content="%3$s">
            <meta property="og:image" content="%4$s">
            <meta property="og:image:width" content="1200">
            <meta property="og:image:height" content="630">
            <meta name="twitter:card" content="summary_large_image">
            %6$s</head>
            <body><a href="%5$s">%1$s</a></body>
            </html>""".formatted(escape(title), escape(description), escape(origin + "/match/" + id), escape(origin + "/og-image.png"), app, refresh);
    }

    /**
     * "Bugün 20:00", "Yarın 20:00", "Cumartesi 20:00" (6 gün içinde), sonrası "20 Aralık 20:00"; İstanbul saatiyle.
     *
     * @param kickoff Başlama zamanı
     * @param now Şimdiki an
     * @return Gün ve saat
     */
    static String when(OffsetDateTime kickoff, OffsetDateTime now) {
        ZonedDateTime at = kickoff.atZoneSameInstant(MatchProvider.ISTANBUL);
        LocalDate today = now.atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        long days = ChronoUnit.DAYS.between(today, at.toLocalDate());
        String day;
        if (days == 0) {
            day = "Bugün";
        } else if (days == 1) {
            day = "Yarın";
        } else if (days > 1 && days < 7) {
            day = at.format(WEEKDAY);
        } else {
            day = at.format(DAY_MONTH);
        }

        return day + " " + at.format(TIME);
    }

    /**
     * Yalnızca HTML'i bozan beş karakter kaçışlanır; Türkçe harfler olduğu gibi kalır.
     *
     * @param text Metin
     * @return Kaçışlanmış metin
     */
    private static String escape(String text) {
        return text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\"", "&quot;").replace("'", "&#39;");
    }
}