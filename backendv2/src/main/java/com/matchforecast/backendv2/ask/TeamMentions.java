package com.matchforecast.backendv2.ask;

import java.text.Normalizer;
import java.util.List;
import java.util.Set;
import java.util.regex.Pattern;
import java.util.stream.Stream;

/**
 * Soruda adı geçen takımları bulur (AI çağrılmadan); v1'deki TeamMentions ile aynı kurallar.
 * - Aksan ve büyük / küçük harf yok sayılır; Türkçe ekler kesme işaretinden sonra ("Trabzonspor'un") ya da bitişik ("Galatasarayın") olabilir.
 * - Kısaltılmış ad da tutar ("Trabzon" => Trabzonspor); en az 5 harf aranır.
 * - Sorudaki "Trabzonspor" adı "1461 Trabzon FK" sayılmaz: "spor" ek değil, başka kulübün adıdır. Yalnızca "Trabzon" yazılırsa Trabzonspor önce gelir (SPOR_BONUS).
 * - Birçok takımda geçen sözcükler (City, United, Real ...) tek başına eşleşme sayılmaz, yalnızca adayları ayırır ("Manchester City" / "Manchester United").
 * - Altyapı, ikinci takım ve kadın takımları ("Fenerbahçe U19", "Barcelona B", "Arsenal W") yalnızca soruda yazılırsa eşleşir: "Fenerbahçe" A takımıdır.
 */
public final class TeamMentions {

    private static final double GENERIC_WEIGHT = 0.25;
    private static final int MIN_PREFIX = 5;
    private static final int MIN_DISTINCTIVE = 3;
    private static final double SPOR_BONUS = 0.1;
    private static final String SPOR = "spor";

    private static final Set<String> GENERIC = Set.of(
        "city", "united", "real", "club", "athletic", "atletico", "sporting", "spor", "town", "county", "rovers", "wanderers", "albion",
        "fc", "cf", "sc", "ac", "as", "fk", "sk", "bk", "if", "de", "la", "al", "the", "und", "saint", "st", "union", "racing", "deportivo", "dynamo", "dinamo", "women",
        // Takım adı olduğu kadar günlük sözcük de olanlar ("kazanır mı", "nice match", "derby").
        "kazan", "nice", "derby", "reading");

    // A takımı olmadığını gösteren sözcükler. Kısa olanlar yalnızca adın sonunda sayılır ("B 93" bir kulüp adıdır).
    private static final Set<String> WOMEN_WORDS = Set.of("women", "woman", "ladies", "w", "wfc", "kadin", "kadinlar", "frauen", "femenino", "feminine", "femminile");
    private static final Set<String> SECOND_TEAM_WORDS = Set.of("ii", "iii", "b", "reserves", "reserve", "youth", "primavera");
    private static final Set<String> ONLY_AT_THE_END = Set.of("w", "b", "ii", "iii");
    private static final Pattern AGE_GROUP = Pattern.compile("u[12]\\d");

    private TeamMentions() {
    }

    /**
     * Maçın takımlarının soruda ne kadar geçtiği; 1 ve üzeri maçın sorulduğu anlamına gelir.
     *
     * @param question Sorunun sözcükleri (tokens)
     * @param homeTeam Ev sahibi
     * @param awayTeam Deplasman takımı
     * @return İki takımın eşleşen sözcüklerinin ağırlığı; ayırt edici sözcük geçmiyorsa 0
     */
    public static double score(List<String> question, String homeTeam, String awayTeam) {
        return teamScore(question, homeTeam) + teamScore(question, awayTeam);
    }

    /**
     * Metni aksansız, küçük harfli sözcüklere böler.
     *
     * @param text Soru ya da takım adı
     * @return Sözcükler
     */
    public static List<String> tokens(String text) {
        String decomposed = Normalizer.normalize(text.replace('ı', 'i').replace('İ', 'I'), Normalizer.Form.NFD);
        StringBuilder clean = new StringBuilder(decomposed.length());
        for (char letter : decomposed.toCharArray()) {
            if (Character.getType(letter) == Character.NON_SPACING_MARK) {
                continue;
            }

            clean.append(Character.isLetterOrDigit(letter) ? Character.toLowerCase(letter) : ' ');
        }

        return Stream.of(clean.toString().split(" ")).filter(word -> !word.isEmpty()).toList();
    }

    private static double teamScore(List<String> question, String team) {
        double distinctive = 0;
        double generic = 0;
        List<String> parts = tokens(team);
        String squad = squadWord(parts);
        if (squad != null) {
            if (!asksSquad(question, squad)) {
                return 0;
            }

            // Sorulan altyapı / kadın takımı, aynı kulübün A takımından önce gelir.
            generic += GENERIC_WEIGHT;
        }

        for (String part : parts.stream().filter(word -> !word.equals(squad)).distinct().toList()) {
            if (question.stream().noneMatch(asked -> same(asked, part))) {
                continue;
            }

            if (GENERIC.contains(part)) {
                generic += GENERIC_WEIGHT;
            } else if (part.length() >= MIN_DISTINCTIVE) {
                distinctive += question.stream().anyMatch(asked -> part.equals(asked + SPOR)) ? 1 + SPOR_BONUS : 1;
            }
        }

        return distinctive > 0 ? distinctive + generic : 0;
    }

    // Takım adındaki "u19", "b", "w" gibi sözcük; A takımında null.
    private static String squadWord(List<String> parts) {
        for (int i = 1; i < parts.size(); i++) {
            String part = parts.get(i);
            boolean marker = WOMEN_WORDS.contains(part) || SECOND_TEAM_WORDS.contains(part);
            if (isAgeGroup(part) || (marker && (i == parts.size() - 1 || !ONLY_AT_THE_END.contains(part)))) {
                return part;
            }
        }

        return null;
    }

    // "U19", "U-19", "U 19" ve "19 yaş altı" aynı sayılır.
    private static boolean asksSquad(List<String> question, String squad) {
        if (WOMEN_WORDS.contains(squad)) {
            return question.stream().anyMatch(WOMEN_WORDS::contains);
        }

        if (question.contains(squad) || !isAgeGroup(squad)) {
            return question.contains(squad);
        }

        String age = squad.substring(1);
        for (int i = 0; i < question.size(); i++) {
            boolean afterU = i > 0 && "u".equals(question.get(i - 1));
            boolean beforeAge = i + 1 < question.size() && "yas".equals(question.get(i + 1));
            if (age.equals(question.get(i)) && (afterU || beforeAge)) {
                return true;
            }
        }

        return false;
    }

    private static boolean isAgeGroup(String word) {
        return AGE_GROUP.matcher(word).matches();
    }

    private static boolean same(String asked, String part) {
        return asked.equals(part)
            || (part.length() >= MIN_PREFIX && asked.startsWith(part) && !asked.startsWith(SPOR, part.length()))
            || (asked.length() >= MIN_PREFIX && part.startsWith(asked));
    }
}
