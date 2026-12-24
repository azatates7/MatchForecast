package com.matchforecast.backendv2.forecasts.absences;

import java.time.LocalDate;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.forecasts.Broadcasters;
import com.matchforecast.backendv2.forecasts.engine.PoissonMath;
import com.matchforecast.backendv2.forecasts.engine.SquadMatcher;
import com.matchforecast.backendv2.matches.CountryCodes;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceSource;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/**
 * Google aramalı Gemini cevabının okunması; v1'deki GeminiAbsenceResearcher'ın ayrıştırma kuralları.
 * Model uydurabildiği ya da biçimi bozabildiği için her alan ayrı denetlenir: tanınmayan takım, makul olmayan sayı ve eksik 11 atılır; bir alanın bozuk olması diğerlerini etkilemez.
 */
final class ResearchResponse {

    private static final int MAX_PLAYERS_PER_TEAM = 20;
    private static final int MAX_SOURCES = 5;
    private static final int XI = 11;
    private static final Set<String> UNKNOWN_BROADCASTERS = Set.of("null", "none", "unknown", "bilinmiyor", "belli değil", "yok", "n/a");
    private static final JsonMapper JSON = JsonMapper.builder().build();

    private ResearchResponse() {
    }

    /**
     * Token sayıları: arama sonuçları modele girdi olarak verildiği için toolUsePromptTokenCount girdiye, düşünme çıktıya eklenir (ikisi de böyle faturalanır).
     *
     * @param root Gemini cevabı
     * @return Faturalanan token'lar (metinsiz)
     */
    static AiCompletion usage(JsonNode root) {
        JsonNode usage = root.path("usageMetadata");

        return new AiCompletion("", sum(usage, "promptTokenCount", "toolUsePromptTokenCount"), sum(usage, "candidatesTokenCount", "thoughtsTokenCount"));
    }

    /**
     * Faturalanan arama sayısı: boş olmayan, benzersiz sorgular.
     * Gemini düşünürken arama yaptığında groundingMetadata hiç gelmeyebiliyor; bu durumda en az 1 arama varsayılır (maliyet eksik görünmesin).
     *
     * @param candidate Cevabın ilk adayı
     * @return Arama sayısı
     */
    static int searchQueries(JsonNode candidate) {
        JsonNode metadata = candidate.path("groundingMetadata");
        if (!metadata.isObject()) {
            return 1;
        }

        JsonNode queries = metadata.path("webSearchQueries");
        if (!queries.isArray()) {
            return metadata.has("groundingChunks") ? 1 : 0;
        }

        Set<String> unique = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
        for (JsonNode query : queries) {
            if (query.isString() && !query.stringValue().isBlank()) {
                unique.add(query.stringValue().strip());
            }
        }

        return unique.size();
    }

    /**
     * @param candidate Cevabın ilk adayı
     * @return Modelin düşünme olmayan metni
     */
    static String text(JsonNode candidate) {
        StringBuilder text = new StringBuilder();
        for (JsonNode part : candidate.path("content").path("parts")) {
            if (part.path("text").isString() && !part.path("thought").asBoolean(false)) {
                text.append(part.path("text").stringValue());
            }
        }

        return text.toString();
    }

    /**
     * Metindeki JSON'u ayıklar (kod bloğu ya da önündeki açıklama atlanır).
     *
     * @param text Modelin metni
     * @return JSON nesnesi
     * @throws IllegalArgumentException JSON yoksa
     */
    static JsonNode json(String text) {
        int start = text.indexOf('{');
        int end = text.lastIndexOf('}');
        if (start < 0 || end <= start) {
            throw new IllegalArgumentException("Absence response contains no JSON object.");
        }

        return JSON.readTree(text.substring(start, end + 1));
    }

