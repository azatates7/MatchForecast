package com.matchforecast.backendv2.forecasts;

import java.io.IOException;
import java.io.InputStream;
import java.text.Normalizer;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.stream.Collectors;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Kulüplerin kadro piyasa değeri (euro); v1'deki SquadValues ile aynı dosya (squad-values.json) ve aynı eşleştirme kuralı.
 * Eşleştirme takım adıyla: büyük / küçük harf, Türkçe / aksanlı harfler, noktalama, FC / SC / AC gibi ekler ve yıllar yok sayılır.
 * Dosya elle güncellenir ve v1 ile birlikte değiştirilir (v1: backend/MatchForecast.Api/Data/squad-values.json).
 */
@Component
public class SquadValues {

    private static final String RESOURCE = "/squad-values.json";

    /**
     * Ad karşılaştırmasında yok sayılan kısaltma / ekler (kulüp türü, şirket eki); v1 ile aynı liste.
     */
    private static final Set<String> NOISE = Set.of(
        "fc", "cf", "ac", "as", "sc", "sv", "afc", "rc", "ssc", "acf", "ss", "us", "cd", "ud", "rcd", "ca", "sco", "ogc",
        "losc", "aj", "bc", "cfc", "sk", "fk", "kv", "club", "calcio", "estac", "de", "the");

    /**
     * TeamForm'un alanları (v1 JSON'u null alanları da yazar); kadro değeri için eklenen satır aynı biçimde olsun diye.
     */
    private static final List<String> TEAM_FORM_FIELDS = List.of(
        "team", "last5", "leaguePosition", "venueMatches", "venueGoalsFor", "venueGoalsAgainst", "lastMatchDate", "lastMatchCompetition",
        "squadValueEur", "recent", "previousMeeting", "points", "played", "pointsToLeader", "relegationMargin", "zone", "venueForm",
        "streaks", "keyPlayers", "nextMatch", "restedRegulars", "xgFor", "xgAgainst", "xgMatches");

    private final Map<String, Long> values;

    /**
     * @param json JSON eşleyici
     */
    public SquadValues(JsonMapper json) {
        try (InputStream stream = SquadValues.class.getResourceAsStream(RESOURCE)) {
            if (stream == null) {
                throw new IllegalStateException("Resource " + RESOURCE + " not found.");
            }

            FileRoot root = json.readValue(stream, FileRoot.class);
            Map<String, Long> map = new HashMap<>();
            for (FileLeague league : root.leagues()) {
                for (FileTeam team : league.teams()) {
                    List<String> names = new ArrayList<>();
                    names.add(team.name());
                    if (team.aliases() != null) {
                        names.addAll(team.aliases());
                    }

                    names.forEach(name -> map.putIfAbsent(normalize(name), team.eur()));
                }
            }

            this.values = Map.copyOf(map);
        } catch (IOException ex) {
            throw new IllegalStateException("squad-values.json could not be read.", ex);
        }
    }

    /**
     * @param team Takım adı
     * @return Kadro değeri (euro); dosyada yoksa null
     */
    public Long find(String team) {
        return team == null ? null : values.get(normalize(team));
    }

    /**
     * İki takımın kadro değerini tahmin JSON'undaki absences.form satırlarına yazar; v1'deki Apply ile aynı kural.
     * Takımın form satırı yoksa yalnızca değeri taşıyan satır eklenir (ev sahibi önce); iki takım da dosyada yoksa hiçbir şey değişmez.
     *
     * @param forecast Tahmin JSON'u (Map olarak, yerinde değiştirilir)
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman
     */
    @SuppressWarnings("unchecked")
    public void apply(Map<String, Object> forecast, String homeTeam, String awayTeam) {
        Long home = find(homeTeam);
        Long away = find(awayTeam);
        if (home == null && away == null) {
            return;
        }

        Map<String, Object> absences = forecast.get("absences") instanceof Map<?, ?> map ? (Map<String, Object>) map : unavailableReport();
        List<Object> form = absences.get("form") instanceof List<?> list ? new ArrayList<>(list) : new ArrayList<>();
        set(form, homeTeam, home, true);
        set(form, awayTeam, away, false);
        absences.put("form", form);
        forecast.put("absences", absences);
    }

    /**
     * Takımın satırına değeri yazar; satır yoksa ekler.
     *
     * @param form Form satırları
     * @param team Takım
     * @param eur Değer
     * @param isHome Ev sahibi mi (eklenecek satırın yeri)
     */
    @SuppressWarnings("unchecked")
    private static void set(List<Object> form, String team, Long eur, boolean isHome) {
        if (eur == null) {
            return;
        }

        for (Object row : form) {
            if (row instanceof Map<?, ?> map && team.equals(map.get("team"))) {
                ((Map<String, Object>) map).put("squadValueEur", eur);

                return;
            }
        }

        Map<String, Object> row = new LinkedHashMap<>();
        TEAM_FORM_FIELDS.forEach(field -> row.put(field, null));
        row.put("team", team);
        row.put("squadValueEur", eur);
        form.add(Math.min(isHome ? 0 : 1, form.size()), row);
    }

    /**
     * V1'deki AbsenceReport.UnavailableReport(): araştırma yapılamadı.
     *
     * @return Boş rapor
     */
    private static Map<String, Object> unavailableReport() {
        Map<String, Object> report = new LinkedHashMap<>();
        report.put("state", "Unavailable");
        report.put("players", new ArrayList<>());
        report.put("sources", new ArrayList<>());
        report.put("checkedAt", null);
        report.put("referee", null);
        report.put("form", null);
        report.put("lineups", null);
        report.put("broadcast", null);
        report.put("globalInterest", null);

        return report;
    }

    /**
     * Ad karşılaştırma anahtarı; v1'deki Normalize ile aynı.
     * "Galatasaray A.Ş." => "galatasaray a s", "1. FC Köln" => "koln", "Beşiktaş JK" => "besiktas jk".
     *
     * @param name Takım adı
     * @return Anahtar
     */
    public static String normalize(String name) {
        String decomposed = Normalizer.normalize(name.replace('ı', 'i').replace('İ', 'I'), Normalizer.Form.NFD);
        StringBuilder sb = new StringBuilder(decomposed.length());
        for (int i = 0; i < decomposed.length(); i++) {
            char c = decomposed.charAt(i);
            if (Character.getType(c) == Character.NON_SPACING_MARK) {
                continue;
            }

            sb.append(Character.isLetterOrDigit(c) ? Character.toLowerCase(c) : ' ');
        }

        return Arrays.stream(sb.toString().split(" "))
            .filter(word -> !word.isEmpty())
            .filter(word -> !NOISE.contains(word))
            .filter(word -> !word.chars().allMatch(Character::isDigit))
            .collect(Collectors.joining(" "));
    }

    /**
     * @param leagues Ligler
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record FileRoot(List<FileLeague> leagues) {
    }

    /**
     * @param teams Takımlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record FileLeague(List<FileTeam> teams) {
    }

    /**
     * @param name Takım adı
     * @param eur Kadro değeri
     * @param aliases Diğer adlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    record FileTeam(String name, long eur, List<String> aliases) {
    }

    /**
     * Testler için: dosyadan okunan takım sayısı.
     *
     * @return Takım (ve takma ad) sayısı
     */
    int count() {
        return values.size();
    }
}