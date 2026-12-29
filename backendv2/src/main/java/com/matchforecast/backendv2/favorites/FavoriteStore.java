package com.matchforecast.backendv2.favorites;

import java.time.Clock;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Optional;

import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.account.NotificationSettings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.response.account.PendingFavoriteResponse;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;

/**
 * Kullanıcının favori ligleri, favori maçları ve favori maç bildirim tercihleri; v1 ile aynı tablolar (user_favorite_leagues, match_favorites, users.*_notifications_off / _on).
 * Ekleme ve silme idempotenttir (birincil anahtar çakışması yok sayılır); v1 ve v2'den aynı anda eklenen favori tek satır kalır.
 * Zamanlar timestamptz: maç saati gerçek an olarak yazılır, "dün" ve "şimdi" İstanbul saatine göre hesaplanır (v1 ile aynı).
 */
@Service
public class FavoriteStore {

    public static final int MAX_FAVORITE_MATCHES = 50;
    public static final int MAX_LEAGUE_LENGTH = 200;

    // Bildirim durumu: gönderildi, bekliyor ya da kullanıcı o türü kapattı.
    public static final String SENT = "sent";
    public static final String PENDING = "pending";
    public static final String OFF = "off";

    private record FavoriteRow(int fixtureId, String homeTeam, String awayTeam, OffsetDateTime kickoff, OffsetDateTime lineupsNotifiedAt,
                               OffsetDateTime kickoffNotifiedAt) {
    }

    private final JdbcClient jdbc;
    private final Clock clock;
    private final int kickoffGraceMinutes;

    /**
     * @param jdbc JDBC istemcisi
     * @param clock Saat
     * @param kickoffGraceMinutes Başlamadan bu kadar dakika sonrasına kadar "maç başladı" bildirimi beklenir (v1'deki Push:KickoffGraceMinutes)
     */
    public FavoriteStore(JdbcClient jdbc, Clock clock, @Value("${Push__KickoffGraceMinutes:20}") int kickoffGraceMinutes) {
        this.jdbc = jdbc;
        this.clock = clock;
        this.kickoffGraceMinutes = Math.max(1, kickoffGraceMinutes);
    }

    // ---------- Favori ligler ----------

    /**
     * @param userId Kullanıcı
     * @return Lig anahtarları ("Ülke / Lig"), alfabetik
     */
    public List<String> leagues(int userId) {
        return jdbc.sql("SELECT league FROM matchforecast.user_favorite_leagues WHERE user_id = :userId ORDER BY league")
            .param("userId", userId).query(String.class).list();
    }

    /**
     * @param userId Kullanıcı
     * @param league Lig anahtarı (doğrulanmış, kırpılmış)
     * @return Güncel liste
     */
    public List<String> addLeague(int userId, String league) {
        jdbc.sql("""
                INSERT INTO matchforecast.user_favorite_leagues (user_id, league, created_at) VALUES (:userId, :league, :now)
                ON CONFLICT DO NOTHING
                """)
            .param("userId", userId).param("league", league).param("now", OffsetDateTime.now(clock)).update();

        return leagues(userId);
    }

    /**
     * @param userId Kullanıcı
     * @param league Lig anahtarı
     * @return Güncel liste
     */
    public List<String> removeLeague(int userId, String league) {
        jdbc.sql("DELETE FROM matchforecast.user_favorite_leagues WHERE user_id = :userId AND league = :league")
            .param("userId", userId).param("league", league).update();

        return leagues(userId);
    }

    // ---------- Favori maçlar ----------

    /**
     * Dünden bu yana başlayan / başlayacak favorilerin numaraları (başlama saatine göre).
     *
     * @param userId Kullanıcı
     * @return Maç numaraları
     */
    public List<Integer> matches(int userId) {
        return jdbc.sql("SELECT fixture_id FROM matchforecast.match_favorites WHERE user_id = :userId AND kickoff >= :since ORDER BY kickoff")
            .param("userId", userId).param("since", since()).query(Integer.class).list();
    }

    /**
     * @param userId Kullanıcı
     * @param fixtureId Maç
     * @return Zaten favoriyse true
     */
    public boolean isFavorite(int userId, int fixtureId) {
        return Boolean.TRUE.equals(jdbc.sql("SELECT EXISTS (SELECT 1 FROM matchforecast.match_favorites WHERE user_id = :userId AND fixture_id = :fixtureId)")
            .param("userId", userId).param("fixtureId", fixtureId).query(Boolean.class).single());
    }

    /**
     * @param userId Kullanıcı
     * @return Dünden bu yana başlayan / başlayacak favori sayısı (sınır için)
     */
    public int activeMatchCount(int userId) {
        return jdbc.sql("SELECT COUNT(*) FROM matchforecast.match_favorites WHERE user_id = :userId AND kickoff >= :since")
            .param("userId", userId).param("since", since()).query(Integer.class).single();
    }

    /**
     * @param userId Kullanıcı
     * @param match Maç (bitmemiş olduğu çağıranca kontrol edilmiştir)
     * @return Güncel liste
     */
    public List<Integer> addMatch(int userId, MatchSummary match) {
        jdbc.sql("""
                INSERT INTO matchforecast.match_favorites (user_id, fixture_id, kickoff, home_team, away_team, created_at)
                VALUES (:userId, :fixtureId, :kickoff, :homeTeam, :awayTeam, :now)
                ON CONFLICT DO NOTHING
                """)
            .param("userId", userId).param("fixtureId", match.id()).param("kickoff", match.kickoff())
            .param("homeTeam", trim(match.homeTeam())).param("awayTeam", trim(match.awayTeam())).param("now", OffsetDateTime.now(clock))
            .update();

        return matches(userId);
    }

