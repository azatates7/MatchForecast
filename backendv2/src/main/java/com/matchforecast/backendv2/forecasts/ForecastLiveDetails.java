package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.function.Supplier;

import com.matchforecast.backendv2.forecasts.engine.KeyPlayers;
import com.matchforecast.backendv2.forecasts.engine.OfficialSquad;
import com.matchforecast.backendv2.forecasts.engine.TeamForms;
import com.matchforecast.backendv2.jobs.PreMatchRefreshTask;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.RefereePhotos;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Tahmine okunurken eklenen güncel bilgiler (önbelleğe ve veritabanına yazılmaz); v1'deki WithLiveDetailsAsync ve WithRefereePhotoAsync.
 * - Başlamış ama kayıtta bitmemiş maçın güncel skoru ve durumu.
 * - Tahminden sonra açıklanan resmi 11 (lineupsAfterForecast = true) ve kayıtta eksik kalmış yedekler.
 * - Maç öncesi yenilemenin planlanan zamanı (v2'nin işi açıksa).
 * - Resmi kadroyla uzlaştırılmış eksikler, güncel form, öne çıkan oyuncular ve rotasyon.
 * - Yayıncı: panelden elle girilen kanal araştırmanınkinin yerine geçer; ad tek biçimde yazılır.
 * - Hakem fotoğrafı.
 * Alınamayan bilgi atlanır, kayıttaki değer kalır (fail-open).
 */
@Component
public class ForecastLiveDetails {

    private static final Log LOG = LogFactory.getLog(ForecastLiveDetails.class);

    private final MatchProvider matches;
    private final MatchDataProvider data;
    private final SquadValues squadValues;
    private final MatchOverrideStore overrides;
    private final RefereePhotos photos;
    private final PreMatchRefreshTask preMatchRefresh;
    private final JsonMapper json;
    private final Clock clock;
    private final int preMatchMinutes;

    /**
     * @param matches Maç sağlayıcı
     * @param data Form, puan durumu, ilk 11 ve oyuncular
     * @param squadValues Kadro değerleri
     * @param overrides Elle girilen maç bilgileri
     * @param photos Hakem fotoğrafları
     * @param preMatchRefresh Maç öncesi yenileme işi (açık mı)
     * @param json JSON eşleyici
     * @param clock Saat
     * @param preMatchMinutes Resmi 11 ve yenileme maça bu kadar dakika kala
     */
    public ForecastLiveDetails(MatchProvider matches, MatchDataProvider data, SquadValues squadValues, MatchOverrideStore overrides,
                               RefereePhotos photos, PreMatchRefreshTask preMatchRefresh, JsonMapper json, Clock clock,
                               @Value("${matchforecast.forecast.pre-match-minutes:45}") int preMatchMinutes) {
        this.matches = matches;
        this.data = data;
        this.squadValues = squadValues;
        this.overrides = overrides;
        this.photos = photos;
        this.preMatchRefresh = preMatchRefresh;
        this.json = json;
        this.clock = clock;
        this.preMatchMinutes = Math.max(1, preMatchMinutes);
    }

    /**
     * @param forecast Tahmin JSON'u (Map); yerinde değiştirilir
     */
    public void apply(Map<String, Object> forecast) {
        MatchSummary match = read(forecast.get("match"), MatchSummary.class, "match");
        if (match == null) {
            return;
        }

        OffsetDateTime now = OffsetDateTime.now(clock);
        if (now.isAfter(match.kickoff()) && !MatchStatus.isFinished(match.status())) {
            int id = match.id();
            MatchSummary current = failOpen(() -> matches.getMatch(id).orElse(null), "current status", id);
            if (current != null) {
                match = current;
                forecast.put("match", json.convertValue(current, Map.class));
            }
        }

        List<TeamLineup> lineups = lineups(forecast, match, now);
        preMatchRefreshAt(forecast, match, now);
        if (forecast.get("absences") instanceof Map<?, ?> map) {
            @SuppressWarnings("unchecked")
            Map<String, Object> absences = (Map<String, Object>) map;
            absences(forecast, absences, match, lineups);
            broadcast(absences, match.id());
            refereePhoto(absences);
        }
    }

    // Kayıtta resmi 11 yoksa ya da başlamış maçta yedekleri eksikse güncel resmi kadro alınır.
    private List<TeamLineup> lineups(Map<String, Object> forecast, MatchSummary match, OffsetDateTime now) {
        List<TeamLineup> stored = new ArrayList<>();
        if (forecast.get("lineups") instanceof List<?> list) {
            for (Object item : list) {
                TeamLineup lineup = read(item, TeamLineup.class, "lineups");
                if (lineup != null) {
                    stored.add(lineup);
                }
            }
        }

        boolean started = MatchStatus.isLive(match.status()) || MatchStatus.isFinished(match.status());
        boolean benchMissing = stored.stream().anyMatch(l -> TeamLineup.OFFICIAL.equals(l.kind()) && l.substitutes() == null);
        if (!stored.isEmpty() && !(started && benchMissing)) {
            return stored;
        }

        List<TeamLineup> official = officialLineups(match, now);
        if (official.isEmpty()) {
            return stored;
        }

        forecast.put("lineups", json.convertValue(official, List.class));
        forecast.put("lineupsAfterForecast", stored.isEmpty());

        return official;
    }

    // Bitmiş maçta her zaman (uzun önbellekten); bitmemişte maça preMatchMinutes kala başlar, başlama saatinden 3 saat sonra sorulmaz.
    private List<TeamLineup> officialLineups(MatchSummary match, OffsetDateTime now) {
        boolean finished = MatchStatus.isFinished(match.status());
        Duration untilKickoff = Duration.between(now, match.kickoff());
        if (!finished && (untilKickoff.compareTo(Duration.ofMinutes(preMatchMinutes)) > 0 || untilKickoff.compareTo(Duration.ofHours(-3)) < 0)) {
            return List.of();
        }

        List<TeamLineup> official = failOpen(() -> finished ? data.finishedLineups(match.id()) : data.lineups(match.id()), "lineups", match.id());

        return official == null ? List.of() : official;
    }

    private void preMatchRefreshAt(Map<String, Object> forecast, MatchSummary match, OffsetDateTime now) {
        OffsetDateTime refreshAt = match.kickoff().minusMinutes(preMatchMinutes);
        if (!preMatchRefresh.enabled() || !now.isBefore(refreshAt) || MatchStatus.isFinished(match.status()) || MatchStatus.isLive(match.status())) {
            return;
        }

        OffsetDateTime generatedAt = read(forecast.get("generatedAt"), OffsetDateTime.class, "generatedAt");
        if (generatedAt != null && generatedAt.isBefore(refreshAt)) {
            forecast.put("preMatchRefreshAt", refreshAt.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime().toString());
        }
    }

    private void absences(Map<String, Object> forecast, Map<String, Object> absences, MatchSummary match, List<TeamLineup> lineups) {
        AbsenceReport stored = read(absences, AbsenceReport.class, "absences");
        if (stored == null) {
            return;
        }

        AbsenceReport report = OfficialSquad.reconcile(stored, lineups);
        if (report != stored) {
            absences.put("players", json.convertValue(report.players(), List.class));
        }

        if (match.homeTeamId() == null || match.awayTeamId() == null) {
            squadValues.apply(forecast, match.homeTeam(), match.awayTeam());

            return;
        }

        int id = match.id();
        List<TeamRecentMatch> homeRecent = orEmpty(failOpen(() -> data.recentMatches(match.homeTeamId()), "home recent", id));
        List<TeamRecentMatch> awayRecent = orEmpty(failOpen(() -> data.recentMatches(match.awayTeamId()), "away recent", id));
        List<TeamNextMatch> homeNext = orEmpty(failOpen(() -> data.nextMatches(match.homeTeamId()), "home next", id));
        List<TeamNextMatch> awayNext = orEmpty(failOpen(() -> data.nextMatches(match.awayTeamId()), "away next", id));
        LeagueStandings standings = failOpen(() -> data.standings(match), "standings", id);
        List<TeamForm> rows = TeamForms.build(match, homeRecent, awayRecent, standings, homeNext, awayNext,
            squadValues.find(match.homeTeam()), squadValues.find(match.awayTeam()), report.form());

        List<TeamForm> forms = new ArrayList<>();
        for (TeamForm row : rows) {
            TeamForm before = report.form() == null ? null
                : report.form().stream().filter(f -> row.team().equals(f.team())).findFirst().orElse(null);
            TeamForm form = row.withFallback(before);
            Integer teamId = row.team().equals(match.homeTeam()) ? match.homeTeamId() : match.awayTeamId();
            List<PlayerSeasonStats> stats = match.season() == null ? null
                : failOpen(() -> data.playerSeasonStats(teamId, match.season()), "player stats", id);
            TeamForm withPlayers = stats == null || stats.isEmpty() ? form : form.withKeyPlayers(KeyPlayers.of(stats));
            List<String> rested = KeyPlayers.rested(withPlayers, lineups.stream().filter(l -> row.team().equals(l.team())).findFirst().orElse(null),
                report.players() == null ? List.of() : report.players().stream().filter(p -> row.team().equals(p.team())).toList());
            forms.add(rested == null ? withPlayers : withPlayers.withRestedRegulars(rested));
        }

        if (!forms.isEmpty()) {
            absences.put("form", json.convertValue(forms, List.class));
        }
    }

    private void broadcast(Map<String, Object> absences, int fixtureId) {
        String manual = overrides.broadcasts().get(fixtureId);
        absences.put("broadcast", manual != null ? Broadcasters.name(manual)
            : absences.get("broadcast") instanceof String found ? Broadcasters.precise(found) : null);
    }

    @SuppressWarnings("unchecked")
    private void refereePhoto(Map<String, Object> absences) {
        if (!(absences.get("referee") instanceof Map<?, ?> referee) || referee.get("photo") != null || !(referee.get("name") instanceof String name)) {
            return;
        }

        RefereePhotos.Photo photo = photos.find(name);
        if (photo != null) {
            ((Map<String, Object>) referee).put("photo", photo.url());
            ((Map<String, Object>) referee).put("photoSource", photo.sourcePage());
        }
    }

    private <T> T read(Object value, Class<T> type, String what) {
        if (value == null) {
            return null;
        }

        try {
            return json.convertValue(value, type);
        } catch (RuntimeException ex) {
            LOG.warn("Stored forecast field " + what + " could not be read: " + ex.getMessage());

            return null;
        }
    }

    private static <T> List<T> orEmpty(List<T> list) {
        return list == null ? List.of() : list;
    }

    private static <T> T failOpen(Supplier<T> load, String what, int fixtureId) {
        try {
            return load.get();
        } catch (RuntimeException ex) {
            LOG.warn("Live detail (" + what + ") for fixture " + fixtureId + " could not be loaded: " + ex.getMessage());

            return null;
        }
    }
}
