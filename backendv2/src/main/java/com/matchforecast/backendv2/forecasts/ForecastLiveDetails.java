package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.function.Supplier;
import java.util.function.UnaryOperator;

import com.matchforecast.backendv2.forecasts.absences.ScoreNews;
import com.matchforecast.backendv2.forecasts.engine.KeyPlayers;
import com.matchforecast.backendv2.forecasts.engine.LineupRatings;
import com.matchforecast.backendv2.forecasts.engine.OfficialSquad;
import com.matchforecast.backendv2.forecasts.engine.TeamForms;
import com.matchforecast.backendv2.jobs.PreMatchRefreshTask;
import com.matchforecast.backendv2.matches.BroadcastPages;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchOverrideStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.LineupPages;
import com.matchforecast.backendv2.referees.RefereePages;
import com.matchforecast.backendv2.referees.RefereePhotos;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Component;

/**
 * Tahmine okunurken eklenen güncel bilgiler (önbelleğe ve veritabanına yazılmaz); v1'deki WithLiveDetailsAsync ve WithRefereePhotoAsync.
 * - Başlamış ama kayıtta bitmemiş maçın güncel skoru ve durumu.
 * - Tahminden sonra açıklanan resmi 11 (lineupsAfterForecast = true) ve kayıtta eksik kalmış yedekler.
 * - Maç öncesi yenilemenin planlanan zamanı (v2'nin işi açıksa).
 * - Resmi kadroyla uzlaştırılmış eksikler, güncel form, öne çıkan oyuncular ve rotasyon.
 * - Yayıncı: panelden elle girilen kanal araştırmanınkinin yerine geçer; ad tek biçimde yazılır.
 * - Yapay zeka skorları: tahminden sonra yayımlanan haberlerdekiler (ScoreNews).
 * - Hakem, VAR ve AVAR: Türkiye lig ve kupa maçlarında TFF'nin ataması (RefereePages); hakem fotoğrafı.
 * Alınamayan bilgi atlanır, kayıttaki değer kalır (fail-open).
 */
@Component
public class ForecastLiveDetails {

    private static final Log LOG = LogFactory.getLog(ForecastLiveDetails.class);

    private final MatchProvider matches;
    private final MatchDataProvider data;
    private final SquadValues squadValues;
    private final MatchOverrideStore overrides;
    private final BroadcastPages broadcastPages;
    private final RefereePages refereePages;
    private final LineupPages lineupPages;
    private final RefereePhotos photos;
    private final ScoreNews scoreNews;
    private final PreMatchRefreshTask preMatchRefresh;
    private final Clock clock;
    private final int preMatchMinutes;

    /**
     * @param matches Maç sağlayıcı
     * @param data Form, puan durumu, ilk 11 ve oyuncular
     * @param squadValues Kadro değerleri
     * @param overrides Elle girilen maç bilgileri
     * @param broadcastPages Yayıncıların kendi sayfalarındaki kanallar
     * @param refereePages TFF'nin hakem atamaları
     * @param lineupPages API-Football vermediyse TFF'nin resmi 11'leri
     * @param photos Hakem fotoğrafları
     * @param scoreNews Haber sitelerindeki yapay zeka skorları
     * @param preMatchRefresh Maç öncesi yenileme işi (açık mı)
     * @param clock Saat
     * @param preMatchMinutes Resmi 11 ve yenileme maça bu kadar dakika kala
     */
    public ForecastLiveDetails(MatchProvider matches, MatchDataProvider data, SquadValues squadValues, MatchOverrideStore overrides,
                               BroadcastPages broadcastPages, RefereePages refereePages, LineupPages lineupPages, RefereePhotos photos,
                               ScoreNews scoreNews, PreMatchRefreshTask preMatchRefresh, Clock clock,
                               @Value("${matchforecast.forecast.pre-match-minutes:45}") int preMatchMinutes) {
        this.matches = matches;
        this.data = data;
        this.squadValues = squadValues;
        this.overrides = overrides;
        this.broadcastPages = broadcastPages;
        this.refereePages = refereePages;
        this.lineupPages = lineupPages;
        this.photos = photos;
        this.scoreNews = scoreNews;
        this.preMatchRefresh = preMatchRefresh;
        this.clock = clock;
        this.preMatchMinutes = Math.max(1, preMatchMinutes);
    }

    /**
     * @param forecast Tahmin
     * @return Güncel bilgileri eklenmiş tahmin
     */
    public ForecastResult apply(ForecastResult forecast) {
        MatchSummary match = forecast.match();
        if (match == null || match.kickoff() == null) {
            return forecast;
        }

        ForecastResult result = forecast;
        OffsetDateTime now = OffsetDateTime.now(clock);
        if (now.isAfter(match.kickoff()) && !MatchStatus.isFinished(match.status())) {
            int id = match.id();
            MatchSummary current = failOpen(() -> matches.getMatch(id).orElse(null), "current status", id);
            if (current != null) {
                match = current;
                result = result.withMatch(current);
            }
        }

        result = withRefreshTime(withLineups(result, match, now), match, now);
        // Skor haberleri çoğunlukla gece analizinden sonra yayımlanır; okunurken eklenir.
        if (result.insights() != null) {
            result = result.withInsights(result.insights().withAiScores(ScoreNews.merge(result.insights().aiScores(), scoreNews.find(match))));
        }

        if (result.absences() == null) {
            return withRatings(result, match);
        }

        result = withForm(result, match);

        // Hakem tahminden sonra atandıysa ya da değiştiyse TFF'nin sayfasındaki geçerlidir.
        AbsenceReport report = RefereePages.withOfficials(withBroadcast(result.absences(), match.id()), refereePages.find(match));

        return withRatings(result.withAbsences(withRefereePhoto(report)), match);
    }