    /**
     * Google'ın döndürdüğü arama kaynakları (groundingChunks[].web).
     *
     * @param candidate Cevabın ilk adayı
     * @return En fazla 5 benzersiz kaynak
     */
    static List<AbsenceSource> groundingSources(JsonNode candidate) {
        Map<String, AbsenceSource> sources = new LinkedHashMap<>();
        for (JsonNode chunk : candidate.path("groundingMetadata").path("groundingChunks")) {
            String title = string(chunk.path("web"), "title", "");
            String url = string(chunk.path("web"), "uri", "");
            if (!url.isEmpty()) {
                sources.putIfAbsent(title.isEmpty() ? url : title, new AbsenceSource(title, url));
            }
        }

        return sources.values().stream().limit(MAX_SOURCES).toList();
    }

    /**
     * Aramanın döndürdüğü bütün sayfalar (Google'ın yönlendirme adresleri).
     *
     * @param candidate Cevabın ilk adayı
     * @return Adresler
     */
    static List<String> searchPages(JsonNode candidate) {
        List<String> pages = new ArrayList<>();
        for (JsonNode chunk : candidate.path("groundingMetadata").path("groundingChunks")) {
            pages.add(string(chunk.path("web"), "uri", ""));
        }

        return pages.stream().filter(url -> !url.isEmpty()).toList();
    }

    /**
     * Modelin cevabına yazdığı adresler; açılabilir oldukları ayrıca denetlenmelidir.
     *
     * @param response Modelin JSON'u
     * @return En fazla 5 benzersiz kaynak
     */
    static List<AbsenceSource> writtenSources(JsonNode response) {
        Map<String, AbsenceSource> sources = new LinkedHashMap<>();
        for (JsonNode source : response.path("sources")) {
            String url = string(source, "url", "").strip();
            if (!url.isEmpty()) {
                sources.putIfAbsent(url.toLowerCase(Locale.ROOT), new AbsenceSource(string(source, "title", "").strip(), url));
            }
        }

        return sources.values().stream().limit(MAX_SOURCES).toList();
    }

    /**
     * @param response Modelin JSON'u
     * @param match Maç
     * @param squads Takım kadroları
     * @return Eksik oyuncular: takım adı fikstürle eşlenmiş, kadroyla tamamlanmış, tekrarsız, takım başına en fazla 20
     */
    static List<TeamAbsence> players(JsonNode response, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        Set<String> seen = new HashSet<>();
        Map<String, List<TeamAbsence>> teams = new LinkedHashMap<>();
        for (JsonNode node : response.path("players")) {
            String team = team(string(node, "team", null), match);
            String player = string(node, "player", "").strip();
            if (team == null || player.isEmpty()) {
                continue;
            }

            LocalizedText reason = LocalizedText.of(string(node, "reason", null), string(node, "reasonEn", null));
            TeamAbsence absence = new TeamAbsence(team, player, status(string(node, "status", null)), reason, null, null, null, null);
            Double id = number(node.path("playerId"));
            Integer playerId = id != null && id >= 1 && id <= Integer.MAX_VALUE ? Integer.valueOf(id.intValue()) : null;
            List<TeamAbsence> list = teams.computeIfAbsent(team, key -> new ArrayList<>());
            if (seen.add(team + "\n" + player.toLowerCase(Locale.ROOT)) && list.size() < MAX_PLAYERS_PER_TEAM) {
                list.add(SquadMatcher.enrich(absence, playerId, squads.getOrDefault(team, List.of())));
            }
        }

        return teams.values().stream().flatMap(List::stream).toList();
    }

