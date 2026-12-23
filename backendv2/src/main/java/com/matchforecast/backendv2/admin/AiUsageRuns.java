package com.matchforecast.backendv2.admin;

import java.math.BigDecimal;
import java.time.Duration;
import java.time.LocalDateTime;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashMap;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.response.admin.AiUsageRun;

/**
 * AI çağrılarını zaman aralığı olan "çalışmalara" toplar (AI kullanımı sekmesindeki liste); v1'deki AiUsageRuns.
 * - Aynı tür + sağlayıcı + modeldeki çağrılar zamana göre dizilir; bir çağrı, öncekinin bitişinden en çok maxGap sonra başlıyorsa aynı çalışmaya girer.
 * - Tek çağrılık çalışma "tekil" (ör. kullanıcının açtığı maç), birden çok çağrılık "toplu" (gece analizi, yenileme) sayılır.
 * - Çağrının başlangıcı = kayıt anı − süre. Paralel çağrılarda sonraki çağrı öncekinin bitişinden önce başlar; fark negatif olduğu için aynı çalışmada kalır.
 * - Maç sayısı: aynı maçın tahmini birkaç kez üretilse de (gece, maçtan birkaç saat önce, resmi 11 sonrası) dönemde tek sayılır ve son başarılı tahminin satırına yazılır (lastForecasts). Çağrı, token ve maliyet gerçek harcamadır, hepsi sayılır. Diğer türlerde satırdaki farklı maçlar sayılır.
 * Çıktı en yeni çalışma önce sıralıdır ve en çok limit satırdır (toplamlar bu listeden değil, tüm satırlardan hesaplanır).
 */
public final class AiUsageRuns {

    private AiUsageRuns() {
    }

    /**
     * ai_usages satırından raporun ihtiyaç duyduğu alanlar.
     *
     * @param createdAt Kayıt anı, İstanbul yerel saati (çağrının BİTTİĞİ an)
     * @param fixtureId Maç numarası
     * @param purpose Forecast / Absences / SecondHalf
     * @param provider Sağlayıcı
     * @param model Model
     * @param success Başarılı mı
     * @param inputTokens Girdi token; yoksa null
     * @param outputTokens Çıktı token; yoksa null
     * @param searchQueries Arama sorgusu sayısı
     * @param durationMs Süre (ms)
     * @param estimatedCostUsd Tahmini maliyet (USD)
     */
    public record Row(LocalDateTime createdAt, int fixtureId, String purpose, String provider, String model, boolean success, Integer inputTokens,
                      Integer outputTokens, int searchQueries, int durationMs, BigDecimal estimatedCostUsd) {
    }

    /**
     * @param rows Dönemin çağrıları
     * @return Her maçın son başarılı tahmin çağrısı (satırın kendisi, değer eşitliğiyle değil)
     */
    static Set<Row> lastForecasts(List<Row> rows) {
        Map<Integer, Row> last = new HashMap<>();
        rows.stream().filter(row -> AiUsageStore.PURPOSE_FORECAST.equals(row.purpose()) && row.success())
            .forEach(row -> last.merge(row.fixtureId(), row, (old, next) -> next.createdAt().isAfter(old.createdAt()) ? next : old));
        Set<Row> result = Collections.newSetFromMap(new IdentityHashMap<>());
        result.addAll(last.values());

        return result;
    }

    /**
     * @param rows Gruptaki çağrılar
     * @param lastForecasts Dönemin son tahminleri (lastForecasts)
     * @return Maç sayısı: tahminde yalnızca son tahmini bu grupta olan maçlar, diğer türlerde farklı maçlar; maça bağlı olmayan "Bana Sor" sorusu (0) sayılmaz
     */
    static int fixtures(List<Row> rows, Set<Row> lastForecasts) {
        return (int) rows.stream().filter(row -> !AiUsageStore.PURPOSE_FORECAST.equals(row.purpose()) || lastForecasts.contains(row))
            .mapToInt(Row::fixtureId).filter(id -> id != 0).distinct().count();
    }

    /**
     * @param rows Satırlar
     * @param maxGap Aynı çalışmada sayılan en büyük boşluk
     * @param limit En çok çalışma
     * @return Çalışmalar (en yeni önce)
     */
    public static List<AiUsageRun> build(List<Row> rows, Duration maxGap, int limit) {
        Map<List<String>, List<Row>> groups = new LinkedHashMap<>();
        rows.forEach(row -> groups.computeIfAbsent(List.of(row.purpose(), row.provider(), row.model()), key -> new ArrayList<>()).add(row));

        Set<Row> lastForecasts = lastForecasts(rows);
        List<Run> runs = new ArrayList<>();
        for (List<Row> group : groups.values()) {
            Run current = null;
            for (Row row : group.stream().sorted(Comparator.comparing(Row::createdAt)).toList()) {
                LocalDateTime start = row.createdAt().minus(Duration.ofMillis(row.durationMs()));
                if (current != null && Duration.between(current.end, start).compareTo(maxGap) <= 0) {
                    current.add(row, start);
                    continue;
                }

                current = new Run(row, start);
                runs.add(current);
            }
        }

        return runs.stream()
            .sorted(Comparator.comparing((Run run) -> run.end).reversed()
                .thenComparing(run -> run.purpose)
                .thenComparing(run -> run.model))
            .limit(Math.max(0, limit))
            .map(run -> run.view(lastForecasts))
            .toList();
    }

    /**
     * @param local İstanbul yerel saati
     * @return İstanbul ofsetli an
     */
    static OffsetDateTime istanbul(LocalDateTime local) {
        return local.atZone(MatchProvider.ISTANBUL).toOffsetDateTime();
    }

    private static final class Run {

        private final String purpose;
        private final String provider;
        private final String model;
        private final List<Row> rows = new ArrayList<>();
        private LocalDateTime start;
        private LocalDateTime end;
        private int calls;
        private int failures;
        private long inputTokens;
        private long outputTokens;
        private int searchQueries;
        private BigDecimal cost = BigDecimal.ZERO;

        Run(Row first, LocalDateTime start) {
            this.purpose = first.purpose();
            this.provider = first.provider();
            this.model = first.model();
            this.start = start;
            this.end = first.createdAt();
            add(first, start);
        }

        void add(Row row, LocalDateTime rowStart) {
            calls++;
            if (!row.success()) {
                failures++;
            }

            rows.add(row);
            inputTokens += row.inputTokens() == null ? 0 : row.inputTokens();
            outputTokens += row.outputTokens() == null ? 0 : row.outputTokens();
            searchQueries += row.searchQueries();
            cost = cost.add(row.estimatedCostUsd() == null ? BigDecimal.ZERO : row.estimatedCostUsd());
            if (rowStart.isBefore(start)) {
                start = rowStart;
            }

            if (row.createdAt().isAfter(end)) {
                end = row.createdAt();
            }
        }

        AiUsageRun view(Set<Row> lastForecasts) {
            long elapsed = Duration.between(start, end).toMillis();

            return new AiUsageRun(istanbul(start), istanbul(end), purpose, provider, model, calls, failures, fixtures(rows, lastForecasts), inputTokens,
                outputTokens, searchQueries, cost, (int) Math.min(elapsed, Integer.MAX_VALUE));
        }
    }
}