    // Oyuncuların sezon ortalama puanı resmi ve muhtemel kadroya eklenir; istatistik önbelleklidir, form satırıyla aynı kayıttan okunur.
    private ForecastResult withRatings(ForecastResult forecast, MatchSummary match) {
        List<TeamLineup> probable = forecast.absences() == null ? List.of() : orEmpty(forecast.absences().lineups());
        if (orEmpty(forecast.lineups()).isEmpty() && probable.isEmpty()) {
            return forecast;
        }

        List<PlayerSeasonStats> home = playerStats(match, match.homeTeamId());
        List<PlayerSeasonStats> away = playerStats(match, match.awayTeamId());
        UnaryOperator<List<TeamLineup>> rated =
            lineups -> LineupRatings.apply(LineupRatings.apply(lineups, match.homeTeam(), home), match.awayTeam(), away);
        ForecastResult result = forecast.withLineups(rated.apply(forecast.lineups()), forecast.lineupsAfterForecast());

        return probable.isEmpty() ? result : result.withAbsences(result.absences().withLineups(rated.apply(probable)));
    }

    private List<PlayerSeasonStats> playerStats(MatchSummary match, Integer teamId) {
        return teamId == null || match.season() == null ? List.of()
            : orEmpty(failOpen(() -> data.playerSeasonStats(teamId, match.season()), "player stats", match.id()));
    }

    // Kayıtta resmi 11 yoksa ya da başlamış maçta yedekleri eksikse güncel resmi kadro alınır.
    private ForecastResult withLineups(ForecastResult forecast, MatchSummary match, OffsetDateTime now) {
        List<TeamLineup> stored = orEmpty(forecast.lineups());
        boolean started = MatchStatus.isLive(match.status()) || MatchStatus.isFinished(match.status());
        boolean benchMissing = stored.stream().anyMatch(l -> TeamLineup.OFFICIAL.equals(l.kind()) && l.substitutes() == null);
        if (!stored.isEmpty() && !(started && benchMissing)) {
            return forecast;
        }

        List<TeamLineup> official = officialLineups(match, now);

        return official.isEmpty() ? forecast : forecast.withLineups(official, stored.isEmpty());
    }

    // Bitmiş maçta her zaman (uzun önbellekten); bitmemişte maça preMatchMinutes kala başlar, başlama saatinden 3 saat sonra sorulmaz.
    private List<TeamLineup> officialLineups(MatchSummary match, OffsetDateTime now) {
        boolean finished = MatchStatus.isFinished(match.status());
        Duration untilKickoff = Duration.between(now, match.kickoff());
        if (!finished && (untilKickoff.compareTo(Duration.ofMinutes(preMatchMinutes)) > 0 || untilKickoff.compareTo(Duration.ofHours(-3)) < 0)) {
            return List.of();
        }

        List<TeamLineup> official = failOpen(() -> finished ? data.finishedLineups(match.id()) : data.lineups(match.id()), "lineups", match.id());

        return lineupPages.complete(match, official == null ? List.of() : official);
    }

    private ForecastResult withRefreshTime(ForecastResult forecast, MatchSummary match, OffsetDateTime now) {
        OffsetDateTime refreshAt = match.kickoff().minusMinutes(preMatchMinutes);
        if (!preMatchRefresh.enabled() || !now.isBefore(refreshAt) || MatchStatus.isFinished(match.status()) || MatchStatus.isLive(match.status())) {
            return forecast;
        }

        return forecast.generatedAt() != null && forecast.generatedAt().isBefore(refreshAt)
            ? forecast.withPreMatchRefreshAt(refreshAt.atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime())
            : forecast;
    }

    private ForecastResult withForm(ForecastResult forecast, MatchSummary match) {
        List<TeamLineup> lineups = orEmpty(forecast.lineups());
        AbsenceReport report = OfficialSquad.reconcile(forecast.absences(), lineups);
        ForecastResult reconciled = forecast.withAbsences(report);
        if (match.homeTeamId() == null || match.awayTeamId() == null) {
            return squadValues.apply(reconciled, match.homeTeam(), match.awayTeam());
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
            List<PlayerSeasonStats> stats = playerStats(match, teamId);
            TeamForm withPlayers = stats.isEmpty() ? form : form.withKeyPlayers(KeyPlayers.of(stats));
            List<String> rested = KeyPlayers.rested(withPlayers, lineups.stream().filter(l -> row.team().equals(l.team())).findFirst().orElse(null),
                TeamLineup.OFFICIAL, report.players() == null ? List.of() : report.players().stream().filter(p -> row.team().equals(p.team())).toList());
            forms.add(rested == null ? withPlayers : withPlayers.withRestedRegulars(rested));
        }

        return forms.isEmpty() ? reconciled : reconciled.withAbsences(report.withForm(forms));
    }

    private AbsenceReport withBroadcast(AbsenceReport report, int fixtureId) {
        String manual = overrides.broadcasts().get(fixtureId);
        // Elle girilen yoksa yayıncının kendi sayfası (Türkiye Kupası, beIN SPORTS ligleri) araştırmadan önce gelir.
        if (manual == null) {
            manual = broadcastPages.broadcasts().get(fixtureId);
        }

        return report.withBroadcast(manual != null ? Broadcasters.name(manual) : report.broadcast() == null ? null : Broadcasters.precise(report.broadcast()));
    }

    private AbsenceReport withRefereePhoto(AbsenceReport report) {
        RefereeInfo referee = report.referee();
        if (referee == null || referee.photo() != null || referee.name() == null) {
            return report;
        }

        RefereePhotos.Photo photo = photos.find(referee.name());

        return photo == null ? report : report.withReferee(referee.withPhoto(photo.url(), photo.sourcePage()));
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
