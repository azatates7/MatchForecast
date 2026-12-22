package com.matchforecast.backendv2.matches;

import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.List;

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.mail.MailService;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.core.env.Environment;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;

/**
 * API-Football günlük kota uyarısı; v1'deki ApiFootballQuotaTracker ile aynı kural ve aynı Redis kilidi, yani v1 ve v2'den toplam günde bir e-posta gider.
 * - Kalan istek OddsProvider__QuotaWarnPercent (20) yüzdesine inince yöneticiye günde bir kez "azaldı", kota bitince bir kez "doldu" e-postası.
 * - "Günde bir kez" Redis kilidiyle sağlanır (SET NX, UTC gününe göre anahtar; kota UTC günüyle yenilenir). Redis'e ulaşılamazsa e-posta gönderilmez (her istekte e-posta yağmasın).
 * - Gönderim isteği bekletmez; hata yalnızca loglanır. Smtp__Enabled kapalıysa ya da yönetici adresi yoksa gönderilmez.
 */
@Component
public class ApiFootballQuotaAlert {

    public static final String LOW = "low";
    public static final String EMPTY = "empty";

    private static final Log LOG = LogFactory.getLog(ApiFootballQuotaAlert.class);
    private static final Duration LOCK_TTL = Duration.ofHours(26);
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss xxx");

    private final StringRedisTemplate redis;
    private final MailService mail;
    private final String lockPrefix;
    private final int warnPercent;
    private final boolean smtpEnabled;
    private final List<String> adminEmails;
    private final String environment;

    /**
     * @param redis Spring'in string Redis istemcisi
     * @param mail E-posta
     * @param redisInstanceName V1'in Redis öneki (kilit v1 ile ortak)
     * @param warnPercent Uyarı eşiği (%); 0 = uyarı yok
     * @param smtpEnabled Yönetici e-postaları açık mı (v1'deki Smtp:Enabled)
     * @param environment Spring ortamı (yönetici adresleri ve ortam adı)
     */
    public ApiFootballQuotaAlert(StringRedisTemplate redis, MailService mail, @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                                 @Value("${OddsProvider__QuotaWarnPercent:20}") int warnPercent,
                                 @Value("${Smtp__Enabled:true}") boolean smtpEnabled,
                                 Environment environment) {
        this.redis = redis;
        this.mail = mail;
        this.lockPrefix = redisInstanceName + V1Keys.API_FOOTBALL_QUOTA_WARNED;
        this.warnPercent = warnPercent;
        this.smtpEnabled = smtpEnabled;
        this.adminEmails = adminEmails(environment);
        this.environment = environment.getProperty("ASPNETCORE_ENVIRONMENT", "Development");
    }

    /**
     * Yönetici adresleri: matchforecast.mail.admin-emails (Smtp__AdminEmails, virgülle ayrılmış); boşsa v1'in dizi biçimi (Smtp__AdminEmails__0, __1 ...; app_settings tablosundan da gelebilir).
     *
     * @param environment Spring ortamı
     * @return Adresler; yoksa boş liste
     */
    public static List<String> adminEmails(Environment environment) {
        List<String> addresses = new ArrayList<>();
        for (String address : environment.getProperty("matchforecast.mail.admin-emails", "").split(",")) {
            if (!address.isBlank()) {
                addresses.add(address.strip());
            }
        }

        if (!addresses.isEmpty()) {
            return List.copyOf(addresses);
        }

        for (int i = 0; i < 10; i++) {
            String address = environment.getProperty("Smtp__AdminEmails__" + i);
            if (address != null && !address.isBlank()) {
                addresses.add(address.strip());
            }
        }

        return List.copyOf(addresses);
    }

    /**
     * Uyarı seviyesi.
     *
     * @param limit Günlük hak
     * @param remaining Kalan
     * @param warnPercent Eşik (%)
     * @return "empty": kota bitti; "low": kalan eşikte veya altında; null: uyarı gerekmez
     */
    public static String warningLevel(int limit, int remaining, int warnPercent) {
        if (warnPercent <= 0 || limit <= 0) {
            return null;
        } else if (remaining <= 0) {
            return EMPTY;
        }

        return (long) remaining * 100 <= (long) limit * warnPercent ? LOW : null;
    }

    /**
     * Kota bilgisini değerlendirir; gerekiyorsa günde bir kez e-posta gönderir. Hiçbir zaman exception fırlatmaz.
     *
     * @param limit Günlük hak
     * @param remaining Kalan
     * @param now Şimdi (İstanbul)
     */
    public void check(int limit, int remaining, OffsetDateTime now) {
        String level = warningLevel(limit, remaining, warnPercent);
        if (level == null || !smtpEnabled || adminEmails.isEmpty()) {
            return;
        }

        String day = now.withOffsetSameInstant(ZoneOffset.UTC).toLocalDate().toString();
        try {
            Boolean locked = redis.opsForValue().setIfAbsent(lockPrefix + day + ":" + level, "1", LOCK_TTL);
            if (!Boolean.TRUE.equals(locked)) {
                return;
            }
        } catch (DataAccessException ex) {
            LOG.warn("API-Football quota warning lock failed: " + ex.getMessage());

            return;
        }

        boolean empty = EMPTY.equals(level);
        String subject = empty
            ? "[MatchForecast][" + environment + "] API-Football günlük kotası doldu (" + limit + "/" + limit + ")"
            : "[MatchForecast][" + environment + "] API-Football günlük kotası azaldı: " + remaining + "/" + limit + " kaldı";
        String body = "API-Football günlük istek kotası\n"
            + "Zaman   : " + now.format(TIME) + "\n"
            + "Kalan   : " + remaining + " / " + limit + "\n\n"
            + (empty
                ? "Kota doldu: maç listesi ve sonuç toplama, kota yenilenene kadar API-Football'dan veri alamaz (önbellekteki listeler gösterilmeye devam eder)."
                : "Kalan istek azaldı. Kota dolarsa maç listesi ve sonuç toplama, kota yenilenene kadar API-Football'dan veri alamaz.")
            + "\nGüncel durum yönetim panelindeki AI kullanım sekmesinde görülebilir. Bu uyarı aynı gün tekrar gönderilmez.";

        mail.sendTextInBackground(adminEmails, subject, body, "API-Football quota warning e-mail");
    }
}