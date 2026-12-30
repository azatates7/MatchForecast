package com.matchforecast.backendv2.matches;

import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.time.ZoneOffset;
import java.time.format.DateTimeFormatter;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.accuracy.FixtureResults;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.config.ApiFootballProperties;
import com.matchforecast.backendv2.matches.ApiFootballModels.FixturesResponse;
import com.matchforecast.backendv2.referees.RefereeRecords;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.dao.DataAccessException;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;
import org.springframework.web.client.ResourceAccessException;
import org.springframework.web.client.RestClientException;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * API-Football HTTP istemcisi; v1'deki ApiFootballOddsProvider.GetAsync + ApiFootballQuotaHandler'ın karşılığı.
 * - Hatalar 200 ile "errors" alanında da dönebilir (hatalı anahtar, kota, plan kısıtı); bilinenler 4xx'e çevrilir.
 * - Her cevaptaki kota başlıkları (x-ratelimit-requests-limit / remaining) v1'in Redis anahtarına v1'in JSON biçimiyle yazılır; yönetim panelindeki kota bilgisi iki API'nin isteklerini birlikte gösterir.
 * - Kota azalınca / bitince yöneticiye günde bir e-posta (ApiFootballQuotaAlert) ve her istek api_football_requests'e kaydedilir (ApiFootballRequestLog); ikisi de v1 ile ortak.
 * - Gateway adresi ayarlıysa istek önce v1'e gider: veri, yönetim panelinde seçilen kaynaktan (API-Football ya da Bzzoiro) aynı biçimde gelir. V1'e ulaşılamazsa doğrudan API-Football'a gidilir.
 */
@Component
public class ApiFootballClient {

    static final String LIMIT_HEADER = "x-ratelimit-requests-limit";
    static final String REMAINING_HEADER = "x-ratelimit-requests-remaining";
    private static final DateTimeFormatter UPDATED_AT = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss.SSSXXX");
    private static final Log LOG = LogFactory.getLog(ApiFootballClient.class);

    // Bzzoiro seçiliyken v1 bir cevap için birkaç istek yapabilir.
    private static final Duration GATEWAY_TIMEOUT = Duration.ofSeconds(90);

    private final RestClient rest;
    private final RestClient gateway;
    private final JsonMapper json;
    private final StringRedisTemplate redis;
    private final ApiFootballProperties properties;
    private final String quotaKey;
    private final ApiFootballRequestLog requestLog;
    private final ApiFootballQuotaAlert quotaAlert;

    /**
     * @param properties API-Football ayarları
     * @param json JSON eşleyici
     * @param redis Spring'in string Redis istemcisi
     * @param redisInstanceName V1'in Redis öneki (kota anahtarı v1 ile ortak)
     * @param requestLog İstek kaydı
     * @param quotaAlert Kota uyarısı
     */
    public ApiFootballClient(ApiFootballProperties properties, JsonMapper json, StringRedisTemplate redis,
                             @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName, ApiFootballRequestLog requestLog,
                             ApiFootballQuotaAlert quotaAlert) {
        this.rest = client(properties.baseUrl(), properties.apiKey(), Duration.ofSeconds(30));
        this.gateway = properties.gatewayUrl() == null || properties.gatewayUrl().isBlank() ? null
            : client(properties.gatewayUrl().trim(), properties.apiKey(), GATEWAY_TIMEOUT);
        this.json = json;
        this.redis = redis;
        this.properties = properties;
        this.quotaKey = redisInstanceName + V1Keys.API_FOOTBALL_QUOTA;
        this.requestLog = requestLog;
        this.quotaAlert = quotaAlert;
    }

