package com.matchforecast.backendv2.accuracy;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.forecasts.ForecastSettlement;
import com.matchforecast.backendv2.forecasts.engine.AbsenceReport;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.TeamNames;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Tahmin isabet raporu: forecasts + match_results satırlarından (saf fonksiyon, veritabanına erişmez); v1'deki AccuracyReportBuilder ile aynı kurallar ve gövde.
 * - Tahmin JSON'unun yalnızca gereken alanları okunur; eski kayıtlar ve alan eklemeleri raporu bozmaz.
 * - Maç başladıktan sonra üretilmiş tahminler (canlıyken yenilenmiş) sonucu bilerek üretilmiş sayılabileceği için dışarıda kalır.
 * - Güveni %50'nin altındaki seçenekler isabet hesabına girmez.
 * Yuvarlama v1 ile aynı (yarımda çifte).
 */
public final class AccuracyReport {

    public static final int RECENT_COUNT = 30;
    public static final String LEGACY_VERSION = "legacy";
    private static final int MIN_PICK_CONFIDENCE = 50;
    private static final JsonMapper JSON = JsonMapper.builder().build();
    private static final Set<String> VOID_STATUSES = Set.of("PST", "CANC", "ABD", "AWD", "WO");
    private static final int[][] BUCKETS = {{50, 59}, {60, 69}, {70, 79}, {80, 89}, {90, 100}};

    private static final Map<String, Label> MARKET_LABELS = new LinkedHashMap<>();
    private static final Map<String, Label> SOURCE_LABELS = new LinkedHashMap<>();

    static {
        MARKET_LABELS.put("Match Winner", new Label("Maç sonucu", "Match result"));
        MARKET_LABELS.put("Double Chance", new Label("Çifte şans", "Double chance"));
        MARKET_LABELS.put("Goals Over/Under", new Label("Toplam gol alt/üst", "Total goals over/under"));
        MARKET_LABELS.put("Both Teams Score", new Label("Karşılıklı gol", "Both teams to score"));
        MARKET_LABELS.put("First Half Winner", new Label("İlk yarı sonucu", "First-half result"));
        MARKET_LABELS.put("Goals Over/Under First Half", new Label("İlk yarı gol alt/üst", "First-half goals over/under"));
        MARKET_LABELS.put("Goals Over/Under Second Half", new Label("İkinci yarı gol alt/üst", "Second-half goals over/under"));
        MARKET_LABELS.put("Home Team Goals", new Label("Ev sahibi gol", "Home team goals"));
        MARKET_LABELS.put("Away Team Goals", new Label("Deplasman gol", "Away team goals"));
        MARKET_LABELS.put("Yellow Cards Over/Under", new Label("Sarı kart alt/üst", "Yellow cards over/under"));
        SOURCE_LABELS.put("result", new Label("Maç sonucu (1X2)", "Match result (1X2)"));
        SOURCE_LABELS.put("over25", new Label("2,5 üst", "Over 2.5"));
        SOURCE_LABELS.put("bttsYes", new Label("Karşılıklı gol var", "Both teams to score"));
    }

    private AccuracyReport() {
    }

    // ---------- Girdiler ----------

    /**
     * forecasts satırının gereken alanları.
     *
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı
     * @param league Lig
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman
     * @param generatedAt Tahminin üretildiği an
     * @param resultJson Tahmin JSON'u
     */
    public record Forecast(int fixtureId, OffsetDateTime kickoff, String league, String homeTeam, String awayTeam, OffsetDateTime generatedAt,
                           String resultJson) {
    }

    /**
     * match_results satırı.
     *
     * @param status Maç durumu (FT, PST...)
     * @param result Skorlar ve sarı kartlar
     */
    public record MatchResult(String status, ForecastSettlement.Result result) {
    }

    // ---------- Çıktı (v1'deki AccuracyReportResponse ile aynı alanlar) ----------

    /**
     * @param tr Türkçe
     * @param en İngilizce
     */
    public record Label(String tr, String en) {
    }

