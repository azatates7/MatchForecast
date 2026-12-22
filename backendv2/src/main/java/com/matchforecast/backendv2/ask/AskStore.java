package com.matchforecast.backendv2.ask;

import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.TeamNames;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Repository;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Sohbetin kayıtlı tahmin sorguları (yalnızca okuma); v1'deki AskService'in veritabanı sorguları.
 */
@Repository
public class AskStore {

    private static final Log LOG = LogFactory.getLog(AskStore.class);
    private static final int HISTORY_SCAN = 3000;

    private final JdbcClient jdbc;
    private final JsonMapper json;

    /**
     * @param jdbc JDBC istemcisi
     * @param json JSON eşleyici
     */
    public AskStore(JdbcClient jdbc, JsonMapper json) {
        this.jdbc = jdbc;
        this.json = json;
    }

    /**
     * Tahmini kayıtlı maç; takım adları düzeltilmiş.
     *
     * @param fixtureId Maç numarası
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman
     * @param kickoff Başlama anı (İstanbul)
     */
    public record SavedMatch(int fixtureId, String homeTeam, String awayTeam, OffsetDateTime kickoff) {
    }

    /**
     * Takımın geçmiş maçı.
     *
     * @param fixtureId Maç numarası
     * @param forecast Kayıtlı tahmin
     * @param homeGoals Ev sahibi golü; sonuç yoksa null
     * @param awayGoals Deplasman golü; sonuç yoksa null
     */
    public record PastMatch(int fixtureId, AskForecast forecast, Integer homeGoals, Integer awayGoals) {
    }

    private record PastRow(int fixtureId, String resultJson, Integer homeGoals, Integer awayGoals) {
    }

    /**
     * Verilen aralıkta başlayan, tahmini kayıtlı maçlar; en yeni önce.
     *
     * @param from Başlangıç (dahil)
     * @param to Bitiş (hariç); null ise sınırsız
     * @param league Misafirin ligi; null ise bütün ligler
     * @return Maçlar
     */
    public List<SavedMatch> savedMatches(OffsetDateTime from, OffsetDateTime to, GuestLeague league) {
        String sql = "select fixture_id, home_team, away_team, kickoff from matchforecast.forecasts where kickoff >= :from"
            + (to == null ? "" : " and kickoff < :to")
            + (league == null ? "" : " and country = :country and league = :league")
            + " order by kickoff desc limit " + HISTORY_SCAN;
        JdbcClient.StatementSpec statement = jdbc.sql(sql).param("from", from);
        if (to != null) {
            statement = statement.param("to", to);
        }

        if (league != null) {
            statement = statement.param("country", league.country()).param("league", league.league());
        }

        return statement
            .query((rows, rowNum) -> new SavedMatch(rows.getInt("fixture_id"), TeamNames.fix(rows.getString("home_team")),
                TeamNames.fix(rows.getString("away_team")),
                rows.getObject("kickoff", OffsetDateTime.class).atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime()))
            .list();
    }

    /**
     * Takımların verilen andan önceki son maçları; en yeni önce. Okunamayan kayıt atlanır.
     *
     * @param teams Takım adları
     * @param exceptFixtureId Alınmayacak maç
     * @param before Bu andan önce başlayanlar
     * @param limit En fazla maç
     * @return Tahmin ve kesin sonuçlar
     */
    public List<PastMatch> pastMatches(List<String> teams, int exceptFixtureId, OffsetDateTime before, int limit) {
        if (teams.isEmpty()) {
            return List.of();
        }

        List<PastRow> rows = jdbc.sql("""
                select f.fixture_id, f.result_json::text as result_json, r.home_goals, r.away_goals
                from matchforecast.forecasts f
                left join matchforecast.match_results r on r.fixture_id = f.fixture_id
                where (f.home_team in (:names) or f.away_team in (:names)) and f.kickoff < :before and f.fixture_id <> :except
                order by f.kickoff desc
                limit :limit
                """)
            .param("names", teams.stream().flatMap(team -> TeamNames.variants(team).stream()).distinct().toList())
            .param("before", before)
            .param("except", exceptFixtureId)
            .param("limit", limit)
            .query((result, rowNum) -> new PastRow(result.getInt("fixture_id"), result.getString("result_json"),
                (Integer) result.getObject("home_goals"), (Integer) result.getObject("away_goals")))
            .list();

        List<PastMatch> past = new ArrayList<>();
        for (PastRow row : rows) {
            try {
                AskForecast forecast = json.readValue(TeamNames.fix(row.resultJson()), AskForecast.class);
                past.add(new PastMatch(row.fixtureId(), forecast, row.homeGoals(), row.awayGoals()));
            } catch (JacksonException ex) {
                LOG.warn("Saved forecast of fixture " + row.fixtureId() + " could not be read for the AI chat: " + ex.getMessage());
            }
        }

        return past;
    }

    /**
     * @param fixtureIds Maç numaraları
     * @return Tahmini kayıtlı olanlar
     */
    public Set<Integer> analyzedIds(List<Integer> fixtureIds) {
        if (fixtureIds.isEmpty()) {
            return Set.of();
        }

        return new HashSet<>(jdbc.sql("select fixture_id from matchforecast.forecasts where fixture_id in (:ids)")
            .param("ids", fixtureIds)
            .query(Integer.class)
            .list());
    }
}