    private static RestClient client(String url, String apiKey, Duration readTimeout) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(10));
        requestFactory.setReadTimeout(readTimeout);

        return RestClient.builder()
            .baseUrl(url.endsWith("/") ? url.substring(0, url.length() - 1) : url)
            .requestFactory(requestFactory)
            .defaultHeader("x-apisports-key", apiKey)
            .build();
    }

    /**
     * Günün maçları (fixtures?date=).
     *
     * @param date Gün
     * @return API-Football cevabı
     */
    public FixturesResponse fixturesByDate(LocalDate date) {
        return get(FixturesResponse.class, "/fixtures?date={date}&timezone={timezone}", date.toString(), properties.timezone());
    }

    /**
     * Tek maç (fixtures?id=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public FixturesResponse fixtureById(int fixtureId) {
        return get(FixturesResponse.class, "/fixtures?id={id}&timezone={timezone}", String.valueOf(fixtureId), properties.timezone());
    }

    /**
     * Takımın son 20 maçı (fixtures?team=&last=20); iç sahadaki son 5 lig maçı kupa ve Avrupa maçları arasında da bulunsun diye 20.
     *
     * @param teamId Takım numarası
     * @return API-Football cevabı
     */
    public FixturesResponse lastFixtures(int teamId) {
        return get(FixturesResponse.class, "/fixtures?team={team}&last=20&timezone={timezone}", String.valueOf(teamId), properties.timezone());
    }

    /**
     * İki takımın aradaki son 10 maçı (fixtures/headtohead?h2h=ev-deplasman&last=10).
     *
     * @param homeTeamId Ev sahibi
     * @param awayTeamId Deplasman takımı
     * @return API-Football cevabı
     */
    public FixturesResponse headToHead(int homeTeamId, int awayTeamId) {
        return get(FixturesResponse.class, "/fixtures/headtohead?h2h={teams}&last=10&timezone={timezone}", homeTeamId + "-" + awayTeamId,
            properties.timezone());
    }

    /**
     * Takımın sonraki 3 maçı (fixtures?team=&next=3).
     *
     * @param teamId Takım numarası
     * @return API-Football cevabı
     */
    public FixturesResponse nextFixtures(int teamId) {
        return get(FixturesResponse.class, "/fixtures?team={team}&next=3&timezone={timezone}", String.valueOf(teamId), properties.timezone());
    }

    /**
     * Maçın resmi ilk 11'leri (fixtures/lineups?fixture=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public MatchDataParsers.LineupsResponse lineups(int fixtureId) {
        return get(MatchDataParsers.LineupsResponse.class, "/fixtures/lineups?fixture={id}", String.valueOf(fixtureId));
    }

    /**
     * Ligin puan durumu (standings?league=&season=).
     *
     * @param leagueId Lig numarası
     * @param season Sezon
     * @return API-Football cevabı
     */
    public MatchDataParsers.StandingsResponse standings(int leagueId, int season) {
        return get(MatchDataParsers.StandingsResponse.class, "/standings?league={league}&season={season}", String.valueOf(leagueId), String.valueOf(season));
    }

    /**
     * Maçın olayları (fixtures/events?fixture=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public MatchDetails.EventsResponse events(int fixtureId) {
        return get(MatchDetails.EventsResponse.class, "/fixtures/events?fixture={id}", String.valueOf(fixtureId));
    }

    /**
     * Maçın takım istatistikleri (fixtures/statistics?fixture=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public MatchDetails.StatisticsResponse statistics(int fixtureId) {
        return get(MatchDetails.StatisticsResponse.class, "/fixtures/statistics?fixture={id}", String.valueOf(fixtureId));
    }

    /**
     * Maçta oynayan oyuncuların puanları (fixtures/players?fixture=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public PlayerRatings.PlayersResponse players(int fixtureId) {
        return get(PlayerRatings.PlayersResponse.class, "/fixtures/players?fixture={id}", String.valueOf(fixtureId));
    }

    /**
     * Takımın sezon oyuncuları (players?team=&season=&page=; sayfalı).
     *
     * @param teamId Takım
     * @param season Sezon
     * @param page Sayfa (1'den)
     * @return API-Football cevabı
     */
    public PlayerRatings.SquadPlayersResponse squadPlayers(int teamId, int season, int page) {
        return get(PlayerRatings.SquadPlayersResponse.class, "/players?team={team}&season={season}&page={page}", String.valueOf(teamId),
            String.valueOf(season), String.valueOf(page));
    }

    /**
     * Takımda çalışmış teknik direktörler (coachs?team=).
     *
     * @param teamId Takım
     * @return API-Football cevabı
     */
    public Coaches.CoachsResponse coachs(int teamId) {
        return get(Coaches.CoachsResponse.class, "/coachs?team={team}", String.valueOf(teamId));
    }

    /**
     * Ligin sezondaki bitmiş maçları (fixtures?league=&season=&status=FT-AET-PEN).
     *
     * @param leagueId Lig
     * @param season Sezon
     * @return API-Football cevabı
     */
    public FixturesResponse seasonFixtures(int leagueId, int season) {
        return get(FixturesResponse.class, "/fixtures?league={league}&season={season}&status=FT-AET-PEN&timezone={timezone}", String.valueOf(leagueId),
            String.valueOf(season), properties.timezone());
    }

    /**
     * Birden çok maç, olaylarıyla (fixtures?ids=1-2-3; en çok 20).
     *
     * @param fixtureIds Maç numaraları
     * @return API-Football cevabı
     */
    public RefereeRecords.FixturesWithEventsResponse fixturesWithEvents(List<Integer> fixtureIds) {
        return get(RefereeRecords.FixturesWithEventsResponse.class, "/fixtures?ids={ids}",
            String.join("-", fixtureIds.stream().map(String::valueOf).toList()));
    }

    /**
     * Birden çok maçın takım istatistikleri (fixtures?ids=1-2-3; en çok 20).
     *
     * @param fixtureIds Maç numaraları
     * @return API-Football cevabı
     */
    public FixtureStats.Response fixtureStats(List<Integer> fixtureIds) {
        return get(FixtureStats.Response.class, "/fixtures?ids={ids}", String.join("-", fixtureIds.stream().map(String::valueOf).toList()));
    }

    /**
     * Birden çok maçın sonucu ve istatistikleri (fixtures?ids=1-2-3; en çok 20).
     *
     * @param fixtureIds Maç numaraları
     * @return API-Football cevabı
     */
    public FixtureResults.Response results(List<Integer> fixtureIds) {
        return get(FixtureResults.Response.class, "/fixtures?ids={ids}&timezone={timezone}",
            String.join("-", fixtureIds.stream().map(String::valueOf).toList()), properties.timezone());
    }

    /**
     * Takımın güncel kadrosu (players/squads?team=).
     *
     * @param teamId Takım
     * @return API-Football cevabı
     */
    public Squads.SquadsResponse squad(int teamId) {
        return get(Squads.SquadsResponse.class, "/players/squads?team={team}", String.valueOf(teamId));
    }

    /**
     * Maça özel eksik oyuncular (injuries?fixture=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public Squads.InjuriesResponse injuries(int fixtureId) {
        return get(Squads.InjuriesResponse.class, "/injuries?fixture={id}", String.valueOf(fixtureId));
    }

    /**
     * Maçın bahis oranları (odds?fixture=).
     *
     * @param fixtureId Maç numarası
     * @return API-Football cevabı
     */
    public MatchDataParsers.OddsResponse odds(int fixtureId) {
        return get(MatchDataParsers.OddsResponse.class, "/odds?fixture={id}", String.valueOf(fixtureId));
    }

    /**
     * Günün kalan istek hakkı (v1 ve v2'nin ortak kaydından); kota UTC gece yarısı yenilendiği için başka günün kaydı sayılmaz.
     *
     * @param utcDay UTC'ye göre bugün
     * @return Kalan istek; bugün kayıt yoksa ya da okunamazsa null
     */
    public Integer remainingQuota(LocalDate utcDay) {
        try {
            String text = redis.opsForValue().get(quotaKey);
            if (text == null) {
                return null;
            }

            Map<?, ?> quota = json.readValue(text, Map.class);
            LocalDate updated = OffsetDateTime.parse(String.valueOf(quota.get("UpdatedAt"))).withOffsetSameInstant(ZoneOffset.UTC).toLocalDate();

            return updated.equals(utcDay) ? Integer.valueOf(((Number) quota.get("Remaining")).intValue()) : null;
        } catch (RuntimeException ex) {
            LOG.warn("API-Football quota could not be read: " + ex.getMessage());

            return null;
        }
    }

    /**
     * İsteği gönderir, kota başlıklarını kaydeder, hataları kullanıcı mesajına çevirir.
     *
     * @param type Cevap türü
     * @param uriTemplate Yol şablonu
     * @param variables Şablon değerleri (URL kodlaması RestClient'ta)
     * @param <T> Cevap türü
     * @return Cevap
     */
    private <T extends ApiFootballModels.ApiFootballResponse> T get(Class<T> type, String uriTemplate, Object... variables) {
        byte[] fromGateway = gateway == null ? null : gatewayBody(uriTemplate, variables);
        if (fromGateway != null) {
            try {
                return parse(type, uriTemplate, fromGateway);
            } catch (JacksonException ex) {
                LOG.error("Football gateway response for " + uriTemplate + " could not be read.", ex);

                throw new ApiFootballException(HttpStatus.BAD_GATEWAY,
                    Lang.t("Futbol verisi okunamadı; biraz sonra tekrar deneyin.", "The football data could not be read; please try again shortly."));
            }
        }

        long started = System.nanoTime();
        try {
            return rest.get().uri(uriTemplate, variables).exchange((request, response) -> {
                Integer remaining = recordQuota(response.getHeaders());
                int status = response.getStatusCode().value();
                byte[] body = response.getBody().readAllBytes();
                String error = status >= 200 && status < 300 ? ApiFootballRequestLog.errorsOf(body) : "HTTP " + status;
                requestLog.record(request.getURI().getPath(), request.getURI().getRawQuery(), status, error, elapsedMs(started), remaining);
                if (status < 200 || status >= 300) {
                    LOG.error("API-Football HTTP request to " + uriTemplate + " failed with status code " + status);

                    throw new ApiFootballException(HttpStatus.BAD_GATEWAY,
                        Lang.t("API-Football HTTP " + status + " döndü.", "API-Football returned HTTP " + status + "."));
                }

                return parse(type, uriTemplate, body);
            });
        } catch (RestClientException | JacksonException ex) {
            LOG.error("API-Football request to " + uriTemplate + " failed.", ex);
            if (ex instanceof ResourceAccessException) {
                // Bağlantı hatası / zaman aşımı da kayda girer (durum 0); cevap olmadığı için yol şablondan alınır.
                int query = uriTemplate.indexOf('?');
                requestLog.record(query < 0 ? uriTemplate : uriTemplate.substring(0, query), null, 0, ex.getMessage(), elapsedMs(started), null);
            }

            throw new ApiFootballException(HttpStatus.BAD_GATEWAY,
                Lang.t("API-Football'a ulaşılamadı; biraz sonra tekrar deneyin.", "API-Football could not be reached; please try again shortly."));
        }
    }

    private <T extends ApiFootballModels.ApiFootballResponse> T parse(Class<T> type, String uriTemplate, byte[] body) {
        T parsed = json.readValue(TeamNames.fix(new String(body, StandardCharsets.UTF_8)), type);
        ApiFootballException error = errorOf(parsed.errors());
        if (error != null) {
            LOG.warn("API-Football error for " + uriTemplate + ": " + parsed.errors());

            throw error;
        }

        return parsed;
    }

    /**
     * İsteği v1 üzerinden gönderir; kota ve istek kaydını v1 tutar.
     *
     * @param uriTemplate Yol şablonu
     * @param variables Şablon değerleri
     * @return Cevap gövdesi; v1'e ulaşılamadıysa ya da 200 dönmediyse null (doğrudan API-Football denenir)
     */
    private byte[] gatewayBody(String uriTemplate, Object... variables) {
        try {
            return gateway.get().uri(uriTemplate, variables).exchange((request, response) -> {
                if (response.getStatusCode().value() == 200) {
                    return response.getBody().readAllBytes();
                }

                LOG.warn("Football gateway returned HTTP " + response.getStatusCode().value() + " for " + uriTemplate + "; API-Football is used directly.");

                return null;
            });
        } catch (RestClientException ex) {
            LOG.warn("Football gateway could not be reached for " + uriTemplate + "; API-Football is used directly: " + ex.getMessage());

            return null;
        }
    }

    /**
     * "errors" alanını kullanıcı hatasına çevirir; v1'deki KnownError ile aynı kurallar.
     * - plan: plan bu tarihi vermiyor => 400.
     * - requests: günlük kota doldu => 429.
     * - rateLimit: dakikalık sınır aşıldı => 429.
     * - bzzoiro: seçili kaynak Bzzoiro ve iki kaynak da cevap veremedi (v1 yazar) => 502.
     * - Diğerleri (hatalı anahtar vb.) => 502.
     *
     * @param errors API-Football "errors" alanı (boş liste, nesne veya null)
     * @return Hata; yoksa null
     */
    static ApiFootballException errorOf(Object errors) {
        if (errors instanceof Map<?, ?> map && !map.isEmpty()) {
            if (map.containsKey("bzzoiro")) {
                return new ApiFootballException(HttpStatus.BAD_GATEWAY, Lang.t(
                    "Futbol verisi kaynağına ulaşılamadı; biraz sonra tekrar deneyin.",
                    "The football data source could not be reached; please try again shortly."));
            } else if (map.containsKey("plan")) {
                return new ApiFootballException(HttpStatus.BAD_REQUEST, Lang.t(
                    "Bu tarihin maçları API-Football planında açık değil; yalnızca yakın tarihler görüntülenebilir.",
                    "Matches for this date are not available on the API-Football plan; only nearby dates can be viewed."));
            } else if (map.containsKey("requests")) {
                return new ApiFootballException(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                    "API-Football günlük istek kotası doldu; maç listesi kota yenilenince tekrar alınabilir.",
                    "The API-Football daily request quota is exhausted; matches can be loaded again once it resets."));
            } else if (map.containsKey("rateLimit")) {
                return new ApiFootballException(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                    "API-Football'a kısa sürede çok fazla istek gönderildi; biraz sonra tekrar deneyin.",
                    "Too many requests were sent to API-Football in a short time; please try again shortly."));
            }

            return new ApiFootballException(HttpStatus.BAD_GATEWAY,
                Lang.t("API-Football hatası: " + map, "API-Football error: " + map));
        } else if (errors instanceof List<?> list && !list.isEmpty()) {
            return new ApiFootballException(HttpStatus.BAD_GATEWAY,
                Lang.t("API-Football hatası: " + list, "API-Football error: " + list));
        }

        return null;
    }

    /**
     * Kota başlıklarını v1'in anahtarına v1'in biçimiyle yazar: {"Limit":..,"Remaining":..,"UpdatedAt":".."} (System.Text.Json, PascalCase).
     * Okuma ya da yazma hatası isteği hiçbir zaman bozmaz.
     *
     * @param headers Cevap başlıkları
     * @return Kalan istek (istek kaydı için); başlık yoksa ya da okunamazsa null
     */
    private Integer recordQuota(HttpHeaders headers) {
        Integer remaining = null;
        try {
            Integer limit = intHeader(headers, LIMIT_HEADER);
            remaining = intHeader(headers, REMAINING_HEADER);
            if (limit == null || remaining == null || limit <= 0 || remaining < 0) {
                return remaining;
            }

            OffsetDateTime now = OffsetDateTime.now(ZoneId.of("Europe/Istanbul"));
            Map<String, Object> quota = new LinkedHashMap<>();
            quota.put("Limit", limit);
            quota.put("Remaining", remaining);
            quota.put("UpdatedAt", UPDATED_AT.format(now));
            redis.opsForValue().set(quotaKey, json.writeValueAsString(quota), Duration.ofDays(2));
            quotaAlert.check(limit, remaining, now);
        } catch (DataAccessException | JacksonException | NumberFormatException ex) {
            LOG.warn("API-Football quota headers could not be recorded: " + ex.getMessage());
        }

        return remaining;
    }

    private static int elapsedMs(long started) {
        return (int) ((System.nanoTime() - started) / 1_000_000);
    }

    /**
     * @param headers Başlıklar
     * @param name Başlık adı
     * @return Sayı; yoksa null
     */
    private static Integer intHeader(HttpHeaders headers, String name) {
        String value = headers.getFirst(name);

        return value == null || value.isBlank() ? null : Integer.valueOf(value.trim());
    }
}