    /**
     * @param from Dönemin ilk günü
     * @param to Dönemin son günü
     * @param totals Toplamlar
     * @param calibration Güven aralıklarına göre isabet
     * @param markets Tahmin türüne göre (çoktan aza)
     * @param byAbsences Eksik oyuncu raporlu / raporsuz tahminler
     * @param recent Son değerlendirilen maçlar (en yeni önce)
     * @param daily Gün gün seçilmiş tahmin isabeti
     * @param sources Model / piyasa / harman Brier karşılaştırması
     * @param versions Tahmin sürümüne göre
     */
    public record Report(LocalDate from, LocalDate to, Totals totals, List<Bucket> calibration, List<Market> markets, List<Group> byAbsences,
                         List<Match> recent, List<Day> daily, List<Source> sources, List<Version> versions) {
    }

    /**
     * @param forecasts Dönemdeki tahmin
     * @param evaluated Değerlendirilen
     * @param pending Sonucu bekleyen
     * @param voided Ertelenen / iptal (JSON'da "void")
     * @param excluded Dışarıda kalan (maç başladıktan sonra üretilmiş ya da okunamayan)
     * @param resultHits Maç sonucu tutan
     * @param resultAccuracy Maç sonucu isabeti (%)
     * @param brierScore Ortalama Brier
     * @param picks Seçilmiş tahmin
     * @param pickHits Tutan
     * @param pickHitRate Seçilmiş tahmin isabeti (%)
     * @param averageConfidence Ortalama güven
     * @param unsettledPicks Karar verilemeyen
     */
    public record Totals(int forecasts, int evaluated, int pending, @JsonProperty("void") int voided, int excluded,
                         int resultHits, Double resultAccuracy, Double brierScore, int picks, int pickHits, Double pickHitRate, Double averageConfidence,
                         int unsettledPicks) {
    }

    /**
     * @param from Aralık başı
     * @param to Aralık sonu
     * @param picks Tahmin
     * @param hits Tutan
     * @param hitRate İsabet (%)
     * @param averageConfidence Ortalama güven
     */
    public record Bucket(int from, int to, int picks, int hits, Double hitRate, Double averageConfidence) {
    }

    /**
     * @param market Tür (Match Winner...)
     * @param label Ekrandaki ad
     * @param picks Tahmin
     * @param hits Tutan
     * @param hitRate İsabet (%)
     * @param averageConfidence Ortalama güven
     * @param brier Ortalama Brier
     */
    public record Market(String market, Label label, int picks, int hits, Double hitRate, Double averageConfidence, Double brier) {
    }

    /**
     * @param key WithAbsences / WithoutAbsences
     * @param matches Maç
     * @param resultHits Maç sonucu tutan
     * @param resultAccuracy Maç sonucu isabeti
     * @param picks Seçilmiş tahmin
     * @param pickHits Tutan
     * @param pickHitRate İsabet
     */
    public record Group(String key, int matches, int resultHits, Double resultAccuracy, int picks, int pickHits, Double pickHitRate) {
    }

    /**
     * @param fixtureId Maç numarası
     * @param kickoff Başlama zamanı (İstanbul)
     * @param league Lig
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman
     * @param score Maç skoru ("2-1")
     * @param halfTimeScore İlk yarı skoru; yoksa null
     * @param predictedResult En olası sonuç (Home / Draw / Away)
     * @param predictedProbability Olasılığı
     * @param resultHit Tuttu mu
     * @param picks Seçilmiş tahmin
     * @param pickHits Tutan
     * @param hadAbsences Eksik oyuncu raporuyla üretilmiş mi
     * @param topPick Öne çıkan (ilk sıradaki) tahmin ve sonucu; sonucu belirlenemiyorsa null
     */
    public record Match(int fixtureId, OffsetDateTime kickoff, String league, String homeTeam, String awayTeam, String score, String halfTimeScore,
                        String predictedResult, int predictedProbability, boolean resultHit, int picks, int pickHits, boolean hadAbsences,
                        TopPick topPick) {
    }

    /**
     * Maçın öne çıkan tahmini ve sonucu; v1'deki AccuracyTopPick.
     *
     * @param label Tahminin adı ("2,5 gol üstü")
     * @param confidence Güven (%)
     * @param hit Tuttu mu
     */
    public record TopPick(Label label, int confidence, boolean hit) {
    }

    /**
     * @param date Gün
     * @param picks Seçilmiş tahmin
     * @param hits Tutan
     * @param hitRate İsabet; az örnekte null olabilir
     */
    public record Day(LocalDate date, int picks, int hits, Double hitRate) {
    }