    /**
     * @param userId Kullanıcı
     * @param fixtureId Maç
     * @return Güncel liste
     */
    public List<Integer> removeMatch(int userId, int fixtureId) {
        jdbc.sql("DELETE FROM matchforecast.match_favorites WHERE user_id = :userId AND fixture_id = :fixtureId")
            .param("userId", userId).param("fixtureId", fixtureId).update();

        return matches(userId);
    }

    /**
     * Zil panelindeki liste: en az bir bildirimi hâlâ bekleyen favoriler; v1'deki GET pending.
     * Veri yalnızca match_favorites ve kullanıcı tercihinden okunur (API-Football'a gidilmez). Başlama saatinden KickoffGraceMinutes fazla geçmiş maç listede yoktur.
     *
     * @param userId Kullanıcı
     * @return Bekleyen favoriler (başlama saatine göre)
     */
    public List<PendingFavoriteResponse> pending(int userId) {
        NotificationSettings settings = notificationSettings(userId).orElse(NotificationSettings.DEFAULT);
        OffsetDateTime from = OffsetDateTime.now(clock).minusMinutes(kickoffGraceMinutes);
        List<FavoriteRow> rows = jdbc.sql("""
                SELECT fixture_id, home_team, away_team, kickoff, lineups_notified_at, kickoff_notified_at
                FROM matchforecast.match_favorites
                WHERE user_id = :userId AND kickoff >= :from AND (lineups_notified_at IS NULL OR kickoff_notified_at IS NULL)
                ORDER BY kickoff
                """)
            .param("userId", userId).param("from", from)
            .query((rs, row) -> new FavoriteRow(rs.getInt("fixture_id"), rs.getString("home_team"), rs.getString("away_team"),
                rs.getObject("kickoff", OffsetDateTime.class), rs.getObject("lineups_notified_at", OffsetDateTime.class),
                rs.getObject("kickoff_notified_at", OffsetDateTime.class)))
            .list();

        return pending(rows.stream().map(row -> new PendingFavoriteResponse(row.fixtureId(), row.homeTeam(), row.awayTeam(),
            row.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime(),
            status(row.lineupsNotifiedAt() != null, !settings.lineups()), status(row.kickoffNotifiedAt() != null, !settings.kickoff()))).toList());
    }

    /**
     * @param favorites Satırlar
     * @return Yalnızca en az bir bildirimi bekleyenler
     */
    static List<PendingFavoriteResponse> pending(List<PendingFavoriteResponse> favorites) {
        return favorites.stream().filter(favorite -> PENDING.equals(favorite.lineupsStatus()) || PENDING.equals(favorite.kickoffStatus())).toList();
    }

    /**
     * @param sent Bildirim gönderildi mi
     * @param off Kullanıcı bu türü kapattı mı
     * @return sent / off / pending
     */
    static String status(boolean sent, boolean off) {
        if (sent) {
            return SENT;
        }

        return off ? OFF : PENDING;
    }

    // ---------- Bildirim tercihleri ----------

    /**
     * @param userId Kullanıcı
     * @return Tercihler; kullanıcı yoksa boş
     */
    public Optional<NotificationSettings> notificationSettings(int userId) {
        return jdbc.sql("""
                SELECT lineup_notifications_off, kickoff_notifications_off, goal_notifications_off, red_card_notifications_off,
                       half_time_notifications_on, full_time_notifications_off
                FROM matchforecast.users WHERE id = :userId
                """)
            .param("userId", userId)
            .query((rs, row) -> new NotificationSettings(!rs.getBoolean("lineup_notifications_off"), !rs.getBoolean("kickoff_notifications_off"),
                !rs.getBoolean("goal_notifications_off"), !rs.getBoolean("red_card_notifications_off"), rs.getBoolean("half_time_notifications_on"),
                !rs.getBoolean("full_time_notifications_off")))
            .optional();
    }

    /**
     * Boş (null) gelen tür değişmez.
     *
     * @param userId Kullanıcı
     * @param settings Yeni tercihler
     * @return Kaydedilen tercihler; kullanıcı yoksa boş
     */
    public Optional<NotificationSettings> saveNotificationSettings(int userId, NotificationSettings settings) {
        Optional<NotificationSettings> merged = notificationSettings(userId).map(settings::orElse);
        merged.ifPresent(saved -> jdbc.sql("""
                UPDATE matchforecast.users SET lineup_notifications_off = :lineupsOff, kickoff_notifications_off = :kickoffOff,
                    goal_notifications_off = :goalsOff, red_card_notifications_off = :redCardsOff,
                    half_time_notifications_on = :halfTimeOn, full_time_notifications_off = :fullTimeOff
                WHERE id = :userId
                """)
            .param("lineupsOff", !saved.lineups()).param("kickoffOff", !saved.kickoff()).param("goalsOff", !saved.goals())
            .param("redCardsOff", !saved.redCards()).param("halfTimeOn", saved.halfTime()).param("fullTimeOff", !saved.fullTime())
            .param("userId", userId).update());

        return merged;
    }

    /**
     * Dünün başı (İstanbul): gece yarısını geçen maç da listede kalsın.
     *
     * @return An
     */
    private OffsetDateTime since() {
        return OffsetDateTime.now(clock).atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate().minusDays(1)
            .atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime();
    }

    private static String trim(String name) {
        String value = name == null ? "" : name;

        return value.length() > 200 ? value.substring(0, 200) : value;
    }
}