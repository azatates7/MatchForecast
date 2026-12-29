package com.matchforecast.backendv2.favorites;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.function.Function;

import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.jobs.BackgroundTask;
import com.matchforecast.backendv2.locks.DistributedLock;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.push.PushNotifier;
import com.matchforecast.backendv2.push.PushSender.PushMessage;
import com.matchforecast.backendv2.push.PushSender;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Favori maç bildirimleri; v1'deki FavoriteNotificationWorker ile aynı kadro ve başlama kuralları, dakikada bir tarar. Varsayılan kapalıdır, bildirimleri v1 gönderir.
 * Gol, kırmızı kart, devre arası ve maç sonu bildirimleri yalnızca v1'dedir.
 * - Kadro: maça Push__LineupLeadMinutes (60) kala, iki takımın resmi 11'i açıklanınca bir kez. Maç başlayınca ya da bitince sessizce kapanır.
 * - Başlama: durum canlıya geçince bir kez, başlama saatinden en geç Push__KickoffGraceMinutes (20) sonra.
 * - En fazla bir kez: satır önce işaretlenir, sonra gönderilir. İşaretleme koşulludur, yani aynı satırı iki örnek birden gönderemez.
 * - Türü kapatan kullanıcıya gönderilmez ama satırı işaretlenir; sonradan açınca geçmiş maç için bildirim gelmez.
 * - Favoriler başlama saatinden 2 gün sonra silinir.
 */
@Component
public class FavoriteNotifications implements BackgroundTask {

    static final int RETENTION_DAYS = 2;

    private static final Duration RUNNING_TTL = Duration.ofMinutes(2);
    private static final DateTimeFormatter HOUR_MINUTE = DateTimeFormatter.ofPattern("HH:mm");
    private static final Log LOG = LogFactory.getLog(FavoriteNotifications.class);

    private record Favorite(int userId, OffsetDateTime kickoff, boolean lineupsWaiting, boolean kickoffWaiting, boolean lineupsMuted,
                            boolean kickoffMuted) {
    }

    private record Outgoing(List<Integer> userIds, Function<String, PushMessage> message) {
    }

    private final JdbcClient jdbc;
    private final MatchProvider matches;
    private final MatchDataProvider data;
    private final PushNotifier notifier;
    private final DistributedLock locks;
    private final Clock clock;
    private final boolean enabled;
    private final Duration lead;
    private final Duration grace;

    /**
     * @param jdbc JDBC istemcisi
     * @param matches Maç sağlayıcı
     * @param data Resmi 11'ler
     * @param notifier Push bildirimi
     * @param sender Push ayarı (kapalıysa iş çalışmaz)
     * @param locks Örnekler arası kilit
     * @param clock Saat
     * @param jobs İş ayarları
     * @param lineupLeadMinutes Kadro bildiriminin en erken zamanı (maça kalan dakika)
     * @param kickoffGraceMinutes Başlama bildiriminin en geç zamanı (başlamadan sonraki dakika)
     */
    public FavoriteNotifications(JdbcClient jdbc, MatchProvider matches, MatchDataProvider data, PushNotifier notifier, PushSender sender,
                                 DistributedLock locks, Clock clock, JobsProperties jobs,
                                 @Value("${Push__LineupLeadMinutes:60}") int lineupLeadMinutes,
                                 @Value("${Push__KickoffGraceMinutes:20}") int kickoffGraceMinutes) {
        this.jdbc = jdbc;
        this.matches = matches;
        this.data = data;
        this.notifier = notifier;
        this.locks = locks;
        this.clock = clock;
        this.enabled = jobs.favoriteNotifications() && sender.isEnabled();
        this.lead = Duration.ofMinutes(Math.max(1, lineupLeadMinutes));
        this.grace = Duration.ofMinutes(Math.max(1, kickoffGraceMinutes));
    }

    @Override
    public String name() {
        return "favorite-notifications";
    }

    @Override
    public boolean enabled() {
        return enabled;
    }