    /**
     * @param key result / over25 / bttsYes
     * @param label Ekrandaki ad
     * @param matches Maç
     * @param model Model Brier
     * @param market Piyasa Brier
     * @param blended Harman Brier
     */
    public record Source(String key, Label label, int matches, double model, double market, double blended) {
    }

    /**
     * @param version Tahmin sürümü
     * @param matches Maç
     * @param picks Seçilmiş tahmin
     * @param hits Tutan
     * @param hitRate İsabet
     * @param averageConfidence Ortalama güven
     * @param brier Ortalama Brier
     */
    public record Version(String version, int matches, int picks, int hits, Double hitRate, Double averageConfidence, Double brier) {
    }

    // ---------- Hesap ----------

    private record Pick(String market, int confidence, boolean hit, int rawConfidence) {

        double brier() {
            return Math.pow(confidence / 100.0 - (hit ? 1 : 0), 2);
        }
    }

    private record Briers(double model, double market, double blended) {
    }

    private record Evaluated(Forecast forecast, ForecastSettlement.Result result, String predicted, int predictedProbability, boolean resultHit,
                             double brier, List<Pick> picks, int unsettled, boolean hadAbsences, String version, Map<String, Briers> sources,
                             TopPick topPick) {
    }

    /**
     * Sonucu belli, seçilmiş bir tahmin (kalibrasyon girdisi).
     *
     * @param market Tahmin türü
     * @param rawConfidence Kalibrasyondan önceki olasılık (eski kayıtlarda gösterilen güven)
     * @param hit Tuttu mu
     */
    public record SettledPick(String market, int rawConfidence, boolean hit) {
    }

    /**
     * Değerlendirilebilen maçların seçilmiş tahminleri ve sonuçları; rapordaki kurallarla aynı (ertelenen, maç başladıktan sonra üretilen ve karar verilemeyen dışarıda).
     *
     * @param forecasts Tahminler
     * @param results Maç sonuçları (fikstür numarasına göre)
     * @return Seçilmiş tahminler
     */
    public static List<SettledPick> settledPicks(List<Forecast> forecasts, Map<Integer, MatchResult> results) {
        List<SettledPick> picks = new ArrayList<>();
        for (Forecast forecast : forecasts) {
            MatchResult result = results.get(forecast.fixtureId());
            Map<?, ?> stored = result == null || isVoid(result) ? null : evaluable(forecast);
            if (stored != null) {
                evaluate(forecast, result.result(), stored).picks()
                    .forEach(pick -> picks.add(new SettledPick(pick.market(), pick.rawConfidence(), pick.hit())));
            }
        }

        return picks;
    }

    // Maç başlamadan üretilmiş ve okunabilen tahminin JSON'u; değerlendirilemiyorsa null.
    private static Map<?, ?> evaluable(Forecast forecast) {
        Map<?, ?> stored = forecast.generatedAt().isAfter(forecast.kickoff()) ? null : read(forecast.resultJson());

        return stored != null && stored.get("outcomes") instanceof Map<?, ?> ? stored : null;
    }

