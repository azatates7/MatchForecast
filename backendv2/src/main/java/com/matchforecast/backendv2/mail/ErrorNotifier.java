package com.matchforecast.backendv2.mail;

import java.io.PrintWriter;
import java.io.StringWriter;
import java.time.Clock;
import java.time.Duration;
import java.time.Instant;
import java.time.format.DateTimeFormatter;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.matches.ApiFootballQuotaAlert;
import com.matchforecast.backendv2.matches.MatchProvider;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.core.env.Environment;
import org.springframework.stereotype.Component;

/**
 * 5xx hatalarını yöneticiye e-postayla bildirir; v1'deki EmailErrorNotifier ile aynı kurallar.
 * - Aynı hata (durum + tür + mesaj) Smtp__ThrottleMinutes (10) içinde bir kez gönderilir; adres anahtara girmez, aynı AI hatası her maç için ayrı e-posta olmaz.
 * - Aynı süre içinde en fazla MAX_ERRORS farklı hata gönderilir: kullanıcı e-postaları (şifre sıfırlama) aynı sırada beklemesin.
 * - Gönderim isteği bekletmez. Smtp__Enabled kapalıysa ya da yönetici adresi yoksa gönderilmez.
 */
@Component
public class ErrorNotifier {

    static final int MAX_ERRORS = 20;

    private static final Log LOG = LogFactory.getLog(ErrorNotifier.class);
    private static final int KEY_MESSAGE_LENGTH = 200;
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss xxx");

    private final Map<String, Instant> lastSent = new HashMap<>();
    private final MailService mail;
    private final Clock clock;
    private final Duration window;
    private final boolean enabled;
    private final List<String> adminEmails;
    private final String environment;

    /**
     * @param mail E-posta
     * @param clock Saat
     * @param throttleMinutes Aynı hatanın yeniden gönderilmeyeceği süre (dakika)
     * @param smtpEnabled Yönetici e-postaları açık mı (v1'deki Smtp:Enabled)
     * @param environment Spring ortamı (yönetici adresleri ve ortam adı)
     */
    public ErrorNotifier(MailService mail, Clock clock, @Value("${Smtp__ThrottleMinutes:10}") int throttleMinutes,
                         @Value("${Smtp__Enabled:true}") boolean smtpEnabled, Environment environment) {
        this.mail = mail;
        this.clock = clock;
        this.window = Duration.ofMinutes(throttleMinutes);
        this.adminEmails = ApiFootballQuotaAlert.adminEmails(environment);
        this.enabled = smtpEnabled && !adminEmails.isEmpty();
        this.environment = environment.getProperty("ASPNETCORE_ENVIRONMENT", "Development");
    }

    /**
     * Hatayı bildirir; beklemez.
     *
     * @param method HTTP metodu
     * @param path Adres
     * @param query Sorgu metni; yoksa null
     * @param status HTTP durumu
     * @param error Hata
     */
    public void notify(String method, String path, String query, int status, Throwable error) {
        if (!enabled) {
            return;
        }

        String type = error.getClass().getName();
        String message = error.getMessage() == null ? "" : error.getMessage();
        Instant now = clock.instant();
        if (!shouldSend(status + "|" + type + "|" + message.substring(0, Math.min(message.length(), KEY_MESSAGE_LENGTH)), now)) {
            return;
        }

        StringWriter stackTrace = new StringWriter();
        error.printStackTrace(new PrintWriter(stackTrace));
        String subject = "[MatchForecast][" + environment + "] HTTP " + status + " - " + method + " " + path;
        String body = "MatchForecast API v2 (Java) bir hata cevabı döndürdü.\n\n"
            + "Zaman       : " + now.atZone(MatchProvider.ISTANBUL).format(TIME) + "\n"
            + "Ortam       : " + environment + "\n"
            + "İstek       : " + method + " " + path + (query == null ? "" : "?" + query) + "\n"
            + "HTTP Status : " + status + "\n"
            + "Exception   : " + type + "\n\n"
            + "Mesaj:\n" + message + "\n\n"
            + "Stack trace:\n" + stackTrace + "\n"
            + "Not: Aynı hata " + window.toMinutes() + " dk içinde tekrar ederse yeni e-posta gönderilmez; hepsi api-v2 loglarındadır.";

        mail.sendTextInBackground(adminEmails, subject, body, "Error notification e-mail");
    }

    private synchronized boolean shouldSend(String key, Instant now) {
        lastSent.values().removeIf(sent -> !now.isBefore(sent.plus(window)));
        if (lastSent.containsKey(key)) {
            return false;
        }

        if (lastSent.size() >= MAX_ERRORS) {
            LOG.warn("Too many different errors; notification e-mail skipped.");

            return false;
        }

        lastSent.put(key, now);

        return true;
    }
}
