package com.matchforecast.backendv2.fixtures;

import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneOffset;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.stream.IntStream;

import com.matchforecast.backendv2.config.FixtureCalendarProperties;
import com.matchforecast.backendv2.jobs.JobRunStore;
import com.matchforecast.backendv2.jobs.PopularLeagues;
import com.matchforecast.backendv2.matches.ApiFootballClient;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.models.common.match.FixtureCalendar;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;

/**
 * Fikstür dosyasını API-Football'dan yeniler (AI kullanılmaz); v1'deki FixtureCalendarUpdater ile aynı kurallar.
 * - Gün başına bir istek (fixtures?date=): bütün ligler ve kupalar aynı cevapta gelir. Yalnızca PopularLeagues'teki ligler ve popüler takımların maçları saklanır.
 * - Bugün ve yarın alınmaz: o günler zaten güncel maç listesinden okunur, dosyadaki eski saat kullanılmaz.
 * - Alınamayan günün maçları önceki dosyadan korunur ve gün missingDays'e yazılır; güncelleme ertesi gün yeniden denenir. Hiç gün alınamazsa dosya değişmez.
 * - Dakikalık sınır (429) aşılırsa bir dakika beklenip bir kez daha denenir. Art arda iki gün alınamazsa (kota, plan, kesinti) durulur.
 */
@Service
public class FixtureCalendarUpdater {

    private static final Log LOG = LogFactory.getLog(FixtureCalendarUpdater.class);
    private static final int FIRST_DAY_OFFSET = 2;
    private static final int MAX_FAILURES_IN_A_ROW = 2;
    private static final Duration RATE_LIMIT_DELAY = Duration.ofSeconds(61);

    private final MatchProvider matches;
    private final ApiFootballClient client;
    private final FixtureCalendarStore store;
    private final JobRunStore runs;
    private final FixtureCalendarProperties properties;
    private final Clock clock;

    /**
     * @param matches Maç sağlayıcı
     * @param client API-Football istemcisi (kalan kota)
     * @param store Fikstür dosyası
     * @param runs Popüler takımlar
     * @param properties Fikstür ayarları
     * @param clock Saat
     */
    public FixtureCalendarUpdater(MatchProvider matches, ApiFootballClient client, FixtureCalendarStore store, JobRunStore runs,
                                  FixtureCalendarProperties properties, Clock clock) {
        this.matches = matches;
        this.client = client;
        this.store = store;
        this.runs = runs;
        this.properties = properties;
        this.clock = clock;
    }

    /**
     * Fikstürü yeniler ve dosyaya yazar.
     *
     * @return Yazılan fikstür; hiçbir gün alınamadıysa boş
     */
    public Optional<FixtureCalendar> update() {
        LocalDate today = LocalDate.now(clock.withZone(MatchProvider.ISTANBUL));
        List<LocalDate> days = IntStream.rangeClosed(FIRST_DAY_OFFSET, properties.daysAhead()).mapToObj(today::plusDays).toList();
        Set<Integer> teams = runs.popularTeams();
        // Aynı maç iki günde gelirse ilki kalır.
        Map<Integer, MatchSummary> found = new LinkedHashMap<>();
        Set<LocalDate> loaded = new HashSet<>();
        int failures = 0;

        for (LocalDate day : days) {
            Integer remaining = client.remainingQuota(LocalDate.now(clock.withZone(ZoneOffset.UTC)));
            if (remaining != null && remaining <= properties.minRemainingQuota()) {
                LOG.warn("Fixture calendar update stopped at " + day + ": " + remaining + " API-Football requests left today.");
                break;
            }

            if (!loaded.isEmpty() || failures > 0) {
                pause(Duration.ofMillis(properties.delayMs()));
            }

            List<MatchSummary> list = loadDay(day);
            if (list == null) {
                failures++;
                if (failures >= MAX_FAILURES_IN_A_ROW) {
                    break;
                }

                continue;
            }

            failures = 0;
            loaded.add(day);
            list.stream().filter(match -> isWanted(match, teams)).forEach(match -> found.putIfAbsent(match.id(), match));
        }

        if (loaded.isEmpty()) {
            LOG.error("Fixture calendar could not be updated: no day could be loaded.");

            return Optional.empty();
        }

        List<LocalDate> missing = days.stream().filter(day -> !loaded.contains(day)).toList();
        // Alınan bir güne taşınmış maç eski günüyle ikinci kez yazılmaz.
        store.read().ifPresent(old -> old.matches().stream()
            .filter(match -> missing.contains(match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate()))
            .forEach(match -> found.putIfAbsent(match.id(), match)));

        List<MatchSummary> sorted = new ArrayList<>(found.values());
        sorted.sort(Comparator.comparing((MatchSummary match) -> match.kickoff().toInstant()).thenComparing(MatchSummary::id));
        FixtureCalendar calendar = new FixtureCalendar(OffsetDateTime.now(clock.withZone(ZoneOffset.UTC)), days.get(0), days.get(days.size() - 1), missing, sorted);
        store.write(calendar);
        LOG.info("Fixture calendar updated: " + sorted.size() + " matches, " + loaded.size() + " of " + days.size() + " days loaded.");

        return Optional.of(calendar);
    }

    /**
     * İstekler arasındaki bekleme; testler beklemeden çalışsın diye ayrı.
     *
     * @param duration Süre
     */
    void pause(Duration duration) {
        try {
            Thread.sleep(duration.toMillis());
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();

            throw new IllegalStateException("Fixture calendar update was interrupted.", ex);
        }
    }

    private static boolean isWanted(MatchSummary match, Set<Integer> teams) {
        return !MatchStatus.isFinished(match.status())
            && (PopularLeagues.rank(match) != null
            || (match.homeTeamId() != null && teams.contains(match.homeTeamId()))
            || (match.awayTeamId() != null && teams.contains(match.awayTeamId())));
    }

    /**
     * @param day Gün
     * @return Günün maçları; alınamadıysa null
     */
    private List<MatchSummary> loadDay(LocalDate day) {
        try {
            try {
                return matches.dayFixtures(day);
            } catch (ApiFootballException ex) {
                if (ex.getStatus() != HttpStatus.TOO_MANY_REQUESTS) {
                    throw ex;
                }
            }

            pause(RATE_LIMIT_DELAY);

            return matches.dayFixtures(day);
        } catch (RuntimeException ex) {
            LOG.warn("Fixtures of " + day + " could not be loaded: " + ex.getMessage());

            return null;
        }
    }
}
