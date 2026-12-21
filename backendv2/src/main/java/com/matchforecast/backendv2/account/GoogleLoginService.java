package com.matchforecast.backendv2.account;

import java.security.SecureRandom;
import java.time.Clock;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.Locale;
import java.util.Optional;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DuplicateKeyException;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.support.TransactionTemplate;

/**
 * Google ile giriş; v1'deki GoogleLoginAsync ile aynı kurallar ve aynı tablolar (user_logins, provider "Google").
 * - Google hesabı daha önce bağlandıysa o kullanıcı açılır.
 * - Bağlı değilse Google'ın doğruladığı e-postayla eşleşen hesaba bağlanır; hesap yoksa yeni hesap açılır (kullanıcı adı e-postanın @ öncesinden, varsayılan "User" rolü, şifresiz).
 * - E-postası doğrulanmamış eski bir hesap Google'a bağlanırken şifresi ve oturumları silinir: e-postayı başkası adına kaydeden biri hesaba erişimini kaybeder.
 * - Silinmiş hesap Google ile açılmaz (410, kayıt ekranına yönlendirilir); yeni Google bağlantısı da kaydedilmez.
 * - Google girişi şifre kilidine takılmaz, ama 2FA açıksa kod yine istenir.
 * Satırlar JDBC ile yazılır (RegistrationService ile aynı sorgular); kayıt ve giriş tek işlemde yapılır.
 */
@Service
public class GoogleLoginService {

    public static final String PROVIDER = "Google";

    private static final Log LOG = LogFactory.getLog(GoogleLoginService.class);
    private static final SecureRandom RANDOM = new SecureRandom();

    private record ExistingUser(int id, String userName, String email, boolean emailConfirmed, boolean active, boolean deleted) {
    }

    private final JdbcClient jdbc;
    private final TransactionTemplate transactions;
    private final AuthService auth;
    private final RegistrationService registration;
    private final Clock clock;

    /**
     * @param jdbc JDBC istemcisi
     * @param transactions İşlem şablonu
     * @param auth Giriş (2FA / token)
     * @param registration Kayıt (yeni kullanıcı sorguları, hoş geldin e-postası)
     * @param clock Saat
     */
    public GoogleLoginService(JdbcClient jdbc, TransactionTemplate transactions, AuthService auth, RegistrationService registration, Clock clock) {
        this.jdbc = jdbc;
        this.transactions = transactions;
        this.auth = auth;
        this.registration = registration;
        this.clock = clock;
    }