    /**
     * Hakem; resmi ad (API-Football) varsa gösterilen ad odur. Model başka birini bulduysa istatistikleri kullanılmaz.
     *
     * @param raw Modelin "referee" alanı
     * @param officialName Resmi hakem adı; yoksa null
     * @return Hakem; ad bilinmiyorsa null
     */
    static RefereeInfo referee(JsonNode raw, String officialName) {
        String found = string(raw, "name", "").strip();
        String name = officialName != null ? officialName : found.isEmpty() ? null : found;
        if (name == null) {
            return null;
        }

        if (!raw.isObject() || (officialName != null && !found.isEmpty() && !samePerson(officialName, found))) {
            return new RefereeInfo(name, null, null, null, null, null, null, null, null, null, null, null, null);
        }

        String var = official(string(raw, "var", null), name);
        String avar = official(string(raw, "avar", null), name);
        if (var != null && avar != null && samePerson(var, avar)) {
            avar = null;
        }

        Double matches = number(raw.path("matches"));
        Double yellow = inRange(raw.path("yellowPerMatch"), 0, 12);
        LocalizedText style = LocalizedText.of(string(raw, "style", null), string(raw, "styleEn", null));

        return new RefereeInfo(name, matches != null && matches >= 1 && matches <= 200 ? Integer.valueOf((int) Math.rint(matches)) : null, yellow,
            inRange(raw.path("redPerMatch"), 0, 3), inRange(raw.path("penaltiesPerMatch"), 0, 3), inRange(raw.path("foulsPerMatch"), 5, 60),
            style.tr().isEmpty() ? null : style, strictness(yellow), var, avar, null, null, CountryCodes.fromName(string(raw, "country", null)));
    }

    /**
     * @param raw Modelin "form" alanı
     * @param match Maç
     * @return Yalnızca son 5 maç ve önceki maç (gerisi API-Football'dan gelir), ev sahibi önce; verisi olmayan takım yok
     */
    static List<TeamForm> form(JsonNode raw, MatchSummary match) {
        LocalDate matchDay = match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        Map<String, TeamForm> forms = new LinkedHashMap<>();
        for (JsonNode node : raw) {
            String team = team(string(node, "team", null), match);
            String last5 = last5(string(node, "last5", null));
            LocalDate lastMatch = lastMatchDate(string(node, "lastMatchDate", null), matchDay);
            if (team == null || (last5 == null && lastMatch == null)) {
                continue;
            }

            String competition = string(node, "lastMatchCompetition", "").strip();
            boolean usable = lastMatch != null && !competition.isEmpty() && competition.length() <= 60;
            forms.putIfAbsent(team, new TeamForm(team, last5, null, null, null, null, lastMatch, usable ? competition : null, null, null, null, null, null,
                null, null, null, null));
        }

        return homeFirst(new ArrayList<>(forms.values()), match, TeamForm::team);
    }

    /**
     * Muhtemel 11'ler. Tam 11 farklı ad yoksa ya da 11 kesin eksik bir oyuncu içeriyorsa takım atılır (yanlış 11 göstermektense hiç göstermemek).
     *
     * @param raw Modelin "lineups" alanı
     * @param match Maç
     * @param squads Takım kadroları
     * @param absences Eksik oyuncular
     * @return Muhtemel 11'ler, ev sahibi önce
     */
    static List<TeamLineup> lineups(JsonNode raw, MatchSummary match, Map<String, List<LineupPlayer>> squads, List<TeamAbsence> absences) {
        Map<String, TeamLineup> lineups = new LinkedHashMap<>();
        for (JsonNode node : raw) {
            String team = team(string(node, "team", null), match);
            if (team == null || lineups.containsKey(team) || !node.path("players").isArray()) {
                continue;
            }

            List<String> names = names(node.path("players"));
            Set<String> ruledOut = RecentLineups.ruledOut(team, absences).stream().map(a -> plain(a.player())).collect(Collectors.toSet());
            if (names.size() != XI || names.stream().anyMatch(name -> ruledOut.contains(plain(name)))) {
                continue;
            }

            List<LineupPlayer> squad = squads.getOrDefault(team, List.of());
            List<LineupPlayer> players = names.stream().map(name -> {
                LineupPlayer found = SquadMatcher.find(name, squad);

                return found == null ? new LineupPlayer(name, null, null, null, null)
                    : new LineupPlayer(name, found.number(), found.position(), found.playerId(), found.photo());
            }).toList();
            lineups.put(team, new TeamLineup(team, formation(string(node, "formation", null)), players, TeamLineup.PROBABLE, null));
        }

        return homeFirst(new ArrayList<>(lineups.values()), match, TeamLineup::team);
    }

