package com.matchforecast.backendv2.messaging;

import java.time.OffsetDateTime;

import com.matchforecast.backendv2.models.common.message.ForecastMatchInfo;
import com.matchforecast.backendv2.models.common.message.ForecastPayload;
import com.matchforecast.backendv2.models.common.message.ForecastRequestInfo;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Service;
import org.springframework.transaction.annotation.Transactional;

/**
 * Tahminleri v1'in tablolarına yazar; v1'deki ForecastStore.SaveAsync / SaveViewAsync ile aynı kural.
 * - Forecasts: maç başına tek satır (fixture_id tekil); varsa güncellenir ve updated_at yazılır.
 * - Forecast_requests: üretim / görüntüleme başına bir satır; unique_id tekil olduğu için aynı mesaj tekrar gelirse ikinci satır eklenmez (idempotent).
 * - Maç başladıktan sonra üretilen tahmin, kayıtlı maç öncesi tahminin üzerine yazılmaz (ekran onu önbellekten gösterir): maç öncesi tahmin varsa isabet hesabı onu sayar.
 *   Bu durumda yalnızca ikinci yarı analizi (varsa ve kayıtta yoksa) kayda eklenir. V1'de aynı kural: ForecastStore.cs.
 * - Maç sonucu zaten biliniyorsa skor ("4-1") veya skorsuz durum kodu ("PST") işlem satırına hemen yazılır.
 */
@Service
public class ForecastPersistence {

    private static final String UPSERT_FORECAST = """
        insert into matchforecast.forecasts as saved
            (fixture_id, kickoff, country, league, home_team, away_team, ai_provider, ai_model, result_json, generated_at, created_at)
        values
            (:fixtureId, :kickoff, :country, :league, :homeTeam, :awayTeam, :aiProvider, :aiModel, cast(:resultJson as jsonb), :generatedAt, now())
        on conflict (fixture_id) do update set
            kickoff = excluded.kickoff,
            country = excluded.country,
            league = excluded.league,
            home_team = excluded.home_team,
            away_team = excluded.away_team,
            ai_provider = excluded.ai_provider,
            ai_model = excluded.ai_model,
            result_json = excluded.result_json,
            generated_at = excluded.generated_at,
            updated_at = now()
        where not (saved.generated_at <= saved.kickoff and excluded.generated_at > excluded.kickoff)
        """;

    private static final String ADD_SECOND_HALF = """
        update matchforecast.forecasts
        set result_json = jsonb_set(result_json, '{secondHalf}', cast(:resultJson as jsonb) -> 'secondHalf'), updated_at = now()
        where fixture_id = :fixtureId
          and jsonb_typeof(cast(:resultJson as jsonb) -> 'secondHalf') = 'object'
          and coalesce(jsonb_typeof(result_json -> 'secondHalf'), 'null') = 'null'
        """;

    private static final String INSERT_REQUEST = """
        insert into matchforecast.forecast_requests
            (unique_id, kind, requested_at, initiated_by, fixture_id, match_start_date, match_result_score)
        values
            (:uniqueId, :kind, :requestedAt, :initiatedBy, :fixtureId, :matchStart,
             (select case when mr.home_goals is not null and mr.away_goals is not null
                          then mr.home_goals::text || '-' || mr.away_goals::text
                          else mr.status end
              from matchforecast.match_results mr where mr.fixture_id = :fixtureId))
        on conflict (unique_id) do nothing
        """;

    private final JdbcClient jdbc;

    /**
     * @param jdbc Spring'in JDBC istemcisi
     */
    public ForecastPersistence(JdbcClient jdbc) {
        this.jdbc = jdbc;
    }

    /**
     * Tahmini ve (varsa) işlem satırını tek transaction'da yazar.
     *
     * @param payload Gövdeden okunan alanlar
     * @param resultJson Gövdenin tamamı (forecasts.result_json)
     * @param aiProvider AI sağlayıcı
     * @param aiModel AI modeli
     * @param request İşlem bilgisi; yoksa null
     */
    @Transactional
    public void saveForecast(ForecastPayload payload, String resultJson, String aiProvider, String aiModel, ForecastRequestInfo request) {
        ForecastMatchInfo match = payload.match();
        int saved = jdbc.sql(UPSERT_FORECAST)
            .param("fixtureId", match.id())
            .param("kickoff", match.kickoff())
            .param("country", match.country())
            .param("league", match.league())
            .param("homeTeam", match.homeTeam())
            .param("awayTeam", match.awayTeam())
            .param("aiProvider", aiProvider)
            .param("aiModel", aiModel)
            .param("resultJson", resultJson)
            .param("generatedAt", payload.generatedAt())
            .update();
        if (saved == 0) {
            jdbc.sql(ADD_SECOND_HALF).param("fixtureId", match.id()).param("resultJson", resultJson).update();
        }

        if (request != null) {
            insertRequest(request, match.id(), match.kickoff(), request.kind());
        }
    }

    /**
     * Görüntüleme satırını yazar (tahmine dokunmaz).
     *
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı
     * @param request İşlem bilgisi
     */
    @Transactional
    public void saveView(int fixtureId, OffsetDateTime kickoff, ForecastRequestInfo request) {
        insertRequest(request, fixtureId, kickoff, "View");
    }

    /**
     * İşlem satırını ekler; unique_id zaten varsa hiçbir şey yapmaz.
     *
     * @param request İşlem bilgisi
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı
     * @param kind Generated / View / SecondHalf
     */
    private void insertRequest(ForecastRequestInfo request, int fixtureId, OffsetDateTime kickoff, String kind) {
        jdbc.sql(INSERT_REQUEST)
            .param("uniqueId", request.uniqueId())
            .param("kind", kind)
            .param("requestedAt", request.requestedAt())
            .param("initiatedBy", request.initiatedBy())
            .param("fixtureId", fixtureId)
            .param("matchStart", kickoff)
            .update();
    }
}