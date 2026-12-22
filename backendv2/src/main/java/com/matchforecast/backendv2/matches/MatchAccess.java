package com.matchforecast.backendv2.matches;

import java.time.LocalDate;
import java.util.List;
import java.util.Locale;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.security.V1JwtClaims;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Maç uçlarının erişim kuralları; v1'deki GuestAccess ve MatchDateAccess ile aynı.
 * Misafir (Guest rolü):
 * - Yalnızca bugünün maçları (tarih parametresi yok sayılır).
 * - Yalnızca tek lig (GuestLeague): bağlandığı ülkenin popüler birinci ligi, popüler ligi olmayan ülkede İngiltere / Premier League (ülke Cloudflare'in CF-IPCountry başlığından).
 * Diğer kullanıcılar: bugün ve yarın; matches.any-date yetkisi olanlar her gün.
 */
public final class MatchAccess {

    public static final String GUEST_ROLE = "Guest";
    public static final String ANY_DATE_PERMISSION = "matches.any-date";
    public static final int DAYS_AHEAD = 1;
    public static final int DAYS_BACK = 1;

    static final String COUNTRY_HEADER = "CF-IPCountry";

    private MatchAccess() {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Misafir hesabı ise true
     */
    public static boolean isGuest(Jwt jwt) {
        return V1JwtClaims.roles(jwt).contains(GUEST_ROLE);
    }

    /**
     * İsteğin geldiği ülkenin kodu; v1'deki GuestAccess.CountryCode.
     * Başlık yalnızca API'ye sadece Cloudflare üzerinden erişilebiliyorsa (RateLimiting__TrustCloudflareHeader) dikkate alınır; aksi halde istemci başlığı kendisi gönderebilir.
     *
     * @param request İstek
     * @param trustCloudflareHeader Cloudflare başlıklarına güvenilsin mi
     * @return Büyük harfle ülke kodu ("DE"); başlık yoksa, güvenilmiyorsa veya ülke bilinmiyorsa ("XX") null
     */
    static String countryCode(HttpServletRequest request, boolean trustCloudflareHeader) {
        String header = trustCloudflareHeader ? request.getHeader(COUNTRY_HEADER) : null;
        if (header == null) {
            return null;
        }

        String code = header.trim().toUpperCase(Locale.ROOT);

        return code.length() == 2 && !"XX".equals(code) ? code : null;
    }

    /**
     * Misafirin göreceği lig: ülkenin popüler birinci ligi (Almanya: Bundesliga), popüler ligi olmayan ülkede Premier League, ülke bilinmiyorsa Süper Lig.
     *
     * @param request İstek
     * @param trustCloudflareHeader Cloudflare başlıklarına güvenilsin mi
     * @return Misafirin ligi
     */
    public static GuestLeague guestLeague(HttpServletRequest request, boolean trustCloudflareHeader) {
        String code = countryCode(request, trustCloudflareHeader);

        return code == null ? GuestLeague.HOME : GuestLeague.BY_COUNTRY.getOrDefault(code, GuestLeague.DEFAULT);
    }

    /**
     * Kullanıcı dil seçmediyse arayüzün açılacağı dil: Türkiye'den Türkçe, Almanya'dan Almanca, diğer ülkelerden İngilizce.
     *
     * @param request İstek
     * @param trustCloudflareHeader Cloudflare başlıklarına güvenilsin mi
     * @return "tr", "de" ya da "en"; ülke bilinmiyorsa null (tarayıcı dili geçerli kalır)
     */
    public static String defaultLang(HttpServletRequest request, boolean trustCloudflareHeader) {
        String code = countryCode(request, trustCloudflareHeader);
        if (code == null) {
            return null;
        }

        return switch (code) {
            case "TR" -> "tr";
            case "DE" -> "de";
            default -> "en";
        };
    }

    /**
     * Misafir bu maçı açabilir mi: kendi ligi ve İstanbul'a göre bugün.
     *
     * @param match Maç
     * @param league Misafirin ligi
     * @param today İstanbul'a göre bugün
     * @return Açabiliyorsa true
     */
    public static boolean isGuestAllowedToday(MatchSummary match, GuestLeague league, LocalDate today) {
        return league.contains(match) && match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate().equals(today);
    }

    /**
     * Misafirin görebileceği maçlar.
     *
     * @param matches Maçlar
     * @param league Misafirin ligi
     * @return Misafirin ligindeki maçlar
     */
    public static List<MatchSummary> filterForGuest(List<MatchSummary> matches, GuestLeague league) {
        return matches.stream().filter(league::contains).toList();
    }

    /**
     * Kullanıcı bu günün maçlarını görebilir mi.
     *
     * @param jwt Doğrulanmış token
     * @param date İstenen gün
     * @param today İstanbul'a göre bugün
     * @return Görebiliyorsa true
     */
    public static boolean isDateAllowed(Jwt jwt, LocalDate date, LocalDate today) {
        return V1JwtClaims.hasPermission(jwt, ANY_DATE_PERMISSION)
            || (!date.isBefore(today.minusDays(DAYS_BACK)) && !date.isAfter(today.plusDays(DAYS_AHEAD)));
    }

    /**
     * Geçmiş gün: liste kayıtlı analizlerden kurulur (API-Football listesi bitmiş maçları eler); v1'deki MatchDateAccess.OnlyAnalyzed.
     *
     * @param date İstenen gün
     * @param today İstanbul'a göre bugün
     * @return Geçmiş günse true
     */
    public static boolean onlyAnalyzed(LocalDate date, LocalDate today) {
        return date.isBefore(today);
    }
}