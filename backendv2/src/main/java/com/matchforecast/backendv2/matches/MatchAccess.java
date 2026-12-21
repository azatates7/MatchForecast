package com.matchforecast.backendv2.matches;

import java.time.LocalDate;
import java.util.List;

import com.matchforecast.backendv2.security.V1JwtClaims;
import jakarta.servlet.http.HttpServletRequest;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Maç uçlarının erişim kuralları; v1'deki GuestAccess ve MatchDateAccess ile aynı.
 * Misafir (Guest rolü):
 * - Yalnızca bugünün maçları (tarih parametresi yok sayılır).
 * - Yalnızca tek lig: Türkiye'den erişimde Türkiye / Süper Lig, Türkiye dışından erişimde İngiltere / Premier League (ülke Cloudflare'in CF-IPCountry başlığından).
 * Diğer kullanıcılar: bugün ve yarın; matches.any-date yetkisi olanlar her gün.
 */
public final class MatchAccess {

    public static final String GUEST_ROLE = "Guest";
    public static final String ANY_DATE_PERMISSION = "matches.any-date";
    public static final int DAYS_AHEAD = 1;
    public static final int DAYS_BACK = 1;

    static final String COUNTRY = "Turkey";
    static final String LEAGUE = "Süper Lig";
    static final String ABROAD_COUNTRY = "England";
    static final String ABROAD_LEAGUE = "Premier League";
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
     * İstek Türkiye dışından mı geliyor.
     * Başlık yalnızca API'ye sadece Cloudflare üzerinden erişilebiliyorsa (RateLimiting__TrustCloudflareHeader) dikkate alınır; aksi halde istemci başlığı kendisi gönderebilir.
     * Başlık yoksa, güvenilmiyorsa veya ülke bilinmiyorsa ("XX") Türkiye kabul edilir.
     *
     * @param request İstek
     * @param trustCloudflareHeader Cloudflare başlıklarına güvenilsin mi
     * @return Ülke biliniyor ve Türkiye değilse true
     */
    public static boolean isAbroad(HttpServletRequest request, boolean trustCloudflareHeader) {
        if (!trustCloudflareHeader) {
            return false;
        }

        String code = request.getHeader(COUNTRY_HEADER);
        if (code == null) {
            return false;
        }

        code = code.trim();

        return code.length() == 2 && !"TR".equalsIgnoreCase(code) && !"XX".equalsIgnoreCase(code);
    }

    /**
     * Maç misafirin liginden mi.
     *
     * @param match Maç
     * @param abroad Türkiye dışından mı
     * @return Misafir görebiliyorsa true
     */
    public static boolean isGuestLeague(MatchSummary match, boolean abroad) {
        return (abroad ? ABROAD_COUNTRY : COUNTRY).equalsIgnoreCase(match.country())
            && (abroad ? ABROAD_LEAGUE : LEAGUE).equalsIgnoreCase(match.league());
    }

    /**
     * Misafir bu maçı açabilir mi: kendi ligi ve İstanbul'a göre bugün.
     *
     * @param match Maç
     * @param abroad Türkiye dışından mı
     * @param today İstanbul'a göre bugün
     * @return Açabiliyorsa true
     */
    public static boolean isGuestAllowedToday(MatchSummary match, boolean abroad, LocalDate today) {
        return isGuestLeague(match, abroad) && match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate().equals(today);
    }

    /**
     * Misafirin görebileceği ligin frontend anahtarı ("Ülke / Lig"); v1'deki GuestAccess.LeagueKey.
     *
     * @param abroad İstek Türkiye dışından mı
     * @return "Turkey / Süper Lig" veya "England / Premier League"
     */
    public static String leagueKey(boolean abroad) {
        return abroad ? ABROAD_COUNTRY + " / " + ABROAD_LEAGUE : COUNTRY + " / " + LEAGUE;
    }

    /**
     * Misafirin görebileceği maçlar.
     *
     * @param matches Maçlar
     * @param abroad Türkiye dışından mı
     * @return Misafirin ligindeki maçlar
     */
    public static List<MatchSummary> filterForGuest(List<MatchSummary> matches, boolean abroad) {
        return matches.stream().filter(match -> isGuestLeague(match, abroad)).toList();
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