    /**
     * @param forecasts Dönemin tahminleri
     * @param results Maç sonuçları (fikstür numarasına göre)
     * @param from Dönemin ilk günü
     * @param to Dönemin son günü
     * @param recentCount Recent listesinin uzunluğu (yönetim raporu 30; ana sayfanın sayfalı listesi dönemin bütün maçlarını ister)
     * @return Rapor
     */
    public static Report build(List<Forecast> forecasts, Map<Integer, MatchResult> results, LocalDate from, LocalDate to, int recentCount) {
        int pending = 0;
        int voided = 0;
        int excluded = 0;
        List<Evaluated> evaluated = new ArrayList<>();
        for (Forecast f : forecasts) {
            MatchResult r = results.get(f.fixtureId());
            if (r == null) {
                pending++;
                continue;
            }

            if (isVoid(r)) {
                voided++;
                continue;
            }

            Map<?, ?> stored = evaluable(f);
            if (stored == null) {
                excluded++;
                continue;
            }

            evaluated.add(evaluate(f, r.result(), stored));
        }

        List<Pick> picks = evaluated.stream().flatMap(e -> e.picks().stream()).toList();
        int resultHits = (int) evaluated.stream().filter(Evaluated::resultHit).count();
        int pickHits = hits(picks);
        Totals totals = new Totals(forecasts.size(), evaluated.size(), pending, voided, excluded, resultHits, rate(resultHits, evaluated.size()),
            evaluated.isEmpty() ? null : round(evaluated.stream().mapToDouble(Evaluated::brier).average().orElse(0), 3),
            picks.size(), pickHits, rate(pickHits, picks.size()), averageConfidence(picks), evaluated.stream().mapToInt(Evaluated::unsettled).sum());

        List<Bucket> calibration = new ArrayList<>();
        for (int[] bucket : BUCKETS) {
            List<Pick> list = picks.stream().filter(p -> p.confidence() >= bucket[0] && p.confidence() <= bucket[1]).toList();
            if (!list.isEmpty()) {
                calibration.add(new Bucket(bucket[0], bucket[1], list.size(), hits(list), rate(hits(list), list.size()), averageConfidence(list)));
            }
        }

        Map<String, List<Pick>> byMarket = new LinkedHashMap<>();
        picks.forEach(p -> byMarket.computeIfAbsent(p.market(), key -> new ArrayList<>()).add(p));
        List<Market> markets = byMarket.entrySet().stream()
            .map(e -> new Market(e.getKey(), MARKET_LABELS.getOrDefault(e.getKey(), new Label(e.getKey(), e.getKey())), e.getValue().size(),
                hits(e.getValue()), rate(hits(e.getValue()), e.getValue().size()), averageConfidence(e.getValue()), averageBrier(e.getValue())))
            .sorted(Comparator.comparingInt(Market::picks).reversed())
            .toList();

        // Model / piyasa / harman: yalnızca üçü de kayıtlı maçlar, aynı maçlarda karşılaştırılır.
        List<Source> sources = new ArrayList<>();
        SOURCE_LABELS.forEach((key, label) -> {
            List<Briers> list = evaluated.stream().map(e -> e.sources().get(key)).filter(b -> b != null).toList();
            if (!list.isEmpty()) {
                sources.add(new Source(key, label, list.size(), round(list.stream().mapToDouble(Briers::model).average().orElse(0), 3),
                    round(list.stream().mapToDouble(Briers::market).average().orElse(0), 3),
                    round(list.stream().mapToDouble(Briers::blended).average().orElse(0), 3)));
            }
        });

        Map<String, List<Evaluated>> byVersion = new LinkedHashMap<>();
        evaluated.forEach(e -> byVersion.computeIfAbsent(e.version(), key -> new ArrayList<>()).add(e));
        List<Version> versions = byVersion.entrySet().stream()
            .map(e -> {
                List<Pick> versionPicks = e.getValue().stream().flatMap(x -> x.picks().stream()).toList();

                return new Version(e.getKey(), e.getValue().size(), versionPicks.size(), hits(versionPicks), rate(hits(versionPicks), versionPicks.size()),
                    averageConfidence(versionPicks), averageBrier(versionPicks));
            })
            .sorted(Comparator.comparingInt(Version::matches).reversed())
            .toList();

        List<Group> byAbsences = List.of(group("WithAbsences", evaluated, true), group("WithoutAbsences", evaluated, false));

        // Sıra: başlama saati, aynı saatte fikstür numarası (azalan); sayfalamanın kararlı olması için ikinci anahtar gerekir.
        List<Match> recent = evaluated.stream()
            .sorted(Comparator.comparing((Evaluated e) -> e.forecast().kickoff()).reversed()
                .thenComparing(Comparator.comparingInt((Evaluated e) -> e.forecast().fixtureId()).reversed()))
            .limit(recentCount)
            .map(AccuracyReport::match)
            .toList();

        Map<LocalDate, List<Evaluated>> byDay = new LinkedHashMap<>();
        evaluated.forEach(e -> byDay.computeIfAbsent(istanbulDate(e.forecast().kickoff()), key -> new ArrayList<>()).add(e));
        List<Day> daily = byDay.entrySet().stream()
            .sorted(Map.Entry.comparingByKey())
            .map(e -> {
                List<Pick> dayPicks = e.getValue().stream().flatMap(x -> x.picks().stream()).toList();

                return new Day(e.getKey(), dayPicks.size(), hits(dayPicks), rate(hits(dayPicks), dayPicks.size()));
            })
            .toList();

        return new Report(from, to, totals, calibration, markets, byAbsences, recent, daily, sources, versions);
    }

