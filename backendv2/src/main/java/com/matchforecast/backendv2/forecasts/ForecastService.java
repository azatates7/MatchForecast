package com.matchforecast.backendv2.forecasts;

import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Objects;
import java.util.Optional;
import java.util.UUID;
import java.util.function.IntFunction;
import java.util.function.Supplier;
import java.util.stream.Stream;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.config.ForecastProperties;
import com.matchforecast.backendv2.forecasts.absences.ScoreNews;
import com.matchforecast.backendv2.forecasts.engine.AbsenceImpact;
import com.matchforecast.backendv2.forecasts.engine.AiResponseParser;
import com.matchforecast.backendv2.forecasts.engine.CupRotations;
import com.matchforecast.backendv2.forecasts.engine.Derbies;
import com.matchforecast.backendv2.forecasts.engine.ForecastCalibration;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiScoreline;
import com.matchforecast.backendv2.forecasts.engine.ForecastModels.AiStatsResponse;
import com.matchforecast.backendv2.forecasts.engine.ForecastPrompt;
import com.matchforecast.backendv2.forecasts.engine.ForecastRanges;
import com.matchforecast.backendv2.forecasts.engine.ForecastVersions;
import com.matchforecast.backendv2.forecasts.engine.GoalBaseline;
import com.matchforecast.backendv2.forecasts.engine.HeadToHead;
import com.matchforecast.backendv2.forecasts.engine.InsightSide;
import com.matchforecast.backendv2.forecasts.engine.KeyPlayers;
import com.matchforecast.backendv2.forecasts.engine.LineupStrength;
import com.matchforecast.backendv2.forecasts.engine.MarketBlender;
import com.matchforecast.backendv2.forecasts.engine.MatchNotes;
import com.matchforecast.backendv2.forecasts.engine.MatchProjection;
import com.matchforecast.backendv2.forecasts.engine.OddsMovement;
import com.matchforecast.backendv2.forecasts.engine.OfficialSquad;
import com.matchforecast.backendv2.forecasts.engine.PlayerImpacts;
import com.matchforecast.backendv2.forecasts.engine.PredictionSelector;
import com.matchforecast.backendv2.forecasts.engine.ProjectionBuilder;
import com.matchforecast.backendv2.forecasts.engine.Qualification;
import com.matchforecast.backendv2.forecasts.engine.RecentXg;
import com.matchforecast.backendv2.forecasts.engine.ScorerChances;
import com.matchforecast.backendv2.forecasts.engine.SeasonStakes;
import com.matchforecast.backendv2.forecasts.engine.SecondHalfBuilder;
import com.matchforecast.backendv2.forecasts.engine.SecondHalfPrompt;
import com.matchforecast.backendv2.forecasts.engine.SecondLeg;
import com.matchforecast.backendv2.forecasts.engine.SetPieces;
import com.matchforecast.backendv2.models.common.forecast.StatMetric;
import com.matchforecast.backendv2.forecasts.engine.TeamForms;
import com.matchforecast.backendv2.forecasts.engine.VenueEffect;
import com.matchforecast.backendv2.geo.CityDistances;
import com.matchforecast.backendv2.matches.Coaches;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchDetails.MatchXg;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.matches.PlayerSeasonStats;
import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.messaging.ForecastPublisher;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.GoalTypes;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.TeamStakes;
import com.matchforecast.backendv2.models.common.forecast.MarketComparison;
import com.matchforecast.backendv2.models.common.forecast.Prediction;
import com.matchforecast.backendv2.models.common.forecast.PreviousForecast;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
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
import com.matchforecast.backendv2.referees.GoalTypePages;
import com.matchforecast.backendv2.referees.LineupPages;
import com.matchforecast.backendv2.referees.RefereePages;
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
 * 2. Hazır tahmin varsa o döner (önce v1 ile ortak önbellek, sonra forecasts tablosu: v1'in ya da v2'nin son ürettiği); AI çağrılmaz, görüntüleme kaydı yazılır.
 * 3. Yoksa maç kilitlenir, girdiler API-Football'dan toplanır, Gemini çağrılır, olasılıklar hesaplanır ve tahmin kaydedilir (RabbitMQ açıksa kuyruk, değilse doğrudan veritabanı).
 * Sonuç v1'in ForecastResult JSON'uyla aynı biçimdedir; v1 ekranları ve sonuçlandırma v2'nin ürettiği tahmini de okur.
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

    private static final int MAX_AI_GOALS = 9;
    private static final Log LOG = LogFactory.getLog(ForecastService.class);

    private final MatchProvider matches;
    private final MatchDataProvider data;
    private final ForecastReader reader;
    private final ForecastPublisher publisher;
    private final AiCalls ai;
    private final AiProperties aiProperties;
    private final ForecastProperties options;
    private final SquadValues squadValues;
    private final ForecastCache cache;
    private final ForecastLock locks;
    private final AbsenceReports absenceReports;
    private final FeaturedOutcomes featured;
    private final Coaches coaches;
    private final RefereeRecords refereeRecords;
    private final RefereePages refereePages;
    private final LineupPages lineupPages;
    private final GoalTypePages goalTypePages;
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
     * @param cache V1 ile ortak tahmin önbelleği
     * @param locks V1 ile ortak maç kilidi
     * @param absenceReports Eksik oyuncu raporları
     * @param featured Ana sayfa kart özetleri (tahmin yeniden üretilince silinir)
     * @param coaches Teknik direktörler
     * @param refereeRecords Hakemin bu sezonki maçları
     * @param refereePages TFF'nin hakem atamaları
     * @param lineupPages API-Football vermediyse TFF'nin resmi 11'leri
     * @param goalTypePages Süper Lig ve 1. Lig takımlarının gol türleri (TFF)
     * @param weather Başlama saatindeki hava
     * @param distances Şehirler arası mesafe (deplasman takımının yolu)
     * @param calibrations Geçmiş isabete göre olasılık düzeltmesi
     * @param json JSON eşleyici
     * @param clock Saat
     * @param preMatchMinutes Resmi 11 maça bu kadar dakika kala sorulmaya başlar
     */
    public ForecastService(MatchProvider matches, MatchDataProvider data, ForecastReader reader, ForecastPublisher publisher, AiCalls ai,
                           AiProperties aiProperties, ForecastProperties options, SquadValues squadValues, ForecastCache cache,
                           ForecastLock locks, AbsenceReports absenceReports, FeaturedOutcomes featured, Coaches coaches, RefereeRecords refereeRecords,
                           RefereePages refereePages, LineupPages lineupPages, GoalTypePages goalTypePages,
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
        this.locks = locks;
        this.absenceReports = absenceReports;
        this.featured = featured;
        this.coaches = coaches;
        this.refereeRecords = refereeRecords;
        this.refereePages = refereePages;
        this.lineupPages = lineupPages;
        this.goalTypePages = goalTypePages;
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
     * @return Tahmin; görüntüleyene göre filtrelenmemiş
     * @throws ForecastException Maç analize kapalıysa (409), AI cevabı okunamadıysa (502) ya da tahmin seçilemediyse
     */
    public ForecastResult forecast(MatchSummary match, String initiatedBy) {
        ensureOpen(match);

        Optional<ForecastResult> ready = ready(match.id());
        if (ready.isPresent()) {
            viewed(match, initiatedBy);

            return ready.get();
        }

        try (ForecastLock.Held held = locks.lock(match.id())) {
            // Kilit beklenirken başka bir istek aynı tahmini üretmiş olabilir.
            Optional<ForecastResult> generatedMeanwhile = cache.get(match.id());
            if (generatedMeanwhile.isPresent()) {
                viewed(match, initiatedBy);

                return generatedMeanwhile.get();
            }

            return generate(match, initiatedBy, false);
        }
    }

    /**
     * "Yeniden analiz et": hazır tahmin ve maçın önbellekteki girdileri kullanılmaz, günlük AI sınırına takılmaz; v1'deki GetForecastAsync (refresh + freshInputs).
     * Eksik oyuncu raporu yalnızca v2 araştırma yapabiliyorsa silinir; yoksa v1'in hazır raporu kullanılmaya devam eder.
     *
     * @param match Maç
     * @param initiatedBy İsteyen kullanıcı adı
     * @return Yeni tahmin; görüntüleyene göre filtrelenmemiş
     * @throws ForecastException Maç analize kapalıysa ya da tahmin üretilemediyse
     */
    public ForecastResult reanalyze(MatchSummary match, String initiatedBy) {
        try (ForecastLock.Held held = locks.lock(match.id())) {
            // Kilit alındıktan sonra silinir: aynı maçı o anda üreten başka bir istek silinen girdileri geri yazmasın.
            matches.evict(match.id());
            MatchSummary current = matches.getMatch(match.id()).orElse(match);
            ensureOpen(current);
            data.evictInputs(current);
            weather.evict(current);
            absenceReports.evict(current.id());

            return generate(current, initiatedBy, true);
        }
    }

    /**
     * Tahmini hazır olsa da yeniden üretir (gece işi, maç öncesi yenileme; v1'deki refresh). Görüntüleme kaydı yazılmaz, işlem kaydında isteyen iştir.
     *
     * @param match Güncel maç bilgisi
     * @param initiatedBy İşin adı ("scheduler", "scheduler:kullanıcı" ya da PRE_MATCH)
     * @return Tahmin
     * @throws ForecastException Maç analize kapalıysa ya da tahmin üretilemediyse
     */
    public ForecastResult regenerate(MatchSummary match, String initiatedBy) {
        ensureOpen(match);

        try (ForecastLock.Held held = locks.lock(match.id())) {
            return generate(match, initiatedBy, false);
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
        return stored(fixtureId).map(forecast -> forecast.absences() != null
            && AbsenceReport.READY.equals(forecast.absences().state())).orElse(false);
    }

    /**
     * Kayıtlı tahmin: önce v1 ile ortak önbellek, yoksa DB; v1'deki GetStoredForecastAsync. AI çağrılmaz.
     *
     * @param fixtureId Maç numarası
     * @return Tahmin; yoksa boş
     */
    public Optional<ForecastResult> stored(int fixtureId) {
        return cache.get(fixtureId).or(() -> reader.saved(fixtureId));
    }

    /**
     * İkinci yarı analizi (tahmindeki "secondHalf"); v1'deki GetSecondHalfAsync. Kurallar:
     * - Bir kez: maçın tahmininde zaten varsa olduğu gibi döner; yeniden üretilmez (kim isterse istesin).
     * - Yalnızca devre arasında (durum HT) üretilir. Önce: "devre arasında açılır"; sonra (2. yarı, bitmiş): üretilmediyse "yalnızca devre arasında üretilir" (409).
     * - Maç öncesi tahmin gerekir (başlangıç noktası): önbellekte ya da veritabanında yoksa 409; burada yeni maç analizi başlatılmaz.
     * - Girdi: güncel maç (devre arası skoru), ilk yarı istatistikleri ve olayları (alınamazsa onlarsız), maç öncesi tahmin.
     * - AI çağrısı SecondHalf olarak kaydedilir ve günlük AI sınırına takılmaz (maç başına tek çağrı, v1'deki gibi); sonuç tahminle birlikte önbelleğe ve veritabanına yazılır, işlem kaydı SecondHalf.
     * - Aynı maç için eşzamanlı istekler maç kilidiyle tek üretime iner (v1 ile ortak kilit).
     *
     * @param fixtureId Maç numarası
     * @param initiatedBy İsteyen
     * @return İkinci yarı analizini içeren tahmin; görüntüleyene göre filtrelenmemiş
     * @throws ForecastException Maç yoksa (404), devre arası değilse ya da maç öncesi tahmin yoksa (409), AI cevabı okunamadıysa (502)
     */
    public ForecastResult secondHalf(int fixtureId, String initiatedBy) {
        try (ForecastLock.Held held = locks.lock(fixtureId)) {
            Optional<ForecastResult> baseline = ready(fixtureId);
            if (baseline.isPresent() && baseline.get().secondHalf() != null) {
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
            ForecastResult result = baseline.get().withSecondHalf(
                SecondHalfBuilder.build(parsed, htHome, htAway, stats, options, OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL))));
            cache.putSecondHalf(result);
            save(fixtureId, json.writeValueAsString(result), initiatedBy, "SecondHalf");

            return result;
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
     * Kayıtlı (maç öncesi) analiz herkese açık mı: maç bitti ya da 60. dakika geçti; v1'deki IsSavedPublic.
     *
     * @param match Maç
     * @param now Şimdi
     * @return Açıksa true
     */
    public static boolean isSavedPublic(MatchSummary match, OffsetDateTime now) {
        String reason = closedReason(match, now);

        return CLOSED_FINISHED.equals(reason) || CLOSED_LATE.equals(reason);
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
            case CLOSED_LATE -> Lang.t("Maç 60. dakikayı geçti; yeni analiz yapılmaz.",
                "The match is past the 60th minute; it is not analysed again.");
            default -> Lang.t("Bu maç bitti; biten maçlar için yeni analiz yapılmaz.",
                "This match has finished; finished matches are not analysed again.");
        };

        throw new ForecastException(HttpStatus.CONFLICT, detail);
    }

    /**
     * Hazır tahmin (stored) ve kadro değerleri (v1'deki WithSquadValues).
     *
     * @param fixtureId Maç numarası
     * @return Tahmin; yoksa boş
     */
    private Optional<ForecastResult> ready(int fixtureId) {
        return stored(fixtureId).map(saved -> saved.match() == null ? saved
            : squadValues.apply(saved, saved.match().homeTeam(), saved.match().awayTeam()));
    }

    /**
     * Yeni tahmin üretir; v1'deki GenerateAsync ile aynı adımlar ve sıra.
     *
     * @param fixture Maç
     * @param initiatedBy İsteyen
     * @param skipDailyLimit "Yeniden analiz et" günlük AI sınırına takılmaz
     * @return Tahmin
     */
    private ForecastResult generate(MatchSummary fixture, String initiatedBy, boolean skipDailyLimit) {
        // Günlük AI sınırı dolduysa eksik oyuncu araması (ücretli) da yapılmaz.
        if (!skipDailyLimit) {
            ai.ensureDailyLimit();
        }

        // Türkiye lig ve kupa maçlarında hakem TFF'nin atamasıdır: araştırma, hakem özeti ve prompt bu adı kullanır.
        RefereePages.Officials officials = refereePages.find(fixture);
        MatchSummary match = officials == null ? fixture : fixture.withReferee(officials.referee(), RefereePages.COUNTRY);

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
        AbsenceReport absences = OfficialSquad.reconcile(RefereePages.withOfficials(absenceReports.get(match), officials), lineups);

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
        // Maçın ortamı: tarafsız saha ve seyircisiz maçta ev sahibi avantajı, derbide kart, aradaki maçlar.
        MatchNotes.Setting setting = new MatchNotes.Setting(Derbies.isDerby(match.homeTeamId(), match.awayTeamId()),
            VenueEffect.isNeutral(match, homeRecent), Boolean.TRUE.equals(absences.closedDoors()), meetings(match));
        // Eksikler ve resmi 11: hücum etkisi takımın kendi golüne, kaleci / savunma eksiği rakibin golüne.
        GoalBaseline baseline = baseline(match, homeRecent, awayRecent, standings, setting);
        // İki maçlı UEFA eşleşmesinin rövanşında ilk maçta geride kalan takım daha çok gol atar.
        TeamRecentMatch firstLeg = TeamForms.firstLeg(match, homeRecent);
        SecondLeg.Factors secondLeg = SecondLeg.factors(match, firstLeg, homeNext, options.secondLegWeight());
        baseline = baseline == null ? null : baseline.withSecondLeg(secondLeg.home(), secondLeg.away());
        // Şampiyonluğu garantileyen takım daha çok gol yer; diğer durumlar yalnızca gösterilir.
        List<TeamStakes> stakes = SeasonStakes.of(match, standings);
        baseline = baseline == null ? null : baseline.withChampion(SeasonStakes.concedeFactor(stakes, match.awayTeam(), match.leagueId()),
            SeasonStakes.concedeFactor(stakes, match.homeTeam(), match.leagueId()));
        baseline = baseline == null ? null : baseline.withAbsences(
            attackFactor(match.homeTeam(), absences, lineups, homePlayers) * concedeFactor(match.awayTeam(), absences, lineups, awayPlayers),
            attackFactor(match.awayTeam(), absences, lineups, awayPlayers) * concedeFactor(match.homeTeam(), absences, lineups, homePlayers));
        // Modelin değeri veriye dayalı beklentiden en fazla bu kadar sapar (kupa hesabı daha kaba, payı daha geniş).
        double maxDeviation = baseline != null && GoalBaseline.CUP.equals(baseline.source()) ? options.goalBaselineCupMaxDeviation()
            : options.goalBaselineMaxDeviation();
        List<String> notes = MatchNotes.build(match,
            new MatchNotes.Side(match.homeTeam(), homeRecent, homePlayers, coachRecord(match, match.homeTeam(), match.homeTeamId())),
            new MatchNotes.Side(match.awayTeam(), awayRecent, awayPlayers, coachRecord(match, match.awayTeam(), match.awayTeamId())),
            absences.players(), awayTripKm(match, homeRecent, awayRecent), setting);
        String userPrompt = ForecastPrompt.buildUser(match, forms, lineups, absences,
            new ForecastPrompt.Context(conditions, refereeRecord, baseline, maxDeviation, options.statsMaxDeviation(), notes));
        AiCompletion completion = ai.complete(match.id(), PURPOSE, ForecastPrompt.SYSTEM, userPrompt, skipDailyLimit);
        AiStatsResponse response = AiResponseParser.parse(completion.text());
        AiScoreline ownScore = response.score();
        if (baseline != null) {
            response = baseline.anchor(response, maxDeviation, options.statsMaxDeviation());
        }

        MatchProjection modelProjection = ProjectionBuilder.build(response, options);
        // Gol beklentisi piyasayla küçük ağırlıkla karıştırılır, ilk yarı 1/X/2 harmanlanır (tahmin seçiminden önce); oran yoksa model olduğu gibi kalır.
        AiStatsResponse blended = MarketBlender.blendGoals(response, odds, options.resultMarketWeight(), options.dixonColesRho());
        MatchProjection projection = MarketBlender.blendFirstHalf(blended == response ? modelProjection : ProjectionBuilder.build(blended, options), odds,
            options.marketWeight());
        // Kupada turu geçme olasılığı (uzatma ve penaltılar dahil); yalnızca turu belirleyen maçta.
        if (Qualification.decides(match, firstLeg, homeNext)) {
            int lead = firstLeg == null || firstLeg.goalsFor() == null || firstLeg.goalsAgainst() == null ? 0 : firstLeg.goalsFor() - firstLeg.goalsAgainst();
            projection = projection.withOutcomes(Qualification.apply(projection.outcomes(), Qualification.home(
                projection.lambdas().get(StatMetric.HomeGoals), projection.lambdas().get(StatMetric.AwayGoals), options.dixonColesRho(), lead)));
        }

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
        InsightInputs inputs = new InsightInputs(
            side(match.homeTeam(), match.homeTeamId(), projection.lambdas().get(StatMetric.HomeGoals), homePlayers, lineups, homeRecent, homeNext, forms,
                absences),
            side(match.awayTeam(), match.awayTeamId(), projection.lambdas().get(StatMetric.AwayGoals), awayPlayers, lineups, awayRecent, awayNext, forms,
                absences),
            absences.players(), stakes, setting.derby(), baseline == null ? null : baseline.source(), lineups.size() >= 2);
        List<AiScore> aiScores = aiScores(ownScore, absences);
        MatchInsights insights = failOpen(() -> insights(match, inputs, aiScores), "insights", match.id());
        // PreMatchRefreshAt okunurken hesaplanır, saklanmaz; ikinci yarı ve önceki tahmin keepEarlier'da eklenir.
        ForecastResult result = keepEarlier(new ForecastResult(match, LocalizedText.of(response.summary(), response.summaryEn()), projection.outcomes(),
            projection.stats(), predictions, OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)), absences.withForm(forms), market,
            failOpen(() -> coaches.resolve(match, lineups), "coaches", match.id()), lineups.isEmpty() ? null : lineups, null, conditions, null, null,
            ForecastVersions.of(calibrated, baseline != null), false, insights), preMatch);
        cache.put(result);
        // Maç öncesi yenileme mevcut tahmini ezer ve yeni tahmin sayılmaz.
        save(match.id(), json.writeValueAsString(result), initiatedBy, preMatch ? "Refresh" : "Generated");

        return result;
    }

    /**
     * Ek bilgilerin girdileri.
     *
     * @param home Ev sahibi
     * @param away Deplasman takımı
     * @param absences Eksik oyuncular (iki takım)
     * @param stakes Maçın önemi
     * @param derby Büyük rekabet mi
     * @param source Veriye dayalı beklentinin kaynağı; yoksa null
     * @param officialLineups İki takımın resmi 11'i açıklandı mı
     */
    private record InsightInputs(InsightSide home, InsightSide away, List<TeamAbsence> absences, List<TeamStakes> stakes, boolean derby, String source,
                                 boolean officialLineups) {
    }

    // Tahminin yanındaki ek bilgiler; olasılıkları değiştirmez. Alınamazsa tahmin onsuz döner.
    private MatchInsights insights(MatchSummary match, InsightInputs in, List<AiScore> aiScores) {
        // Son maçların istatistiği xG için alındı; önbellekten okunur.
        IntFunction<MatchXg> stats = id -> failOpen(() -> data.matchXg(id), "set pieces", match.id());

        return new MatchInsights(ScorerChances.top(in.home(), in.away(), in.absences()),
            PlayerImpacts.of(in.home(), in.away(), in.absences(), options.absenceWeight(), options.dixonColesRho()), aiScores,
            CupRotations.of(match, in.home(), in.away(), in.derby()), in.stakes(),
            Stream.of(in.home(), in.away()).map(side -> SetPieces.of(side, match.kickoff(), stats, goalTypes(match, side))).filter(Objects::nonNull).toList(),
            ForecastRanges.of(in.home().goals(), in.away().goals(), options.dixonColesRho(), in.source(), in.officialLineups()));
    }

    private GoalTypes goalTypes(MatchSummary match, InsightSide side) {
        TeamRecentMatch last = RecentForms.lastLeagueMatch(side.recent(), match.kickoff());

        return last == null ? null : failOpen(() -> goalTypePages.find(side.team(), last.leagueId()), "goal types", match.id());
    }

    private static InsightSide side(String team, Integer teamId, double goals, List<PlayerSeasonStats> players, List<TeamLineup> lineups,
                                    List<TeamRecentMatch> recent, List<TeamNextMatch> next, List<TeamForm> forms, AbsenceReport absences) {
        TeamLineup lineup = lineups.stream().filter(l -> team.equals(l.team())).findFirst().orElse(null);
        Integer rested = null;
        if (ScorerChances.starters(lineup) != null && !players.isEmpty()) {
            rested = forms.stream().filter(f -> team.equals(f.team()) && f.restedRegulars() != null).findFirst().map(f -> f.restedRegulars().size()).orElse(0);
        }

        List<String> probable = null;
        TeamForm form = forms.stream().filter(f -> team.equals(f.team())).findFirst().orElse(null);
        if (rested == null && form != null && absences.lineups() != null) {
            probable = KeyPlayers.rested(form, absences.lineups().stream().filter(l -> team.equals(l.team())).findFirst().orElse(null), TeamLineup.PROBABLE,
                absences.players().stream().filter(p -> team.equals(p.team())).toList());
        }

        return new InsightSide(team, teamId, goals, players, lineup, recent, next, rested, probable == null ? null : probable.size());
    }

    // Gemini'nin skoru asıl tahminin cevabından, diğer modellerinki basından (kaynağıyla).
    private static List<AiScore> aiScores(AiScoreline own, AbsenceReport absences) {
        boolean usable = own != null && isGoals(own.home()) && isGoals(own.away());
        List<AiScore> asked = usable ? List.of(new AiScore(AiScore.GEMINI, own.home(), own.away())) : List.of();

        return ScoreNews.merge(asked, absences == null || absences.aiScores() == null ? List.of() : absences.aiScores());
    }

    private static boolean isGoals(Integer goals) {
        return goals != null && goals >= 0 && goals <= MAX_AI_GOALS;
    }

    /**
     * Veriye dayalı beklenti: sezon verisinden (son maç ağırlığı, xG, Elo, korner / kart), alınamazsa puan durumundan.
     * Tarafsız saha ev sahibi avantajını kaldırır, seyircisiz maç azaltır; aradaki maçlar ve derbi de beklentiye işlenir.
     *
     * @param match Maç
     * @param homeRecent Ev sahibinin oynanmış maçları
     * @param awayRecent Deplasman takımının oynanmış maçları
     * @param standings Puan durumu; yoksa null
     * @param setting Maçın ortamı
     * @return Beklenti; kapalıysa ya da veri yetersizse null
     */
    private GoalBaseline baseline(MatchSummary match, List<TeamRecentMatch> homeRecent, List<TeamRecentMatch> awayRecent, LeagueStandings standings,
                                  MatchNotes.Setting setting) {
        if (!options.goalBaseline()) {
            return null;
        }

        GoalBaseline baseline = options.seasonRatings()
            ? failOpen(() -> SeasonRatingsLoader.load(data, match, homeRecent, awayRecent, options), "season ratings", match.id())
            : null;
        if (baseline == null) {
            baseline = GoalBaseline.from(standings, match, options);
        }

        if (baseline == null) {
            return null;
        }

        if (setting.neutral()) {
            baseline = baseline.withHomeAdvantage(0, "tarafsız saha: ev sahibi avantajı çıkarıldı");
        } else if (setting.closedDoors()) {
            baseline = baseline.withHomeAdvantage(VenueEffect.CLOSED_DOORS_SHARE, "seyircisiz maç: ev sahibi avantajı azaltıldı");
        }

        baseline = baseline.withHeadToHead(HeadToHead.factor(setting.meetings(), match, options.headToHeadWeight()));

        return setting.derby() ? baseline.withDerby(options.derbyCardFactor()) : baseline;
    }

    // İki takımın aradaki maçları, ev sahibinin gözünden; alınamazsa boş.
    private List<TeamRecentMatch> meetings(MatchSummary match) {
        if (match.homeTeamId() == null || match.awayTeamId() == null) {
            return List.of();
        }

        List<TeamRecentMatch> meetings = failOpen(() -> data.headToHead(match.homeTeamId(), match.awayTeamId()), "head to head", match.id());

        return meetings == null ? List.of() : meetings;
    }

    // Resmi 11 açıklandıysa 11'in gücü, açıklanmadıysa kesin eksiklerin payı.
    private double attackFactor(String team, AbsenceReport absences, List<TeamLineup> lineups, List<PlayerSeasonStats> players) {
        Double lineup = options.lineupWeight() > 0 ? LineupStrength.factor(lineup(lineups, team), players, options.lineupWeight()) : null;

        return lineup != null ? lineup : AbsenceImpact.goalFactor(absences.players(), team, options.absenceWeight());
    }

    // Takımın kaleci ve savunma eksikleri: rakibinin gol beklentisinin çarpanı.
    private double concedeFactor(String team, AbsenceReport absences, List<TeamLineup> lineups, List<PlayerSeasonStats> players) {
        return AbsenceImpact.opponentFactor(absences.players(), team, options.keeperAbsenceWeight(), options.defenceAbsenceWeight(),
            LineupStrength.keeperRested(lineup(lineups, team), players));
    }

    private static TeamLineup lineup(List<TeamLineup> lineups, String team) {
        return lineups.stream().filter(l -> l.team().equals(team)).findFirst().orElse(null);
    }

    private List<PlayerSeasonStats> players(MatchSummary match, Integer teamId) {
        if (match.season() == null) {
            return List.of();
        }

        return teamData(teamId, id -> data.playerSeasonStats(id, match.season()), "player stats", match.id());
    }

    private Coaches.CoachRecord coachRecord(MatchSummary match, String team, Integer teamId) {
        return failOpen(() -> coaches.record(match, team, teamId), "coach record", match.id());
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
            List<String> rested = KeyPlayers.rested(enriched, lineup, TeamLineup.OFFICIAL,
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
     * @param result Yeni tahmin
     * @param preMatch Maç öncesi yenileme mi
     * @return Taşınanları eklenmiş tahmin
     */
    private ForecastResult keepEarlier(ForecastResult result, boolean preMatch) {
        int fixtureId = result.match().id();
        Optional<ForecastResult> stored = failOpen(() -> stored(fixtureId), "earlier forecast", fixtureId);
        if (stored == null || stored.isEmpty()) {
            return result;
        }

        ForecastResult earlier = stored.get();
        ForecastResult kept = result.withSecondHalf(earlier.secondHalf());
        if (kept.absences().broadcast() == null && earlier.absences() != null && earlier.absences().broadcast() != null) {
            kept = kept.withAbsences(kept.absences().withBroadcast(earlier.absences().broadcast()));
        }

        if (!preMatch || earlier.generatedAt() == null || earlier.outcomes() == null) {
            return kept;
        }

        MarketComparison moved = failOpen(() -> OddsMovement.apply(result.market(), earlier.market(), earlier.generatedAt()), "odds movement", fixtureId);

        return kept.withPrevious(new PreviousForecast(earlier.generatedAt(), earlier.outcomes())).withMarket(moved == null ? result.market() : moved);
    }

    // Resmi 11 yalnızca maça preMatchMinutes kala ve maçtan en fazla 3 saat sonrasına kadar sorulur (öncesinde açıklanmaz).
    private List<TeamLineup> officialLineups(MatchSummary match) {
        Duration untilKickoff = Duration.between(OffsetDateTime.now(clock), match.kickoff());
        if (untilKickoff.compareTo(Duration.ofMinutes(Math.max(1, preMatchMinutes))) > 0 || untilKickoff.compareTo(Duration.ofHours(-3)) < 0) {
            return List.of();
        }

        List<TeamLineup> lineups = failOpen(() -> data.lineups(match.id()), "lineups", match.id());

        return lineupPages.complete(match, lineups == null ? List.of() : lineups);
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
}