    @Override
    public Duration startDelay() {
        return Duration.ofMinutes(1);
    }

    @Override
    public Duration interval() {
        return Duration.ofMinutes(1);
    }

    @Override
    public void runOnce() {
        DistributedLock.Lease lease = locks.acquire(V1Keys.FAVORITE_NOTIFY_RUNNING, RUNNING_TTL, true);
        if (!lease.acquired()) {
            return;
        }

        try {
            int sent = scan(OffsetDateTime.now(clock));
            if (sent > 0) {
                LOG.info("Favorite match notifications: " + sent + " sent.");
            }
        } finally {
            locks.release(V1Keys.FAVORITE_NOTIFY_RUNNING, lease);
        }
    }

    private int scan(OffsetDateTime now) {
        jdbc.sql("DELETE FROM matchforecast.match_favorites WHERE kickoff < :before").param("before", now.minusDays(RETENTION_DAYS)).update();

        int sent = 0;
        for (Map.Entry<Integer, List<Favorite>> entry : waiting(now).entrySet()) {
            try {
                MatchSummary match = matches.getMatch(entry.getKey()).orElse(null);
                if (match == null) {
                    continue;
                }

                for (Outgoing outgoing : process(match, entry.getValue(), now)) {
                    sent += notifier.notify(outgoing.userIds(), outgoing.message());
                }
            } catch (RuntimeException ex) {
                LOG.warn("Favorite notifications for fixture " + entry.getKey() + " failed.", ex);
            }
        }

        return sent;
    }

    private Map<Integer, List<Favorite>> waiting(OffsetDateTime now) {
        Map<Integer, List<Favorite>> byFixture = new LinkedHashMap<>();
        jdbc.sql("""
                SELECT f.fixture_id, f.user_id, f.kickoff, f.lineups_notified_at IS NULL AS lineups_waiting, f.kickoff_notified_at IS NULL AS kickoff_waiting,
                       u.lineup_notifications_off, u.kickoff_notifications_off
                FROM matchforecast.match_favorites f JOIN matchforecast.users u ON u.id = f.user_id
                WHERE f.kickoff >= :from AND f.kickoff <= :to AND (f.lineups_notified_at IS NULL OR f.kickoff_notified_at IS NULL)
                """)
            .param("from", now.minus(grace)).param("to", now.plus(lead))
            .query((rs, row) -> byFixture.computeIfAbsent(rs.getInt("fixture_id"), id -> new ArrayList<>()).add(new Favorite(rs.getInt("user_id"),
                rs.getObject("kickoff", OffsetDateTime.class), rs.getBoolean("lineups_waiting"), rs.getBoolean("kickoff_waiting"),
                rs.getBoolean("lineup_notifications_off"), rs.getBoolean("kickoff_notifications_off"))))
            .list();

        return byFixture;
    }

    // Satırlar burada işaretlenir; dönen bildirimler işaretlemeden sonra gönderilir.
    private List<Outgoing> process(MatchSummary match, List<Favorite> favorites, OffsetDateTime now) {
        if (favorites.stream().anyMatch(favorite -> !favorite.kickoff().isEqual(match.kickoff()))) {
            // Saat değişti: sonraki taramalar yeni saate göre.
            jdbc.sql("UPDATE matchforecast.match_favorites SET kickoff = :kickoff WHERE fixture_id = :fixtureId AND kickoff <> :kickoff")
                .param("kickoff", match.kickoff()).param("fixtureId", match.id()).update();
        }

        List<Outgoing> outgoing = new ArrayList<>();
        boolean live = MatchStatus.isLive(match.status());
        boolean over = MatchStatus.isFinished(match.status());
        if (favorites.stream().anyMatch(Favorite::lineupsWaiting)) {
            if (live || over) {
                mark(match.id(), "lineups_notified_at", now);
            } else if (Duration.between(now, match.kickoff()).compareTo(lead) <= 0 && lineupsReady(match.id())) {
                Collection<Integer> marked = mark(match.id(), "lineups_notified_at", now);
                outgoing.add(new Outgoing(favorites.stream().filter(f -> f.lineupsWaiting() && !f.lineupsMuted() && marked.contains(f.userId()))
                    .map(Favorite::userId).toList(), language -> lineupsMessage(match, language)));
            }
        }

        if ((live || over) && favorites.stream().anyMatch(Favorite::kickoffWaiting)) {
            Collection<Integer> marked = mark(match.id(), "kickoff_notified_at", now);
            if (live && Duration.between(match.kickoff(), now).compareTo(grace) <= 0) {
                outgoing.add(new Outgoing(favorites.stream().filter(f -> f.kickoffWaiting() && !f.kickoffMuted() && marked.contains(f.userId()))
                    .map(Favorite::userId).toList(), language -> kickoffMessage(match, language)));
            }
        }

        return outgoing;
    }