    /**
     * @param r Maç sonucu
     * @return Ertelenmiş / iptal / hükmen ya da skoru yoksa true (değerlendirilmez)
     */
    static boolean isVoid(MatchResult r) {
        return (r.status() != null && VOID_STATUSES.contains(r.status().toUpperCase(Locale.ROOT)))
            || r.result().homeGoals() == null || r.result().awayGoals() == null;
    }

    private static Evaluated evaluate(Forecast f, ForecastSettlement.Result r, Map<?, ?> stored) {
        Map<?, ?> o = (Map<?, ?>) stored.get("outcomes");
        int home = number(o.get("home"));
        int draw = number(o.get("draw"));
        int away = number(o.get("away"));
        int h = r.homeGoals();
        int a = r.awayGoals();
        String actual = h > a ? "Home" : h == a ? "Draw" : "Away";

        // En yüksek olasılık; eşitlikte sıra Ev, Beraberlik, Deplasman.
        String predicted = "Home";
        int probability = home;
        if (draw > probability) {
            predicted = "Draw";
            probability = draw;
        }

        if (away > probability) {
            predicted = "Away";
            probability = away;
        }

        double brier = square(home, actual.equals("Home")) + square(draw, actual.equals("Draw")) + square(away, actual.equals("Away"));

        List<Pick> picks = new ArrayList<>();
        int unsettled = 0;
        if (stored.get("predictions") instanceof List<?> predictions) {
            for (Object item : predictions) {
                if (!(item instanceof Map<?, ?> p)) {
                    continue;
                }

                int confidence = number(p.get("confidence"));
                if (confidence < MIN_PICK_CONFIDENCE) {
                    continue;
                }

                String market = p.get("market") instanceof String m ? m : null;
                String selection = p.get("selection") instanceof String s ? s : null;
                Boolean hit = market == null || selection == null ? null : ForecastSettlement.settle(market, selection, r);
                if (hit == null) {
                    unsettled++;
                } else {
                    // Eski kayıtlarda kalibrasyon öncesi olasılık yoktur, gösterilen güven kullanılır.
                    int raw = p.get("rawConfidence") == null ? confidence : number(p.get("rawConfidence"));
                    picks.add(new Pick(market, confidence, hit, raw));
                }
            }
        }

        // Ön bilgiyle (maç gününden önce) üretilen tahmin de eksik listesini kullanmıştır.
        String state = stored.get("absences") instanceof Map<?, ?> absences && absences.get("state") instanceof String s ? s : null;
        boolean hadAbsences = state != null && (state.equalsIgnoreCase(AbsenceReport.READY) || state.equalsIgnoreCase(AbsenceReport.PRELIMINARY));
        String version = stored.get("version") instanceof String v ? v : LEGACY_VERSION;

        return new Evaluated(f, r, predicted, probability, predicted.equals(actual), brier, picks, unsettled, hadAbsences, version,
            sources(stored.get("market"), actual, h, a), topPick(stored, r));
    }

    // Öne çıkan tahmin: maç sayfasındaki gibi listenin ilki. Sonucu belirlenemiyorsa ya da adı kayıtlı değilse null.
    private static TopPick topPick(Map<?, ?> stored, ForecastSettlement.Result result) {
        if (!(stored.get("predictions") instanceof List<?> predictions) || predictions.isEmpty() || !(predictions.get(0) instanceof Map<?, ?> top)
            || !(top.get("label") instanceof Map<?, ?> label) || !(top.get("market") instanceof String market)
            || !(top.get("selection") instanceof String selection)) {
            return null;
        }

        Boolean hit = ForecastSettlement.settle(market, selection, result);

        return hit == null ? null
            : new TopPick(new Label(label.get("tr") instanceof String tr ? tr : "", label.get("en") instanceof String en ? en : ""),
                number(top.get("confidence")), hit);
    }