    /**
     * @param google Doğrulanmış Google kullanıcısı
     * @return Giriş sonucu (token, 2FA challenge, silinmiş hesap veya başarısız)
     */
    public LoginOutcome login(GoogleIdTokenValidator.GoogleUser google) {
        boolean[] created = {false};
        String[] newUserName = {null};
        LoginOutcome outcome;
        try {
            outcome = transactions.execute(status -> {
                OffsetDateTime now = OffsetDateTime.ofInstant(clock.instant(), ZoneOffset.UTC);
                Optional<Integer> linked = jdbc.sql("""
                        SELECT user_id FROM matchforecast.user_logins WHERE provider = :provider AND provider_key = :key
                        """)
                    .param("provider", PROVIDER).param("key", google.subject())
                    .query(Integer.class).optional();

                ExistingUser user;
                if (linked.isPresent()) {
                    user = findUser("id = :value", linked.get()).orElse(null);
                    if (user == null) {
                        return LoginOutcome.failed();
                    }

                    jdbc.sql("UPDATE matchforecast.user_logins SET updated_at = :now WHERE provider = :provider AND provider_key = :key")
                        .param("now", now).param("provider", PROVIDER).param("key", google.subject()).update();
                } else {
                    if (!google.emailVerified()) {
                        return LoginOutcome.failed();
                    }

                    String email = google.email().trim().toLowerCase(Locale.ROOT);
                    user = findUser("email = :value", email).orElse(null);
                    if (user != null && (!user.active() || user.deleted())) {
                        // V1'deki gibi kontrol kayıttan önce: silinmiş / pasif hesaba bağlantı yazılmaz.
                        return user.deleted() && user.active() ? LoginOutcome.deleted(user.userName(), user.email()) : LoginOutcome.failed();
                    }

                    int userId;
                    if (user == null) {
                        newUserName[0] = uniqueUserName(email);
                        userId = jdbc.sql(RegistrationService.INSERT_USER)
                            .param("userName", newUserName[0]).param("email", email).param("displayName", trim(google.name(), 100))
                            .param("passwordHash", null).param("now", now)
                            .query(Integer.class).single();
                        jdbc.sql(RegistrationService.ADD_DEFAULT_ROLE).param("userId", userId).param("now", now).update();
                        created[0] = true;
                    } else {
                        userId = user.id();
                        if (!user.emailConfirmed()) {
                            LOG.warn("Account with unverified e-mail is being linked to Google; password and sessions removed. UserId: " + userId);
                            jdbc.sql("UPDATE matchforecast.users SET password_hash = NULL WHERE id = :id").param("id", userId).update();
                            jdbc.sql("DELETE FROM matchforecast.refresh_tokens WHERE user_id = :id").param("id", userId).update();
                        }

                        jdbc.sql("UPDATE matchforecast.users SET email_confirmed = TRUE WHERE id = :id").param("id", userId).update();
                    }

                    jdbc.sql("""
                            INSERT INTO matchforecast.user_logins (user_id, provider, provider_key, provider_display_name, created_at, created_by, updated_at, status, is_deleted)
                            VALUES (:userId, :provider, :key, :name, :now, 'System', :now, 0, FALSE)
                            """)
                        .param("userId", userId).param("provider", PROVIDER).param("key", google.subject())
                        .param("name", trim(google.name(), 100)).param("now", now)
                        .update();
                    user = findUser("id = :value", userId).orElseThrow();
                }

                if (!user.active()) {
                    return LoginOutcome.failed();
                } else if (user.deleted()) {
                    return LoginOutcome.deleted(user.userName(), user.email());
                }

                return auth.firstFactorPassed(user.id());
            });
        } catch (DuplicateKeyException ex) {
            // Aynı Google hesabıyla eşzamanlı iki ilk giriş: ikincisini unique index reddeder; kullanıcı tekrar dener.
            LOG.info("Concurrent first Google sign-in rejected: " + ex.getMessage());

            return LoginOutcome.failed();
        }

        if (created[0]) {
            registration.sendWelcomeEmail(google.email().trim().toLowerCase(Locale.ROOT), newUserName[0], trim(google.name(), 100), true);
        }

        return outcome == null ? LoginOutcome.failed() : outcome;
    }

    /**
     * Kullanıcı adı e-postanın @ öncesinden türetilir (yalnızca a-z 0-9 . _ -); 3 karakterden kısaysa "user". Doluysa sonuna 4 haneli rastgele sayı eklenir.
     *
     * @param email Küçük harfli e-posta
     * @return Boştaki kullanıcı adı
     */
    String uniqueUserName(String email) {
        String base = baseUserName(email);
        String userName = base;
        while (Boolean.TRUE.equals(jdbc.sql("SELECT EXISTS (SELECT 1 FROM matchforecast.users WHERE user_name = :userName)")
            .param("userName", userName).query(Boolean.class).single())) {
            userName = base + (1000 + RANDOM.nextInt(9000));
        }

        return userName;
    }

    /**
     * @param email Küçük harfli e-posta
     * @return V1'deki kuralla temel kullanıcı adı
     */
    static String baseUserName(String email) {
        String base = email.split("@", -1)[0].replaceAll("[^a-z0-9._-]", "");
        if (base.length() < 3) {
            base = "user";
        }

        return base.substring(0, Math.min(base.length(), 40));
    }

    private Optional<ExistingUser> findUser(String condition, Object value) {
        return jdbc.sql("SELECT id, user_name, email, email_confirmed, is_active, is_deleted FROM matchforecast.users WHERE " + condition)
            .param("value", value)
            .query((rs, row) -> new ExistingUser(rs.getInt("id"), rs.getString("user_name"), rs.getString("email"),
                rs.getBoolean("email_confirmed"), rs.getBoolean("is_active"), rs.getBoolean("is_deleted")))
            .optional();
    }

    private static String trim(String text, int max) {
        if (text == null || text.isBlank()) {
            return null;
        }

        String value = text.trim();

        return value.length() <= max ? value : value.substring(0, max);
    }
}