    /**
     * @param text Diziliş
     * @return "4-2-3-1" biçimi (2-5 sayı, her biri 1-6, toplam 10); geçersizse null
     */
    static String formation(String text) {
        if (text == null || !text.strip().matches("[1-6](-[1-6]){1,4}")) {
            return null;
        }

        String formation = text.strip();

        return formation.chars().filter(Character::isDigit).map(digit -> digit - '0').sum() == 10 ? formation : null;
    }

    /**
     * Yayıncı: metin beklenir ama dizi ya da nesne de gelebilir; ilk metin alınır.
     *
     * @param raw Modelin "broadcast" alanı
     * @return Biçimlenmiş kanal adı; bilinmiyorsa ya da ad değil cümleyse null
     */
    static String broadcaster(JsonNode raw) {
        String text = raw.isString() ? raw.stringValue() : null;
        if (raw.isArray() || raw.isObject()) {
            for (JsonNode value : raw) {
                if (value.isString()) {
                    text = value.stringValue();
                    break;
                }
            }
        }

        String name = text == null ? "" : text.strip();
        if (name.length() < 2 || name.length() > 60 || name.contains("\n") || name.chars().noneMatch(Character::isLetter)
            || UNKNOWN_BROADCASTERS.contains(name.toLowerCase(Locale.ROOT))) {
            return null;
        }

        return Broadcasters.precise(name);
    }

    /**
     * @param raw Modelin "globalInterest" alanı (sayı ya da sayı metni)
     * @return 0-100 arası ilgi; okunamazsa null
     */
    static Integer interest(JsonNode raw) {
        Double value = number(raw);

        return value == null ? null : Integer.valueOf((int) Math.rint(Math.max(0, Math.min(100, value))));
    }

    /**
     * @param raw Modelin "closedDoors" alanı (true ya da "true" metni)
     * @return Maç seyircisizse true; diğer her değerde null (bilinmiyor / seyircili)
     */
    static Boolean closedDoors(JsonNode raw) {
        return raw != null && raw.isValueNode() && "true".equalsIgnoreCase(raw.asString("")) ? Boolean.TRUE : null;
    }

    private static Integer sum(JsonNode usage, String first, String second) {
        Double a = number(usage.path(first));
        Double b = number(usage.path(second));

        return a == null && b == null ? null : Integer.valueOf((int) ((a == null ? 0 : a) + (b == null ? 0 : b)));
    }

    // Önce birebir, olmazsa biri diğerini içeriyorsa ("Trabzonspor A.Ş." => "Trabzonspor"); tanınmayan takım null.
    private static String team(String text, MatchSummary match) {
        if (text == null || text.isBlank()) {
            return null;
        }

        String team = text.strip();
        List<String> names = List.of(match.homeTeam(), match.awayTeam());
        for (String name : names) {
            if (team.equalsIgnoreCase(name)) {
                return name;
            }
        }

        String lower = team.toLowerCase(Locale.ROOT);
        for (String name : names) {
            String other = name.toLowerCase(Locale.ROOT);
            if (lower.contains(other) || other.contains(lower)) {
                return name;
            }
        }

        return null;
    }

    // Tanınmayan durum "Doubtful": belirsizlik varsa şüpheli göstermek, kesin "oynamayacak" demekten güvenlidir.
    private static String status(String text) {
        return switch (text == null ? "" : text.strip().toLowerCase(Locale.ROOT)) {
            case "suspended" -> TeamAbsence.SUSPENDED;
            case "notinsquad", "not_in_squad", "not in squad" -> TeamAbsence.NOT_IN_SQUAD;
            case "injured" -> TeamAbsence.INJURED;
            default -> TeamAbsence.DOUBTFUL;
        };
    }