    /**
     * Kayıttaki piyasa satırlarından (home, draw, away, over25, bttsYes) Brier skorları; satır eksikse o anahtar yok.
     */
    private static Map<String, Briers> sources(Object market, String actual, int home, int away) {
        Map<String, Map<?, ?>> lines = new LinkedHashMap<>();
        if (market instanceof Map<?, ?> m && m.get("lines") instanceof List<?> list) {
            for (Object item : list) {
                if (item instanceof Map<?, ?> line && line.get("key") instanceof String key) {
                    lines.putIfAbsent(key, line);
                }
            }
        }

        Map<String, Briers> result = new LinkedHashMap<>();
        if (lines.containsKey("home") && lines.containsKey("draw") && lines.containsKey("away")) {
            result.put("result", new Briers(resultBrier(lines, actual, "model"), resultBrier(lines, actual, "market"),
                resultBrier(lines, actual, "blended")));
        }

        if (lines.containsKey("over25")) {
            result.put("over25", briers(lines.get("over25"), home + away > 2));
        }

        if (lines.containsKey("bttsYes")) {
            result.put("bttsYes", briers(lines.get("bttsYes"), home > 0 && away > 0));
        }

        return result;
    }

    private static double resultBrier(Map<String, Map<?, ?>> lines, String actual, String field) {
        return square(number(lines.get("home").get(field)), actual.equals("Home")) + square(number(lines.get("draw").get(field)), actual.equals("Draw"))
            + square(number(lines.get("away").get(field)), actual.equals("Away"));
    }

    private static Briers briers(Map<?, ?> line, boolean happened) {
        return new Briers(square(number(line.get("model")), happened), square(number(line.get("market")), happened),
            square(number(line.get("blended")), happened));
    }

    private static Group group(String key, List<Evaluated> evaluated, boolean hadAbsences) {
        List<Evaluated> list = evaluated.stream().filter(e -> e.hadAbsences() == hadAbsences).toList();
        List<Pick> groupPicks = list.stream().flatMap(e -> e.picks().stream()).toList();
        int resultHits = (int) list.stream().filter(Evaluated::resultHit).count();

        return new Group(key, list.size(), resultHits, rate(resultHits, list.size()), groupPicks.size(), hits(groupPicks),
            rate(hits(groupPicks), groupPicks.size()));
    }

    private static Match match(Evaluated e) {
        ForecastSettlement.Result r = e.result();
        String halfTime = r.halfTimeHomeGoals() != null && r.halfTimeAwayGoals() != null ? r.halfTimeHomeGoals() + "-" + r.halfTimeAwayGoals() : null;

        return new Match(e.forecast().fixtureId(), e.forecast().kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toOffsetDateTime(),
            e.forecast().league(), TeamNames.fix(e.forecast().homeTeam()), TeamNames.fix(e.forecast().awayTeam()), r.homeGoals() + "-" + r.awayGoals(), halfTime, e.predicted(),
            e.predictedProbability(), e.resultHit(), e.picks().size(), hits(e.picks()), e.hadAbsences(), e.topPick());
    }

    /**
     * @param json Tahmin JSON'u
     * @return Okunmuş JSON; okunamıyorsa null
     */
    private static Map<?, ?> read(String json) {
        if (json == null || json.isBlank()) {
            return null;
        }

        try {
            return JSON.readValue(json, Map.class);
        } catch (JacksonException ex) {
            return null;
        }
    }

    static LocalDate istanbulDate(OffsetDateTime at) {
        return at.atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
    }

    private static int hits(List<Pick> picks) {
        return (int) picks.stream().filter(Pick::hit).count();
    }

    private static Double averageConfidence(List<Pick> picks) {
        return picks.isEmpty() ? null : round(picks.stream().mapToInt(Pick::confidence).average().orElse(0), 1);
    }

    private static Double averageBrier(List<Pick> picks) {
        return picks.isEmpty() ? null : round(picks.stream().mapToDouble(Pick::brier).average().orElse(0), 3);
    }

    private static double square(int percent, boolean happened) {
        return Math.pow(percent / 100.0 - (happened ? 1 : 0), 2);
    }

    private static int number(Object value) {
        return value instanceof Number n ? n.intValue() : 0;
    }

    /**
     * @param hits Tutan
     * @param total Toplam
     * @return Yüzde (1 ondalık); toplam 0 ise null
     */
    static Double rate(int hits, int total) {
        return total == 0 ? null : round(hits * 100.0 / total, 1);
    }

    /**
     * C#'taki Math.Round(double, n) gibi yarımda çifte.
     */
    static double round(double value, int scale) {
        return new BigDecimal(value).setScale(scale, RoundingMode.HALF_EVEN).doubleValue();
    }
}