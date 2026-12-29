package com.matchforecast.backendv2.account;

import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.admin.AdminGuard;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Kullanıcının kendi hesabını silmesi ("Hesabım" => Hesabı sil); v1'deki AuthService.DeleteAccountAsync ile aynı kurallar.
 * Yumuşak silme: users satırı kalır (is_deleted, deleted_at); görünen ad, 2FA ve kurtarma telefonu temizlenir. Rol ve grup atamaları, favoriler, bildirim abonelikleri, Google girişi, bekleyen şifre sıfırlama ve telefon kodları silinir; tüm oturumlar kapanır.
 * Aynı e-postayla yeniden kayıt hesabı geri açar (RegistrationService). Misafir hesabı ve son aktif Admin silinemez.
 */
@Service
public class AccountDeletion {

    private static final Log LOG = LogFactory.getLog(AccountDeletion.class);

    // Hesapla birlikte silinen satırlar (user_id kolonu olan tablolar).
    private static final List<String> USER_TABLES = List.of("phone_verifications", "push_subscriptions", "user_favorite_leagues", "match_favorites",
        "user_logins", "password_reset_tokens", "user_roles", "user_groups");

    private final JdbcClient jdbc;
    private final AdminGuard guard;
    private final Clock clock;

    /**
     * @param jdbc JDBC istemcisi
     * @param guard Son Admin koruması
     * @param clock Saat
     */
    public AccountDeletion(JdbcClient jdbc, AdminGuard guard, Clock clock) {
        this.jdbc = jdbc;
        this.guard = guard;
        this.clock = clock;
    }

    /**
     * @param userId Hesabını silen kullanıcı
     * @return null: silindi; değilse kullanıcıya gösterilecek hata metni
     */
    @Transactional
    public String delete(int userId) {
        boolean exists = jdbc.sql("select count(*) from matchforecast.users where id = :id and not is_deleted").param("id", userId)
            .query(Long.class).single() > 0;
        if (!exists) {
            return Lang.t("Hesap bulunamadı.", "Account not found.", "Konto nicht gefunden.");
        }

        boolean guest = jdbc.sql("""
                select count(*) from matchforecast.user_roles ur join matchforecast.roles r on r.id = ur.role_id
                where ur.user_id = :id and r.name = :guest
                """)
            .param("id", userId)
            .param("guest", AccessResolver.GUEST_ROLE)
            .query(Long.class)
            .single() > 0;
        if (guest) {
            return Lang.t("Misafir hesabı silinemez.", "The guest account cannot be deleted.");
        }

        // Kullanıcı Admin ise ondan sonra en az bir aktif Admin kalmalı (kendi hesabını silmesi "kendi Admin'liğini kaldırma" sayılmaz).
        if (guard.isAdmin(userId) && guard.checkLoss(List.of(userId), null) != null) {
            return AdminGuard.lastAdminMessage();
        }

        OffsetDateTime now = OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
        jdbc.sql("""
                update matchforecast.users set is_deleted = true, deleted_at = :now, updated_at = :now, display_name = null,
                    lineup_notifications_off = false, kickoff_notifications_off = false, goal_notifications_off = false,
                    red_card_notifications_off = false, full_time_notifications_off = false, half_time_notifications_on = false,
                    two_factor_enabled = false, two_factor_secret = null, two_factor_recovery_codes = null, two_factor_last_used_step = null,
                    telephone = null, telephone_hint = null, telephone_verified = false
                where id = :id
                """)
            .param("id", userId)
            .param("now", now)
            .update();
        for (String table : USER_TABLES) {
            jdbc.sql("delete from matchforecast." + table + " where user_id = :id").param("id", userId).update();
        }

        jdbc.sql("update matchforecast.refresh_tokens set revoked_at = :now where user_id = :id and revoked_at is null")
            .param("id", userId)
            .param("now", now)
            .update();
        LOG.info("Account deleted by its owner (soft delete). UserId: " + userId);

        return null;
    }
}