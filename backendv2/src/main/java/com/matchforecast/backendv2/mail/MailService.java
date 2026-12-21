package com.matchforecast.backendv2.mail;

import java.io.UnsupportedEncodingException;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

import jakarta.annotation.PreDestroy;
import jakarta.mail.MessagingException;
import jakarta.mail.internet.InternetAddress;
import jakarta.mail.internet.MimeMessage;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.mail.MailException;
import org.springframework.mail.javamail.JavaMailSender;
import org.springframework.mail.javamail.MimeMessageHelper;
import org.springframework.stereotype.Service;

/**
 * SMTP ile HTML e-posta; v1'deki SmtpEmailSender ile aynı ayarlar (Smtp__*), Gmail'in 587 portunda STARTTLS.
 * Gönderen: Smtp__FromAddress, boşsa Smtp__Username; ad Smtp__FromName. Zaman aşımı Smtp__TimeoutSeconds (bağlantı, okuma ve yazma).
 * sendInBackground: yanıtı bekletmeyen gönderim (şifre sıfırlama); hata yalnızca loglanır. Tek iş parçacığıyla sırayla gönderilir.
 */
@Service
public class MailService {

    private static final Log LOG = LogFactory.getLog(MailService.class);

    private final JavaMailSender sender;
    private final String from;
    private final String fromName;
    private final ExecutorService background = Executors.newSingleThreadExecutor(runnable -> {
        Thread thread = new Thread(runnable, "mail-sender");
        thread.setDaemon(true);

        return thread;
    });

    /**
     * @param sender Spring'in SMTP istemcisi (spring.mail.*)
     * @param fromAddress Gönderen adres; boşsa kullanıcı adı
     * @param username SMTP kullanıcı adı (Gmail adresi)
     * @param fromName Gönderen adı
     */
    public MailService(JavaMailSender sender, @Value("${matchforecast.mail.from-address:}") String fromAddress,
                       @Value("${spring.mail.username:}") String username, @Value("${matchforecast.mail.from-name:MatchForecast API}") String fromName) {
        this.sender = sender;
        this.from = fromAddress == null || fromAddress.isBlank() ? username : fromAddress;
        this.fromName = fromName;
    }

    /**
     * HTML e-postayı gönderir ve sonucu bekler.
     *
     * @param to Alıcılar (boş adresler atlanır)
     * @param subject Konu
     * @param html Gövde (HTML)
     * @throws MailException Gönderilemezse (bağlantı, kimlik, zaman aşımı)
     * @throws IllegalStateException Gönderen adres ayarlanmamışsa
     */
    public void send(List<String> to, String subject, String html) {
        send(to, subject, html, true);
    }

    /**
     * E-postayı gönderir ve sonucu bekler.
     *
     * @param to Alıcılar (boş adresler atlanır)
     * @param subject Konu
     * @param body Gövde
     * @param html Gövde HTML mi (false: düz metin, yönetici bildirimleri)
     */
    private void send(List<String> to, String subject, String body, boolean html) {
        if (from == null || from.isBlank()) {
            throw new IllegalStateException("SMTP sender address is not configured (Smtp__Username / Smtp__FromAddress).");
        }

        MimeMessage message = sender.createMimeMessage();
        try {
            MimeMessageHelper helper = new MimeMessageHelper(message, "UTF-8");
            helper.setFrom(new InternetAddress(from, fromName, "UTF-8"));
            helper.setTo(to.stream().filter(address -> address != null && !address.isBlank()).toArray(String[]::new));
            helper.setSubject(subject);
            helper.setText(body, html);
        } catch (MessagingException | UnsupportedEncodingException ex) {
            throw new IllegalStateException("E-mail could not be prepared.", ex);
        }

        sender.send(message);
    }

    /**
     * Yanıtı bekletmeden gönderir; hata loglanır.
     *
     * @param to Alıcılar
     * @param subject Konu
     * @param html Gövde (HTML)
     * @param description Log'da görünecek açıklama (ör. "Password reset e-mail, user 42")
     */
    public void sendInBackground(List<String> to, String subject, String html, String description) {
        sendInBackground(to, subject, html, true, description);
    }

    /**
     * Düz metin e-postayı yanıtı bekletmeden gönderir (yönetici bildirimleri); hata loglanır.
     *
     * @param to Alıcılar
     * @param subject Konu
     * @param text Gövde (düz metin)
     * @param description Log'da görünecek açıklama
     */
    public void sendTextInBackground(List<String> to, String subject, String text, String description) {
        sendInBackground(to, subject, text, false, description);
    }

    private void sendInBackground(List<String> to, String subject, String body, boolean html, String description) {
        background.execute(() -> {
            try {
                send(to, subject, body, html);
            } catch (RuntimeException ex) {
                LOG.error(description + " could not be sent.", ex);
            }
        });
    }

    /**
     * Uygulama kapanırken kuyruktaki gönderimler biter (graceful shutdown).
     */
    @PreDestroy
    void shutdown() {
        background.shutdown();
    }
}