    // VAR / AVAR adı: makul uzunlukta, rakamsız ve orta hakemden farklı bir ad; değilse null.
    private static String official(String text, String referee) {
        String name = text == null ? "" : text.strip();
        boolean plausible = !name.isEmpty() && name.length() <= 60 && name.chars().anyMatch(Character::isLetter) && name.chars().noneMatch(Character::isDigit);

        return plausible && !name.equalsIgnoreCase("null") && !samePerson(name, referee) ? name : null;
    }

    // "Halil Umut Meler" ~ "H. U. Meler" ~ "Meler": 3+ harfli ortak parça yeterli.
    private static boolean samePerson(String first, String second) {
        Set<String> tokens = nameTokens(first);
        tokens.retainAll(nameTokens(second));

        return !tokens.isEmpty();
    }

    private static Set<String> nameTokens(String name) {
        Set<String> tokens = new HashSet<>();
        for (String token : plain(name).split("[ .\\-']+")) {
            if (token.length() >= 3) {
                tokens.add(token);
            }
        }

        return tokens;
    }

    private static String plain(String text) {
        return SquadMatcher.withoutAccents(text.replace('ı', 'i').replace('İ', 'I'));
    }

    private static String strictness(Double yellowPerMatch) {
        if (yellowPerMatch == null) {
            return null;
        }

        return yellowPerMatch >= 5.0 ? "Strict" : yellowPerMatch < 3.5 ? "Lenient" : "Balanced";
    }

    // W / D / L (Türkçe G / B / M de kabul edilir); bilinmeyen harf ya da 5'ten uzun dizi güvenilmez sayılır.
    private static String last5(String text) {
        if (text == null) {
            return null;
        }

        String letters = text.toUpperCase(Locale.ROOT).replaceAll("[ ,\\-/]", "").replace('G', 'W').replace('B', 'D').replace('M', 'L');

        return letters.matches("[WDL]{1,5}") ? letters : null;
    }

    // Bu maçtan önce ve en fazla 30 gün önce değilse güvenilmez sayılır.
    private static LocalDate lastMatchDate(String text, LocalDate matchDay) {
        if (text == null) {
            return null;
        }

        try {
            LocalDate date = LocalDate.parse(text.strip());

            return date.isBefore(matchDay) && !date.isBefore(matchDay.minusDays(30)) ? date : null;
        } catch (DateTimeParseException ex) {
            return null;
        }
    }

    // Oyuncu adı metin ya da { "name": ... } olabilir; tekrar edenler (büyük / küçük harf farkı gözetmeden) atılır.
    private static List<String> names(JsonNode players) {
        Map<String, String> names = new LinkedHashMap<>();
        for (JsonNode player : players) {
            String name = (player.isString() ? player.stringValue() : string(player, "name", "")).strip();
            if (!name.isEmpty()) {
                names.putIfAbsent(name.toLowerCase(Locale.ROOT), name);
            }
        }

        return List.copyOf(names.values());
    }

    private static <T> List<T> homeFirst(List<T> items, MatchSummary match, java.util.function.Function<T, String> team) {
        items.sort(Comparator.comparingInt(item -> team.apply(item).equals(match.homeTeam()) ? 0 : 1));

        return items;
    }

    private static Double inRange(JsonNode node, double min, double max) {
        Double value = number(node);

        return value != null && value >= min && value <= max ? Double.valueOf(PoissonMath.round(value, 2)) : null;
    }

    // Model sayıları bazen tırnak içinde yazar ("4.8"); bunlar da okunur.
    private static Double number(JsonNode node) {
        if (node.isNumber()) {
            return node.doubleValue();
        } else if (node.isString() && node.stringValue().strip().matches("-?[0-9]{1,12}(\\.[0-9]{1,12})?")) {
            return Double.valueOf(node.stringValue().strip());
        }

        return null;
    }

    private static String string(JsonNode node, String field, String fallback) {
        JsonNode value = node.path(field);

        return value.isString() ? value.stringValue() : fallback;
    }
}