    /**
     * @param fixtureId Maç
     * @param column lineups_notified_at ya da kickoff_notified_at (sabit değerler)
     * @param now Şimdi
     * @return Bu çağrının işaretlediği kullanıcılar
     */
    private Collection<Integer> mark(int fixtureId, String column, OffsetDateTime now) {
        return jdbc.sql("UPDATE matchforecast.match_favorites SET " + column + " = :now WHERE fixture_id = :fixtureId AND " + column
                + " IS NULL RETURNING user_id")
            .param("now", now).param("fixtureId", fixtureId).query(Integer.class).list();
    }

    private boolean lineupsReady(int fixtureId) {
        try {
            return data.lineups(fixtureId).size() >= 2;
        } catch (RuntimeException ex) {
            LOG.warn("Favorite notifications: lineups of fixture " + fixtureId + " could not be loaded: " + ex.getMessage());

            return false;
        }
    }

    /**
     * Tahmini değişen maçı favorileyen ve kadro bildirimini kapatmamış kullanıcılara bildirim gönderir (maç öncesi yenileme).
     *
     * @param fixtureId Maç
     * @param message Dile göre bildirim
     * @return Gönderilen bildirim sayısı
     */
    public int notifyForecastChanged(int fixtureId, Function<String, PushMessage> message) {
        List<Integer> userIds = jdbc.sql("""
                SELECT f.user_id FROM matchforecast.match_favorites f JOIN matchforecast.users u ON u.id = f.user_id
                WHERE f.fixture_id = :fixtureId AND NOT u.lineup_notifications_off
                """)
            .param("fixtureId", fixtureId).query(Integer.class).list();

        return notifier.notify(userIds, message);
    }

    /**
     * @param match Maç
     * @param language Kullanıcının dili
     * @return Kadro bildirimi
     */
    static PushMessage lineupsMessage(MatchSummary match, String language) {
        String time = HOUR_MINUTE.format(match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL));
        String teams = match.homeTeam() + " – " + match.awayTeam();
        String tag = "match-" + match.id() + "-lineups";

        return english(language)
            ? new PushMessage("Lineups announced", teams + ": starting XIs are out. Kick-off " + time + ".", url(match), tag)
            : new PushMessage("Kadrolar açıklandı", teams + ": ilk 11'ler belli oldu. Başlama " + time + ".", url(match), tag);
    }

    /**
     * @param match Maç
     * @param language Kullanıcının dili
     * @return Başlama bildirimi
     */
    static PushMessage kickoffMessage(MatchSummary match, String language) {
        String teams = match.homeTeam() + " – " + match.awayTeam();
        String tag = "match-" + match.id() + "-kickoff";

        return english(language)
            ? new PushMessage("Kick-off", teams + " has started.", url(match), tag)
            : new PushMessage("Maç başladı", teams + " maçı başladı.", url(match), tag);
    }

    private static boolean english(String language) {
        return language != null && language.toLowerCase(Locale.ROOT).startsWith("en");
    }

    private static String url(MatchSummary match) {
        return "/match/" + match.id();
    }
}
