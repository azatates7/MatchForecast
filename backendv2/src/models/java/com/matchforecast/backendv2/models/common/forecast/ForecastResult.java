package com.matchforecast.backendv2.models.common.forecast;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.match.MatchCoaches;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.MatchWeather;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * Bir maçın tahmin sonucu: API yanıtı, kuyruk mesajı ve forecasts.result_json aynı JSON'dur.
 * Alanlar ve sıraları v1'deki ForecastResult ile aynıdır; yeni alan iki tarafa birlikte eklenir, yoksa diğeri kaydı yeniden yazarken alanı düşürür.
 * Eski kayıtlarda sonradan eklenen alanlar null'dur. JSON'dan ForecastJson ile okunur.
 *
 * @param match Maç
 * @param summary Kısa özet
 * @param outcomes Maç sonucu, ilk yarı, karşılıklı gol ve penaltı olasılıkları, olası skorlar
 * @param stats Gol, korner ve kart beklentileri
 * @param predictions En olası tahminler, güvene göre sıralı
 * @param generatedAt Üretildiği an
 * @param absences Üretilirken isteme giren eksik oyuncu raporu
 * @param market Model ile bahis piyasasının karşılaştırması; oran yoksa ya da görüntüleyenin yetkisi yoksa null
 * @param coaches Teknik direktörler; alınamadıysa null
 * @param lineups Resmi ilk 11'ler; açıklanmadıysa null (muhtemel 11'ler absences.lineups'ta)
 * @param preMatchRefreshAt Maç öncesi yenilemenin planlanan zamanı; yalnızca okunurken doldurulur
 * @param weather Başlama saatindeki hava; alınamadıysa null
 * @param secondHalf İkinci yarı analizi; üretilmediyse null
 * @param previous Maç öncesi yenilemeden önceki tahmin; diğer durumlarda null
 * @param version Tahmin sürümü (ForecastVersions)
 * @param lineupsAfterForecast Resmi 11 tahminden sonra açıklandıysa true; yalnızca okunurken doldurulur
 * @param insights Gol atma ihtimalleri, yapay zekaların skorları, maçın önemi gibi ek bilgiler; eski kayıtlarda null
 */
public record ForecastResult(MatchSummary match, LocalizedText summary, OutcomeProbabilities outcomes, List<StatProjection> stats,
                             List<Prediction> predictions, OffsetDateTime generatedAt, AbsenceReport absences, MarketComparison market,
                             MatchCoaches coaches, List<TeamLineup> lineups, OffsetDateTime preMatchRefreshAt, MatchWeather weather,
                             SecondHalfForecast secondHalf, PreviousForecast previous, String version, boolean lineupsAfterForecast,
                             MatchInsights insights) {

    /**
     * @param current Maçın güncel hali
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withMatch(MatchSummary current) {
        return new ForecastResult(current, summary, outcomes, stats, predictions, generatedAt, absences, market, coaches, lineups, preMatchRefreshAt,
            weather, secondHalf, previous, version, lineupsAfterForecast, insights);
    }

    /**
     * @param report Eksik oyuncu raporu
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withAbsences(AbsenceReport report) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, report, market, coaches, lineups, preMatchRefreshAt,
            weather, secondHalf, previous, version, lineupsAfterForecast, insights);
    }

    /**
     * @param info Ek bilgiler
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withInsights(MatchInsights info) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, absences, market, coaches, lineups, preMatchRefreshAt,
            weather, secondHalf, previous, version, lineupsAfterForecast, info);
    }

    /**
     * @param comparison Piyasa karşılaştırması; gizlenecekse null
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withMarket(MarketComparison comparison) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, absences, comparison, coaches, lineups, preMatchRefreshAt,
            weather, secondHalf, previous, version, lineupsAfterForecast, insights);
    }

    /**
     * @param official Resmi ilk 11'ler
     * @param afterForecast Tahminden sonra açıklandıysa true
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withLineups(List<TeamLineup> official, boolean afterForecast) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, absences, market, coaches, official, preMatchRefreshAt,
            weather, secondHalf, previous, version, afterForecast, insights);
    }

    /**
     * @param refreshAt Maç öncesi yenilemenin zamanı
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withPreMatchRefreshAt(OffsetDateTime refreshAt) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, absences, market, coaches, lineups, refreshAt,
            weather, secondHalf, previous, version, lineupsAfterForecast, insights);
    }

    /**
     * @param analysis İkinci yarı analizi; gizlenecekse null
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withSecondHalf(SecondHalfForecast analysis) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, absences, market, coaches, lineups, preMatchRefreshAt,
            weather, analysis, previous, version, lineupsAfterForecast, insights);
    }

    /**
     * @param earlier Maç öncesi yenilemeden önceki tahmin
     * @return Değiştirilmiş kopya
     */
    public ForecastResult withPrevious(PreviousForecast earlier) {
        return new ForecastResult(match, summary, outcomes, stats, predictions, generatedAt, absences, market, coaches, lineups, preMatchRefreshAt,
            weather, secondHalf, earlier, version, lineupsAfterForecast, insights);
    }
}
