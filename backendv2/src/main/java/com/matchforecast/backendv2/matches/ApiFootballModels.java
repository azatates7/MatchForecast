package com.matchforecast.backendv2.matches;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;

/**
 * API-Football (v3) cevaplarının kullanılan kısmı ve MatchSummary'ye çevrimi; v1'deki ParseFixture ile aynı kurallar.
 * Bilinmeyen alanlar yok sayılır; API yeni alan eklese de okuma bozulmaz.
 */
public final class ApiFootballModels {

    private ApiFootballModels() {
    }

    /**
     * Fikstür cevabı. API-Football hataları 200 ile "errors" alanında döner (boşken [], doluyken nesne).
     *
     * @param errors Hata alanı (liste veya nesne)
     * @param response Maçlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record FixturesResponse(Object errors, List<FixtureItem> response) implements ApiFootballResponse {
    }

    /**
     * Tüm API-Football cevaplarında ortak "errors" alanı; istemci hata kontrolünü buradan yapar.
     */
    public interface ApiFootballResponse {

        /**
         * @return Hata alanı (boş liste, nesne veya null)
         */
        Object errors();
    }

    /**
     * @param fixture Maç bilgisi
     * @param league Lig
     * @param teams Takımlar
     * @param goals Skor
     * @param score Ara skorlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record FixtureItem(Fixture fixture, League league, Teams teams, Goals goals, Score score) {
    }

    /**
     * @param id Maç numarası
     * @param date Başlama zamanı (ISO, istenen saat diliminde); metin olarak okunur ki ofset korunsun
     * @param referee Hakem ("Ad Soyad, Ülke")
     * @param status Durum
     * @param venue Stat
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Fixture(int id, String date, String referee, Status status, Venue venue) {
    }

    /**
     * @param code Kısa durum kodu (JSON'da "short")
     * @param elapsed Dakika
     * @param extra Uzatma dakikası
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Status(@JsonProperty("short") String code, Integer elapsed, Integer extra) {
    }

    /**
     * @param name Stat adı
     * @param city Şehir
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Venue(String name, String city) {
    }

    /**
     * @param id Lig numarası
     * @param name Lig adı
     * @param country Ülke
     * @param season Sezon
     * @param round Aşama
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record League(Integer id, String name, String country, Integer season, String round) {
    }

    /**
     * @param home Ev sahibi
     * @param away Deplasman
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Teams(Team home, Team away) {
    }

    /**
     * @param id Takım numarası
     * @param name Takım adı
     * @param winner Kazanan mı (bitmiş maçta; beraberlikte ve bitmemiş maçta null)
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Team(Integer id, String name, Boolean winner) {
    }

    /**
     * @param home Ev sahibi golü
     * @param away Deplasman golü
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Goals(Integer home, Integer away) {
    }

    /**
     * @param halftime İlk yarı skoru
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record Score(Goals halftime) {
    }

    /**
     * Fikstürü maç özetine çevirir.
     *
     * @param item API-Football fikstürü
     * @return Maç özeti
     */
    public static MatchSummary toSummary(FixtureItem item) {
        Fixture fixture = item.fixture();
        League league = item.league();
        Teams teams = item.teams();
        Status status = fixture.status();
        Goals goals = item.goals();
        Goals halftime = item.score() == null ? null : item.score().halftime();
        Venue venue = fixture.venue();

        return new MatchSummary(
            fixture.id(),
            OffsetDateTime.parse(fixture.date()),
            orEmpty(league.name()),
            orEmpty(league.country()),
            orEmpty(teams.home().name()),
            orEmpty(teams.away().name()),
            status == null ? "" : orEmpty(status.code()),
            status == null ? null : status.elapsed(),
            status == null ? null : status.extra(),
            referee(fixture.referee()),
            goals == null ? null : goals.home(),
            goals == null ? null : goals.away(),
            teams.home().id(),
            teams.away().id(),
            halftime == null ? null : halftime.home(),
            halftime == null ? null : halftime.away(),
            venue == null ? null : blankToNull(venue.name()),
            venue == null ? null : city(venue.city()),
            refereeCountry(fixture.referee()),
            league.id(),
            league.season(),
            blankToNull(league.round()));
    }

    /**
     * "Halil Umut Meler, Turkey" => "Halil Umut Meler"; atama açıklanmadıysa null.
     *
     * @param referee API-Football hakem alanı
     * @return Hakem adı
     */
    static String referee(String referee) {
        return referee == null ? null : blankToNull(referee.split(",", 2)[0]);
    }

    /**
     * "Halil Umut Meler, Turkey" => "tr"; ülke eki yoksa ya da tanınmıyorsa null.
     *
     * @param referee API-Football hakem alanı
     * @return Bayrak kodu
     */
    static String refereeCountry(String referee) {
        if (referee == null) {
            return null;
        }

        String[] parts = referee.split(",", 2);

        return parts.length == 2 ? CountryCodes.fromName(parts[1]) : null;
    }

    /**
     * Şehir bazen "Istanbul, Turkey" gibi ülke ekli gelir; ek atılır.
     *
     * @param city API-Football şehir alanı
     * @return Şehir
     */
    static String city(String city) {
        return city == null ? null : blankToNull(city.split(",", 2)[0]);
    }

    /**
     * @param value Metin
     * @return Boşlukları kırpılmış metin; boşsa null
     */
    private static String blankToNull(String value) {
        if (value == null) {
            return null;
        }

        String trimmed = value.trim();

        return trimmed.isEmpty() ? null : trimmed;
    }

    /**
     * @param value Metin
     * @return Null ise boş metin
     */
    private static String orEmpty(String value) {
        return value == null ? "" : value;
    }
}