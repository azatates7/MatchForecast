package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import java.util.concurrent.locks.ReentrantLock;
import java.util.function.IntFunction;
import java.util.function.Supplier;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.engine.AbsenceImpact;
import com.matchforecast.backendv2.forecasts.engine.AiResponseParser;
import com.matchforecast.backendv2.forecasts.engine.ForecastCalibration;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.forecasts.engine.ForecastPrompt;
import com.matchforecast.backendv2.forecasts.engine.ForecastVersions;
import com.matchforecast.backendv2.forecasts.engine.GoalBaseline;
import com.matchforecast.backendv2.forecasts.engine.KeyPlayers;
import com.matchforecast.backendv2.forecasts.engine.MarketBlender;
import com.matchforecast.backendv2.forecasts.engine.MatchNotes;
import com.matchforecast.backendv2.forecasts.engine.MatchProjection;
import com.matchforecast.backendv2.forecasts.engine.OddsMovement;
import com.matchforecast.backendv2.forecasts.engine.OfficialSquad;
import com.matchforecast.backendv2.forecasts.engine.PredictionSelector;
import com.matchforecast.backendv2.forecasts.engine.ProjectionBuilder;
import com.matchforecast.backendv2.forecasts.engine.RecentXg;
import com.matchforecast.backendv2.forecasts.engine.SecondHalfBuilder;
import com.matchforecast.backendv2.forecasts.engine.SecondHalfPrompt;
import com.matchforecast.backendv2.forecasts.engine.TeamForms;
import com.matchforecast.backendv2.geo.CityDistances;
import com.matchforecast.backendv2.matches.Coaches;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.messaging.ForecastPublisher;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.MarketComparison;
import com.matchforecast.backendv2.models.common.forecast.Prediction;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MarketOdds;
import com.matchforecast.backendv2.models.common.match.MatchEvent;
import com.matchforecast.backendv2.models.common.match.MatchStatistics;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.MatchWeather;
import com.matchforecast.backendv2.models.common.match.RefereeRecord;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.models.common.message.ForecastRequestInfo;
import com.matchforecast.backendv2.referees.RefereeRecords;
import com.matchforecast.backendv2.weather.OpenMeteoWeather;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.HttpStatus;
import org.springframework.stereotype.Service;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kullanıcının maç analizi isteği; v1'deki ForecastService.GetForecastAsync (useSaved) ile aynı akış.
 * 1. Analizi kapalı maç (bitti, ertelendi, kesildi, 60. dakika geçti) => 409; AI çağrılmaz, eski analiz gösterilmez.
 * 2. Hazır tahmin varsa o döner (önce v2'nin kısa önbelleği, sonra forecasts tablosu: v1'in ya da v2'nin son ürettiği); AI çağrılmaz, görüntüleme kaydı yazılır.
 * 3. Yoksa maç kilitlenir, girdiler API-Football'dan toplanır, Gemini çağrılır, olasılıklar hesaplanır ve tahmin kaydedilir (RabbitMQ açıksa kuyruk, değilse doğrudan veritabanı).
 * Sonuç v1'in ForecastResult JSON'uyla aynı biçimdedir (Map); v1 ekranları ve sonuçlandırma v2'nin ürettiği tahmini de okur.
 * Eksik oyuncular, hakem ve muhtemel 11'ler araştırma raporundan gelir (AbsenceReports: v1 ile ortak önbellek, JobsV2__AbsenceResearch açıksa v2 arar); rapor yoksa "Unavailable".
 * Bütün ek girdiler (form, xG, oyuncular, hava, hakem özeti, teknik direktörler, oranlar) alınamazsa tahmin onlarsız üretilir.
 */
@Service
public class ForecastService {

    public static final String CLOSED_FINISHED = "finished";
    public static final String CLOSED_CANCELLED = "cancelled";
    public static final String CLOSED_LATE = "late";
    public static final String CLOSED_SUSPENDED = "suspended";

    static final String AI_PROVIDER = "Gemini";
    static final String PURPOSE = "Forecast";

    /**
     * Maç öncesi yenileme işinin adı (v1'deki ForecastInitiators.PreMatch): oranlar tazelenir, önceki tahmin saklanır, işlem kaydı Refresh olur.
     */
    public static final String PRE_MATCH = "pre-match";

    private static final Log LOG = LogFactory.getLog(ForecastService.class);

    /*
     * Üretilen tahmin kısa süre v2 önbelleğinde de tutulur: kayıt RabbitMQ'dan birkaç saniye geç düşebilir, bu arada gelen istek tahmini yeniden üretmesin. Asıl kaynak forecasts tablosudur (v1'in maç öncesi yenilediği tahmin de oradan okunur).
     */
    private static final Duration FRESH_TTL = Duration.ofMinutes(10);

    // Sabit sayıda süreç içi kilit (maç numarasına göre); aynı maç aynı anda bir kez üretilir, diğer istekler bekleyip hazır tahmini alır.
    private static final ReentrantLock[] LOCKS = new ReentrantLock[64];

    static {
        for (int i = 0; i < LOCKS.length; i++) {
            LOCKS[i] = new ReentrantLock();
        }
    }

    private final MatchProvider matches;
    private final MatchDataProvider data;
    private final ForecastReader reader;
    private final ForecastPublisher publisher;
    private final AiCalls ai;
    private final AiProperties aiProperties;
    private final ForecastProperties options;
    private final SquadValues squadValues;
    private final V2Cache cache;
    private final AbsenceReports absenceReports;
    private final FeaturedOutcomes featured;
    private final Coaches coaches;
    private final RefereeRecords refereeRecords;
    private final OpenMeteoWeather weather;
    private final CityDistances distances;
    private final ForecastCalibrationStore calibrations;
    private final JsonMapper json;
    private final Clock clock;
    private final int preMatchMinutes;

    /**
     * @param matches Maç sağlayıcı
     * @param data Tahmin girdileri (form, puan durumu, ilk 11, oranlar)
     * @param reader Kayıtlı tahmin okuyucu
     * @param publisher Tahmin kaydı (RabbitMQ / veritabanı)
     * @param ai AI çağrıları
     * @param aiProperties AI ayarları
     * @param options Tahmin ayarları
     * @param squadValues Kadro değerleri
     * @param cache V2 önbelleği
     * @param absenceReports Eksik oyuncu raporları
     * @param featured Ana sayfa kart özetleri (tahmin yeniden üretilince silinir)
     * @param coaches Teknik direktörler
     * @param refereeRecords Hakemin bu sezonki maçları
     * @param weather Başlama saatindeki hava
     * @param distances Şehirler arası mesafe (deplasman takımının yolu)
     * @param calibrations Geçmiş isabete göre olasılık düzeltmesi
     * @param json JSON eşleyici
     * @param clock Saat
     * @param preMatchMinutes Resmi 11 maça bu kadar dakika kala sorulmaya başlar
     */
    public ForecastService(MatchProvider matches, MatchDataProvider data, ForecastReader reader, ForecastPublisher publisher, AiCalls ai,
                           AiProperties aiProperties, ForecastProperties options, SquadValues squadValues, V2Cache cache,
                           AbsenceReports absenceReports, FeaturedOutcomes featured, Coaches coaches, RefereeRecords refereeRecords,
                           OpenMeteoWeather weather, CityDistances distances, ForecastCalibrationStore calibrations, JsonMapper json, Clock clock,
                           @Value("${matchforecast.forecast.pre-match-minutes:45}") int preMatchMinutes) {
        this.matches = matches;
        this.data = data;
        this.reader = reader;
        this.publisher = publisher;
        this.ai = ai;
        this.aiProperties = aiProperties;
        this.options = options;
        this.squadValues = squadValues;
        this.cache = cache;
        this.absenceReports = absenceReports;
        this.featured = featured;
        this.coaches = coaches;
        this.refereeRecords = refereeRecords;
        this.weather = weather;
        this.distances = distances;
        this.calibrations = calibrations;
        this.json = json;
        this.clock = clock;
        this.preMatchMinutes = preMatchMinutes;
    }

    /**
     * Maçın tahmini: hazırsa o, yoksa yeni üretilen.
     *
     * @param match Güncel maç bilgisi
     * @param initiatedBy İsteyen kullanıcı adı ("guest" misafir)
     * @return Tahmin JSON'u (Map); görüntüleyene göre filtrelenmemiş
     * @throws ForecastException Maç analize kapalıysa (409), AI cevabı okunamadıysa (502) ya da tahmin seçilemediyse
     */
    public Map<String, Object> forecast(MatchSummary match, String initiatedBy) {
        ensureOpen(match);

        Optional<Map<String, Object>> ready = ready(match.id());
        if (ready.isPresent()) {
            viewed(match, initiatedBy);

            return ready.get();
        }

        ReentrantLock lock = LOCKS[Math.floorMod(match.id(), LOCKS.length)];
        lock.lock();
        try {
            // Kilit beklenirken başka bir istek aynı tahmini üretmiş olabilir.
            Optional<Map<String, Object>> generatedMeanwhile = cache.get(cacheKey(match.id()), Map.class).map(ForecastService::asMap);
            if (generatedMeanwhile.isPresent()) {
                viewed(match, initiatedBy);

                return generatedMeanwhile.get();
            }

            return generate(match, initiatedBy, false);
        } finally {
            lock.unlock();
        }
    }

    /**
     * "Yeniden analiz et": hazır tahmin ve maçın önbellekteki girdileri kullanılmaz, günlük AI sınırına takılmaz; v1'deki GetForecastAsync (refresh + freshInputs).
     * Eksik oyuncu raporu yalnızca v2 araştırma yapabiliyorsa silinir; yoksa v1'in hazır raporu kullanılmaya devam eder.
     *
     * @param match Maç
     * @param initiatedBy İsteyen kullanıcı adı
     * @return Yeni tahmin JSON'u (Map); görüntüleyene göre filtrelenmemiş
     * @throws ForecastException Maç analize kapalıysa ya da tahmin üretilemediyse
     */
    public Map<String, Object> reanalyze(MatchSummary match, String initiatedBy) {
        ReentrantLock lock = LOCKS[Math.floorMod(match.id(), LOCKS.length)];
        lock.lock();
        try {
            // Kilit alındıktan sonra silinir: aynı maçı o anda üreten başka bir istek silinen girdileri geri yazmasın.
            matches.evict(match.id());
            MatchSummary current = matches.getMatch(match.id()).orElse(match);
            ensureOpen(current);
            data.evictInputs(current);
            weather.evict(current);
            absenceReports.evict(current.id());

            return generate(current, initiatedBy, true);
        } finally {
            lock.unlock();
        }
    }

    /**
     * Tahmini hazır olsa da yeniden üretir (gece işi, maç öncesi yenileme; v1'deki refresh). Görüntüleme kaydı yazılmaz, işlem kaydında isteyen iştir.
     *
     * @param match Güncel maç bilgisi
     * @param initiatedBy İşin adı ("scheduler", "scheduler:kullanıcı" ya da PRE_MATCH)
     * @return Tahmin JSON'u (Map)
     * @throws ForecastException Maç analize kapalıysa ya da tahmin üretilemediyse
     */
    public Map<String, Object> regenerate(MatchSummary match, String initiatedBy) {
        ensureOpen(match);

        ReentrantLock lock = LOCKS[Math.floorMod(match.id(), LOCKS.length)];
        lock.lock();
        try {
            return generate(match, initiatedBy, false);
        } finally {
            lock.unlock();
        }
    }

    /**
     * Maçın kayıtlı tahmini maç günü verisiyle (eksik oyuncu raporu "Ready") mi üretilmiş; gece işi bu maçı atlar (v1'deki IsMatchDayForecastCachedAsync).
     * Önceki günün ön bilgisiyle ya da raporsuz üretilmiş tahmin yeniden üretilir.
     *
     * @param fixtureId Maç numarası
     * @return Maç günü tahmini varsa true
     */
    public boolean hasMatchDayForecast(int fixtureId) {
        return stored(fixtureId).map(forecast -> forecast.get("absences") instanceof Map<?, ?> absences
            && AbsenceReport.READY.equals(absences.get("state"))).orElse(false);
    }

    /**
     * Kayıtlı tahmin: önce v2 önbelleği (yeni üretilmiş), yoksa DB; v1'deki GetStoredForecastAsync. AI çağrılmaz.
     *
     * @param fixtureId Maç numarası
     * @return Tahmin; yoksa boş
     */
    public Optional<Map<String, Object>> stored(int fixtureId) {
        return cache.get(cacheKey(fixtureId), Map.class).map(ForecastService::asMap).or(() -> reader.saved(fixtureId));
    }

    /**
     * Tahmini v2'de yeni üretilmiş mi (günlük hakka sayılmaması için; v1'in önbellek kontrolünün karşılığı).
     *
     * @param fixtureId Maç numarası
     * @return V2 önbelleğinde varsa true
     */
    public boolean recentlyGenerated(int fixtureId) {
        return cache.get(cacheKey(fixtureId), Map.class).isPresent();
    }

    /**
     * İkinci yarı analizi (tahmindeki "secondHalf"); v1'deki GetSecondHalfAsync. Kurallar:
     * - Bir kez: maçın tahmininde zaten varsa olduğu gibi döner; yeniden üretilmez (kim isterse istesin).
     * - Yalnızca devre arasında (durum HT) üretilir. Önce: "devre arasında açılır"; sonra (2. yarı, bitmiş): üretilmediyse "yalnızca devre arasında üretilir" (409).
     * - Maç öncesi tahmin gerekir (başlangıç noktası): önbellekte ya da veritabanında yoksa 409; burada yeni maç analizi başlatılmaz.
     * - Girdi: güncel maç (devre arası skoru), ilk yarı istatistikleri ve olayları (alınamazsa onlarsız), maç öncesi tahmin.
     * - AI çağrısı SecondHalf olarak kaydedilir ve günlük AI sınırına takılmaz (maç başına tek çağrı, v1'deki gibi); sonuç tahminle birlikte önbelleğe ve veritabanına yazılır, işlem kaydı SecondHalf.
     * - Aynı maç için eşzamanlı istekler maç kilidiyle tek üretime iner (bu sunucu içinde; v1 ile aynı anda üretilirse son kayıt geçerli olur).
     *
     * @param fixtureId Maç numarası
     * @param initiatedBy İsteyen
     * @return İkinci yarı analizini içeren tahmin JSON'u (Map); görüntüleyene göre filtrelenmemiş
     * @throws ForecastException Maç yoksa (404), devre arası değilse ya da maç öncesi tahmin yoksa (409), AI cevabı okunamadıysa (502)
     */
    public Map<String, Object> secondHalf(int fixtureId, String initiatedBy) {
        ReentrantLock lock = LOCKS[Math.floorMod(fixtureId, LOCKS.length)];
        lock.lock();
        try {
            Optional<Map<String, Object>> baseline = ready(fixtureId);
            if (baseline.isPresent() && baseline.get().get("secondHalf") != null) {
                return baseline.get();
            }

            MatchSummary match = matches.getMatch(fixtureId)
                .orElseThrow(() -> new ForecastException(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found.")));
            String status = match.status() == null ? "" : match.status().toUpperCase(Locale.ROOT);
            if (!"HT".equals(status)) {
                throw new ForecastException(HttpStatus.CONFLICT, "NS".equals(status) || "TBD".equals(status) || "1H".equals(status)
                    ? Lang.t("İkinci yarı analizi devre arasında açılır.", "Second-half analysis opens at half-time.")
                    : Lang.t("İkinci yarı analizi yalnızca devre arasında üretilir; bu maç için üretilmedi.",
                        "Second-half analysis is only produced at half-time; it was not produced for this match."));
            }

            if (baseline.isEmpty()) {
                throw new ForecastException(HttpStatus.CONFLICT, Lang.t(
                    "Bu maçın maç öncesi analizi yok; ikinci yarı analizi bunun üzerine kurulur.",
                    "This match has no pre-match analysis; the second-half analysis builds on it."));
            }

            MatchStatistics stats = failOpen(() -> data.statistics(match), "statistics", fixtureId);
            List<MatchEvent> events = failOpen(() -> data.events(match), "events", fixtureId);
            String raw = ai.complete(fixtureId, AiUsageStore.PURPOSE_SECOND_HALF, SecondHalfPrompt.SYSTEM,
                SecondHalfPrompt.buildUser(match, baseline.get(), stats, events == null ? List.of() : events), true).text();

            SecondHalfBuilder.AiResponse parsed;
            try {
                parsed = SecondHalfBuilder.parse(raw);
            } catch (IllegalArgumentException ex) {
                LOG.warn("Second-half AI response could not be read for fixture " + fixtureId + ": " + ex.getMessage() + " Raw: " + raw);
                throw new ForecastException(HttpStatus.BAD_GATEWAY, Lang.t("Yapay zeka geçerli bir ikinci yarı analizi üretmedi, tekrar deneyin.",
                    "The AI did not produce a valid second-half analysis, please try again."));
            }

            int htHome = match.halftimeHome() != null ? match.halftimeHome() : match.homeGoals() != null ? match.homeGoals() : 0;
            int htAway = match.halftimeAway() != null ? match.halftimeAway() : match.awayGoals() != null ? match.awayGoals() : 0;
            Map<String, Object> result = new LinkedHashMap<>(baseline.get());
            result.put("secondHalf", SecondHalfBuilder.build(parsed, htHome, htAway, stats, options, OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL))));

            String resultJson = json.writeValueAsString(result);
            Map<String, Object> view = asMap(json.readValue(resultJson, Map.class));
            cache.set(cacheKey(fixtureId), view, FRESH_TTL);
            save(fixtureId, resultJson, initiatedBy, "SecondHalf");

            return view;
        } finally {
            lock.unlock();
        }
    }

    /**
     * Analizin kapalı olduğu maçlar; v1'deki ClosedReason ile aynı kural.
     * - finished: bitti ya da başlama saatinden 3 saat sonra hâlâ "NS".
     * - cancelled: ertelendi, iptal edildi ya da yarıda kaldı (PST / CANC / ABD).
     * - suspended: kesildi / askıya alındı (INT / SUSP).
     * - late: ikinci yarıda 60. dakika geçti; uzatma, devre arası ve penaltılar dahil. Dakika bilinmiyorsa başlamadan bu yana geçen süreden (15 dk devre arası düşülerek) tahmin edilir.
     *
     * @param match Maç
     * @param now Şimdi
     * @return Kapalıysa neden; açıksa null
     */
    public static String closedReason(MatchSummary match, OffsetDateTime now) {
        String status = match.status() == null ? null : match.status().toUpperCase(Locale.ROOT);
        if ("PST".equals(status) || "CANC".equals(status) || "ABD".equals(status)) {
            return CLOSED_CANCELLED;
        } else if ("INT".equals(status) || "SUSP".equals(status)) {
            return CLOSED_SUSPENDED;
        } else if (MatchStatus.isFinished(status) || MatchStatus.isStaleNotStarted(status, match.kickoff(), now)) {
            return CLOSED_FINISHED;
        } else if ("ET".equals(status) || "BT".equals(status) || "P".equals(status)) {
            return CLOSED_LATE;
        }

        if ("2H".equals(status)) {
            int minute = match.elapsed() != null ? match.elapsed() : (int) Duration.between(match.kickoff(), now).toMinutes() - 15;
            if (minute > 60) {
                return CLOSED_LATE;
            }
        }

        return null;
    }

    /**
     * @param match Maç
     * @throws ForecastException Maç analize kapalıysa (409)
     */
    public void ensureOpen(MatchSummary match) {
        String reason = closedReason(match, OffsetDateTime.now(clock));
        if (reason == null) {
            return;
        }

        String detail = switch (reason) {
            case CLOSED_CANCELLED -> Lang.t("Bu maç ertelendi ya da iptal edildi; analiz yapılmaz.",
                "This match was postponed or cancelled; it is not analysed.");
            case CLOSED_SUSPENDED -> Lang.t("Maç kesildi ya da askıya alındı; bu sırada analiz yapılmaz, eski analizler gösterilmez.",
                "The match is interrupted or suspended; it is not analysed meanwhile and earlier analyses are not shown.");
            case CLOSED_LATE -> Lang.t("Maç 60. dakikayı geçti; analiz yapılmaz, eski analizler gösterilmez.",
                "The match is past the 60th minute; it is not analysed and earlier analyses are not shown.");
            default -> Lang.t("Bu maç bitti; biten maçlar için analiz yapılmaz, eski analizler gösterilmez.",
                "This match has finished; finished matches are not analysed and earlier analyses are not shown.");
        };

        throw new ForecastException(HttpStatus.CONFLICT, detail);
    }

    /**
     * Hazır tahmin: önce v2'nin kısa önbelleği, sonra forecasts tablosu. Kayıttan okunan tahmine kadro değerleri eklenir (v1'deki WithSquadValues).
     *
     * @param fixtureId Maç numarası
     * @return Tahmin; yoksa boş
     */
    private Optional<Map<String, Object>> ready(int fixtureId) {
        Optional<Map<String, Object>> fresh = cache.get(cacheKey(fixtureId), Map.class).map(ForecastService::asMap);
        if (fresh.isPresent()) {
            return fresh;
        }

        return reader.saved(fixtureId).map(saved -> {
            if (saved.get("match") instanceof Map<?, ?> stored) {
                squadValues.apply(saved, String.valueOf(stored.get("homeTeam")), String.valueOf(stored.get("awayTeam")));
            }

            return saved;
        });
    }

    /**
     * Yeni tahmin üretir; v1'deki GenerateAsync ile aynı adımlar ve sıra.
     *
     * @param match Maç
     * @param initiatedBy İsteyen
     * @param skipDailyLimit "Yeniden analiz et" günlük AI sınırına takılmaz
     * @return Tahmin JSON'u (Map)
     */
    private Map<String, Object> generate(MatchSummary match, String initiatedBy, boolean skipDailyLimit) {
        // Günlük AI sınırı dolduysa eksik oyuncu araması (ücretli) da yapılmaz.
        if (!skipDailyLimit) {
            ai.ensureDailyLimit();
        }

        // Girdiler fail-open: biri alınamazsa tahmin o bilgi olmadan üretilir (v1'deki FailOpenAsync).
        List<TeamRecentMatch> homeRecent = teamData(match.homeTeamId(), data::recentMatches, "home recent", match.id());
        List<TeamRecentMatch> awayRecent = teamData(match.awayTeamId(), data::recentMatches, "away recent", match.id());
        List<TeamNextMatch> homeNext = teamData(match.homeTeamId(), data::nextMatches, "home next", match.id());
        List<TeamNextMatch> awayNext = teamData(match.awayTeamId(), data::nextMatches, "away next", match.id());
        LeagueStandings standings = failOpen(() -> data.standings(match), "standings", match.id());
        List<TeamLineup> lineups = officialLineups(match);
        boolean preMatch = PRE_MATCH.equals(initiatedBy);
        if (preMatch) {
            // Resmi 11 sonrası güncel oran alınsın (oran hareketi için).
            failOpen(() -> {
                data.evictMarketOdds(match.id());

                return null;
            }, "odds cache", match.id());
        }

        MarketOdds odds = options.marketComparison() ? failOpen(() -> data.marketOdds(match.id()), "odds", match.id()) : null;
        // Eksik listesi araştırma anındandır: resmi kadroda olan oyuncu isteme eksik olarak girmez.
        AbsenceReport absences = OfficialSquad.reconcile(absenceReports.get(match), lineups);

        // Araştırmanın formu API-Football verisiyle birleştirilir (API verisi öncelikli).
        List<TeamForm> forms = TeamForms.build(match, homeRecent, awayRecent, standings, homeNext, awayNext,
            squadValues.find(match.homeTeam()), squadValues.find(match.awayTeam()), absences.form());
        List<PlayerSeasonStats> homePlayers = players(match, match.homeTeamId());
        List<PlayerSeasonStats> awayPlayers = players(match, match.awayTeamId());
        forms = enrich(match, forms, homeRecent, awayRecent, homePlayers, awayPlayers, lineups, absences);
        // Eksik oyuncuların gol ve süre payı: isteme yazılır, kesin eksiklerinki takımın gol beklentisinden düşülür.
        absences = absences.withPlayers(AbsenceImpact.withShares(
            AbsenceImpact.withShares(absences.players() == null ? List.of() : absences.players(), match.homeTeam(), homePlayers), match.awayTeam(), awayPlayers));

        MatchWeather conditions = failOpen(() -> weather.get(match), "weather", match.id());
        RefereeRecord refereeRecord = failOpen(() -> refereeRecords.load(match, standings), "referee record", match.id());
        GoalBaseline baseline = baseline(match, homeRecent, awayRecent, standings, absences);
        // Modelin değeri veriye dayalı beklentiden en fazla bu kadar sapar (kupa hesabı daha kaba, payı daha geniş).
        double maxDeviation = baseline != null && GoalBaseline.CUP.equals(baseline.source()) ? options.goalBaselineCupMaxDeviation()
            : options.goalBaselineMaxDeviation();
        List<String> notes = MatchNotes.build(match,
            new MatchNotes.Side(match.homeTeam(), homeRecent, homePlayers, coachRecord(match, match.homeTeamId())),
            new MatchNotes.Side(match.awayTeam(), awayRecent, awayPlayers, coachRecord(match, match.awayTeamId())),
            absences.players(), awayTripKm(match, homeRecent, awayRecent));
        String userPrompt = ForecastPrompt.buildUser(match, forms, lineups, absences,
            new ForecastPrompt.Context(conditions, refereeRecord, baseline, maxDeviation, options.statsMaxDeviation(), notes));
        AiCompletion completion = ai.complete(match.id(), PURPOSE, ForecastPrompt.SYSTEM, userPrompt, skipDailyLimit);
        AiStatsResponse response = AiResponseParser.parse(completion.text());
        if (baseline != null) {
            response = baseline.anchor(response, maxDeviation, options.statsMaxDeviation());
        }

        MatchProjection modelProjection = ProjectionBuilder.build(response, options);
        // Gol beklentisi piyasayla küçük ağırlıkla karıştırılır, ilk yarı 1/X/2 harmanlanır (tahmin seçiminden önce); oran yoksa model olduğu gibi kalır.
        AiStatsResponse blended = MarketBlender.blendGoals(response, odds, options.resultMarketWeight(), options.dixonColesRho());
        MatchProjection projection = MarketBlender.blendFirstHalf(blended == response ? modelProjection : ProjectionBuilder.build(blended, options), odds,
            options.marketWeight());
        // Geçmiş isabete göre olasılık düzeltmesi; kapalıysa ya da kurulamazsa düzeltme yok.
        ForecastCalibration calibration = calibrations.get();
        boolean calibrated = calibration.count() > 0;
        List<Prediction> predictions = PredictionSelector.select(projection, options, calibrated ? calibration : null);
        if (predictions.isEmpty()) {
            LOG.warn("No predictions could be selected for fixture " + match.id() + ". Raw: " + completion.text());
            throw new ForecastException(HttpStatus.BAD_GATEWAY, Lang.t("Yapay zeka geçerli bir tahmin üretmedi, tekrar deneyin.",
                "The AI did not produce a valid forecast, please try again."));
        }

        // Karşılaştırma tablosu harmanlanmamış model değerleriyle (İY satırlarında model / piyasa / harman ayrı görünsün).
        MarketComparison market = MarketBlender.compare(modelProjection, odds, options.marketWeight());
        Map<String, Object> result = result(match, LocalizedText.of(response.summary(), response.summaryEn()), projection, predictions,
            absences.withForm(forms), market, lineups);
        result.put("coaches", failOpen(() -> coaches.resolve(match, lineups), "coaches", match.id()));
        result.put("weather", conditions);
        result.put("version", ForecastVersions.of(calibrated, baseline != null));
        keepEarlier(result, market, match.id(), preMatch);

        String resultJson = json.writeValueAsString(result);
        Map<String, Object> view = asMap(json.readValue(resultJson, Map.class));
        cache.set(cacheKey(match.id()), view, FRESH_TTL);
        // Maç öncesi yenileme mevcut tahmini ezer ve yeni tahmin sayılmaz.
        save(match.id(), resultJson, initiatedBy, preMatch ? "Refresh" : "Generated");

        return view;
    }

    /**
     * Veriye dayalı beklenti: sezon verisinden (son maç ağırlığı, xG, Elo, korner / kart), alınamazsa puan durumundan; kesin eksiklerin payı düşülür.
     *
     * @param match Maç
     * @param homeRecent Ev sahibinin oynanmış maçları
     * @param awayRecent Deplasman takımının oynanmış maçları
     * @param standings Puan durumu; yoksa null
     * @param absences Payları yazılmış eksik oyuncu raporu
     * @return Beklenti; kapalıysa ya da veri yetersizse null
     */
    private GoalBaseline baseline(MatchSummary match, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent, LeagueStandings standings,
                                  AbsenceReport absences) {
        if (!options.goalBaseline()) {
            return null;
        }

        GoalBaseline baseline = options.seasonRatings()
            ? failOpen(() -> SeasonRatingsLoader.load(data, match, homeRecent, awayRecent, options), "season ratings", match.id())
            : null;
        if (baseline == null) {
            baseline = GoalBaseline.from(standings, match, options);
        }

        return baseline == null ? null : baseline.withAbsences(
            AbsenceImpact.goalFactor(absences.players(), match.homeTeam(), options.absenceWeight()),
            AbsenceImpact.goalFactor(absences.players(), match.awayTeam(), options.absenceWeight()));
    }

    private List<PlayerSeasonStats> players(MatchSummary match, Integer teamId) {
        if (match.season() == null) {
            return List.of();
        }

        return teamData(teamId, id -> data.playerSeasonStats(id, match.season()), "player stats", match.id());
    }

    private Coaches.CoachRecord coachRecord(MatchSummary match, Integer teamId) {
        return teamId == null ? null : failOpen(() -> data.coachRecord(teamId), "coach record", match.id());
    }

    // Deplasman takımının şehrinden maçın şehrine kuş uçuşu mesafe; şehirlerden biri bilinmiyorsa ya da aynıysa null.
    private Double awayTripKm(MatchSummary match, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent) {
        String venue = match.venueCity() != null ? match.venueCity() : RecentForms.homeCity(homeRecent);
        String from = RecentForms.homeCity(awayRecent);
        if (venue == null || from == null || from.equalsIgnoreCase(venue)) {
            return null;
        }

        return failOpen(() -> distances.distanceKm(from, venue), "away trip", match.id());
    }

    /**
     * Form satırlarına son maçların xG ortalaması, öne çıkan oyuncular ve rotasyon eklenir; alınamayan bilgi null kalır.
     *
     * @param match Maç
     * @param forms Form satırları
     * @param homeRecent Ev sahibinin oynanmış maçları
     * @param awayRecent Deplasman takımının oynanmış maçları
     * @param homePlayers Ev sahibinin oyuncularının sezon istatistiği
     * @param awayPlayers Deplasman takımının oyuncularının sezon istatistiği
     * @param lineups Resmi ilk 11'ler
     * @param absences Resmi kadroyla uzlaştırılmış eksik oyuncu raporu
     * @return Yeni form satırları
     */
    private List<TeamForm> enrich(MatchSummary match, List<TeamForm> forms, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent,
                                  List<PlayerSeasonStats> homePlayers, List<PlayerSeasonStats> awayPlayers, List<TeamLineup> lineups,
                                  AbsenceReport absences) {
        List<TeamForm> result = new ArrayList<>();
        for (TeamForm form : forms) {
            boolean isHome = form.team().equals(match.homeTeam());
            // Araştırma fikstürde olmayan bir takım adı yazdıysa satır olduğu gibi kalır.
            Integer teamId = isHome ? match.homeTeamId() : form.team().equals(match.awayTeam()) ? match.awayTeamId() : null;
            TeamForm enriched = form;
            if (teamId != null && options.recentXg()) {
                RecentXg.Result xg = failOpen(() -> RecentXg.average(teamId, match.kickoff(), isHome ? homeRecent : awayRecent, data::matchXg),
                    "recent xG", match.id());
                enriched = xg == null ? enriched : enriched.withRecentXg(xg.scored(), xg.conceded(), xg.matches());
            }

            List<PlayerSeasonStats> stats = teamId == null ? List.of() : isHome ? homePlayers : awayPlayers;
            if (!stats.isEmpty()) {
                enriched = enriched.withKeyPlayers(KeyPlayers.of(stats));
            }

            TeamLineup lineup = lineups.stream().filter(l -> l.team().equals(form.team())).findFirst().orElse(null);
            List<String> rested = KeyPlayers.rested(enriched, lineup,
                absences.players().stream().filter(player -> form.team().equals(player.team())).toList());
            result.add(rested == null ? enriched : enriched.withRestedRegulars(rested));
        }

        return result;
    }

    /**
     * Yeniden üretimde önceki tahminden taşınanlar.
     * - İkinci yarı analizi bir kez üretilir, tahmin yenilense de korunur.
     * - Araştırma bu kez yayıncı kanalı bulamadıysa önceki tahmindeki kanal kalır; boş değer bulunmuş kanalı silmesin.
     * - Maç öncesi yenilemede önceki olasılıklar (ekranda "tahmin değişti" notu) ve oran hareketi saklanır.
     *
     * @param result Yeni tahmin (yerinde değiştirilir)
     * @param market Yeni piyasa karşılaştırması
     * @param fixtureId Maç numarası
     * @param preMatch Maç öncesi yenileme mi
     */
    private void keepEarlier(Map<String, Object> result, MarketComparison market, int fixtureId, boolean preMatch) {
        Optional<Map<String, Object>> stored = failOpen(() -> stored(fixtureId), "earlier forecast", fixtureId);
        if (stored == null || stored.isEmpty()) {
            return;
        }

        Map<String, Object> earlier = stored.get();
        result.put("secondHalf", earlier.get("secondHalf"));
        if (result.get("absences") instanceof AbsenceReport report && report.broadcast() == null
            && earlier.get("absences") instanceof Map<?, ?> earlierReport && earlierReport.get("broadcast") instanceof String channel) {
            result.put("absences", report.withBroadcast(channel));
        }

        if (!preMatch || earlier.get("generatedAt") == null || earlier.get("outcomes") == null) {
            return;
        }

        Map<String, Object> previous = new LinkedHashMap<>();
        previous.put("generatedAt", earlier.get("generatedAt"));
        previous.put("outcomes", earlier.get("outcomes"));
        result.put("previous", previous);
        MarketComparison moved = failOpen(() -> OddsMovement.apply(market, json.convertValue(earlier.get("market"), MarketComparison.class),
            OffsetDateTime.parse(String.valueOf(earlier.get("generatedAt")))), "odds movement", fixtureId);
        result.put("market", moved == null ? market : moved);
    }

    /**
     * V1'in ForecastResult'ıyla aynı alanlar ve sıra; burada null olanları generate doldurur (preMatchRefreshAt okumada hesaplanır, saklanmaz).
     *
     * @param match Maç
     * @param summary Özet
     * @param projection Projeksiyon
     * @param predictions Tahminler
     * @param absences Eksik oyuncu raporu (birleştirilmiş formlarla)
     * @param market Piyasa karşılaştırması
     * @param lineups Resmi ilk 11'ler
     * @return Tahmin
     */
    private Map<String, Object> result(MatchSummary match, LocalizedText summary, MatchProjection projection, List<Prediction> predictions,
                                       AbsenceReport absences, MarketComparison market, List<TeamLineup> lineups) {
        Map<String, Object> result = new LinkedHashMap<>();
        result.put("match", match);
        result.put("summary", summary);
        result.put("outcomes", projection.outcomes());
        result.put("stats", projection.stats());
        result.put("predictions", predictions);
        result.put("generatedAt", OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)));
        result.put("absences", absences);
        result.put("market", market);
        result.put("coaches", null);
        result.put("lineups", lineups.isEmpty() ? null : lineups);
        result.put("preMatchRefreshAt", null);
        result.put("weather", null);
        result.put("secondHalf", null);
        result.put("previous", null);
        result.put("version", null);
        result.put("lineupsAfterForecast", false);

        return result;
    }

    // Resmi 11 yalnızca maça preMatchMinutes kala ve maçtan en fazla 3 saat sonrasına kadar sorulur (öncesinde açıklanmaz).
    private List<TeamLineup> officialLineups(MatchSummary match) {
        Duration untilKickoff = Duration.between(OffsetDateTime.now(clock), match.kickoff());
        if (untilKickoff.compareTo(Duration.ofMinutes(Math.max(1, preMatchMinutes))) > 0 || untilKickoff.compareTo(Duration.ofHours(-3)) < 0) {
            return List.of();
        }

        List<TeamLineup> lineups = failOpen(() -> data.lineups(match.id()), "lineups", match.id());

        return lineups == null ? List.of() : lineups;
    }

    /**
     * Tahmin ve işlem kaydı (forecast_requests). Hata cevabı engellemez (fail-open): AI'a ödenen tahmin kullanıcıya yine döner.
     *
     * @param fixtureId Maç numarası
     * @param resultJson Tahmin JSON'u
     * @param initiatedBy İsteyen
     * @param kind İşlem türü (Generated / Refresh / SecondHalf)
     */
    private void save(int fixtureId, String resultJson, String initiatedBy, String kind) {
        try {
            publisher.publishForecast(resultJson, AI_PROVIDER, aiProperties.gemini().model(), request(initiatedBy, kind));
        } catch (RuntimeException ex) {
            LOG.warn("Forecast for fixture " + fixtureId + " could not be saved.", ex);
        }
        // Ana sayfa özeti yeni olasılıklarla yeniden oluşsun (FeaturedOutcomes; hata kendi içinde loglanır).
        featured.evict(fixtureId);
    }

    /**
     * Hazır tahminin görüntülenmesi kaydedilir (forecast_requests, View); hata cevabı engellemez.
     *
     * @param match Maç
     * @param initiatedBy İsteyen
     */
    private void viewed(MatchSummary match, String initiatedBy) {
        try {
            publisher.publishView(match.id(), match.kickoff(), request(initiatedBy, "View"));
        } catch (RuntimeException ex) {
            LOG.warn("Forecast view for fixture " + match.id() + " could not be recorded.", ex);
        }
    }

    private ForecastRequestInfo request(String initiatedBy, String kind) {
        String user = initiatedBy == null || initiatedBy.isBlank() ? "system" : initiatedBy.strip();

        return new ForecastRequestInfo(UUID.randomUUID(), user, OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)), kind);
    }

    private <T> List<T> teamData(Integer teamId, IntFunction<List<T>> load, String what, int fixtureId) {
        if (teamId == null) {
            return List.of();
        }

        List<T> list = failOpen(() -> load.apply(teamId), what, fixtureId);

        return list == null ? List.of() : new ArrayList<>(list);
    }

    private static <T> T failOpen(Supplier<T> load, String what, int fixtureId) {
        try {
            return load.get();
        } catch (RuntimeException ex) {
            LOG.warn("Optional data (" + what + ") for fixture " + fixtureId + " could not be loaded: " + ex.getMessage());

            return null;
        }
    }

    @SuppressWarnings("unchecked")
    private static Map<String, Object> asMap(Map<?, ?> map) {
        return (Map<String, Object>) map;
    }

    private static String cacheKey(int fixtureId) {
        return "forecast:" + fixtureId;
    }
}