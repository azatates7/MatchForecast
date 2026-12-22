package com.matchforecast.backendv2.referees;

import java.io.IOException;
import java.io.InputStream;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.function.BiFunction;

import com.matchforecast.backendv2.forecasts.SquadValues;
import com.matchforecast.backendv2.models.common.match.LeagueStandings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.StandingRow;
import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Takım gücü (güçlü / orta / zayıf), hakem özetindeki maç türü için; v1'deki TeamStrength ile aynı dosya (team-strength.json) ve kurallar.
 * - Ulusal yarışma: ülkenin güçlü takım listesi ve puan durumunda Şampiyonlar Ligi sırasındaki takım güçlü; diğerleri küme düşme hattına en çok WEAK_MARGIN puan uzaklıktaysa zayıf, değilse orta. Puan durumu yoksa ya da küme düşme yoksa listede olmayanlar orta.
 * - Uluslararası ("World"): kulüplerde UEFA katsayı sırası, milli takımlarda FIFA sırası; ilk 20 güçlü, 150'ye kadar orta, sonrası zayıf. Listede olmayan kulüp zayıf, milli takım bilinmez.
 * - Avrupa kupasında popüler ligin kulübü maça göre yükseltilir (adjustPair).
 * - Dosya v1 ile birlikte elle güncellenir (v1: backend/MatchForecast.Api/Data/team-strength.json).
 */
@Component
public class TeamStrength {

    public static final int STRONG_RANK = 20;
    public static final int AVERAGE_RANK = 150;
    public static final int WEAK_MARGIN = 2;
    public static final String INTERNATIONAL = "World";

    private static final String RESOURCE = "/team-strength.json";
    private static final List<String> CLUB_COMPETITION_WORDS = List.of("champions league", "europa", "conference", "super cup", "club world cup");
    // Ligleri popüler olan UEFA ülkeleri (UEFA sıralamasındaki ülke kodları).
    private static final Set<String> POPULAR_ASSOCIATIONS = Set.of("TUR", "ENG", "ESP", "ITA", "GER", "FRA", "NED", "POR", "BEL", "SCO");

    /**
     * Seviye; sıra önemli (güçlü en üstte).
     */
    public enum Tier {
        STRONG,
        AVERAGE,
        WEAK
    }

    /**
     * @param level Seviye
     * @param order Puan durumu sırası ya da sıralamadaki yeri; bilinmiyorsa Integer.MAX_VALUE
     * @param popular Avrupa kupasında popüler bir ligin kulübü mü
     */
    public record TeamTier(Tier level, int order, boolean popular) {

        TeamTier withLevel(Tier newLevel) {
            return new TeamTier(newLevel, order, popular);
        }
    }

    /**
     * @param home Ev sahibi
     * @param away Deplasman
     */
    public record Pair(TeamTier home, TeamTier away) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    record StrongList(String country, List<String> teams) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    record RankedEntry(int rank, String name, String country, List<String> aliases) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    record Ranking(List<RankedEntry> clubs, List<RankedEntry> teams) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    record FileRoot(List<StrongList> strongTeams, Ranking uefaClubRanking, Ranking fifaRanking) {
    }

    private final FileRoot data;
    private final SquadValues squadValues;

    /**
     * @param json JSON eşleyici
     * @param squadValues Kadro değerleri (büyük lig kulübü mü)
     */
    public TeamStrength(JsonMapper json, SquadValues squadValues) {
        this.squadValues = squadValues;
        try (InputStream stream = TeamStrength.class.getResourceAsStream(RESOURCE)) {
            if (stream == null) {
                throw new IllegalStateException("Resource " + RESOURCE + " not found.");
            }

            this.data = json.readValue(stream, FileRoot.class);
        } catch (IOException ex) {
            throw new IllegalStateException("team-strength.json could not be read.", ex);
        }
    }

    /**
     * Yarışma için takım sınıflandırıcısı.
     *
     * @param match Maç (ülke ve lig adı yarışma türü için)
     * @param standings Puan durumu; yoksa null
     * @return Takım numarası ve adından seviye; bilinmiyorsa null döndüren işlev
     */
    public BiFunction<Integer, String, TeamTier> classifier(MatchSummary match, LeagueStandings standings) {
        if (INTERNATIONAL.equals(match.country())) {
            String league = match.league().toLowerCase(Locale.ROOT);
            boolean club = CLUB_COMPETITION_WORDS.stream().anyMatch(league::contains);

            return (id, name) -> club ? clubTier(name) : nationTier(name);
        }

        List<String> strong = new ArrayList<>();
        if (data.strongTeams() != null) {
            data.strongTeams().stream()
                .filter(list -> list.country() != null && list.country().equalsIgnoreCase(match.country()) && list.teams() != null)
                .forEach(list -> strong.addAll(list.teams()));
        }

        List<StandingRow> rows = standings == null ? List.of() : standings.rows();
        Integer line = rows.stream()
            .filter(row -> row.description() != null && row.description().toLowerCase(Locale.ROOT).contains("relegation"))
            .map(StandingRow::points)
            .max(Integer::compare)
            .orElse(null);

        return (id, name) -> {
            StandingRow row = rows.stream().filter(r -> id != null && id.equals(r.teamId())).findFirst()
                .orElseGet(() -> rows.stream().filter(r -> SquadValues.normalize(r.team()).equals(SquadValues.normalize(name))).findFirst().orElse(null));
            int order = row == null ? Integer.MAX_VALUE : row.rank();
            if (strong.stream().anyMatch(s -> sameTeam(s, name) || (row != null && sameTeam(s, row.team())))) {
                return new TeamTier(Tier.STRONG, order, false);
            } else if (row != null && row.description() != null && row.description().toLowerCase(Locale.ROOT).contains("champions league")) {
                return new TeamTier(Tier.STRONG, order, false);
            } else if (!rows.isEmpty() && row == null) {
                return null;
            } else if (row != null && line != null && row.points() <= line + WEAK_MARGIN) {
                return new TeamTier(Tier.WEAK, order, false);
            }

            return new TeamTier(Tier.AVERAGE, order, false);
        };
    }

    /**
     * Kulübün UEFA katsayı sırasına göre seviyesi; ilk 150'de olmayan kulüp zayıf.
     *
     * @param name Kulüp adı
     * @return Seviye
     */
    public TeamTier clubTier(String name) {
        RankedEntry entry = findEntry(data.uefaClubRanking() == null ? null : data.uefaClubRanking().clubs(), name);
        boolean popular = (entry != null && entry.country() != null && POPULAR_ASSOCIATIONS.contains(entry.country())) || squadValues.find(name) != null;
        TeamTier tier = rankTier(entry == null ? null : entry.rank());
        if (tier == null) {
            tier = new TeamTier(Tier.WEAK, Integer.MAX_VALUE, false);
        }

        return new TeamTier(tier.level(), tier.order(), popular);
    }

    /**
     * @param name Ülke adı
     * @return FIFA sırasına göre seviye; listede yoksa null
     */
    public TeamTier nationTier(String name) {
        RankedEntry entry = findEntry(data.fifaRanking() == null ? null : data.fifaRanking().teams(), name);

        return rankTier(entry == null ? null : entry.rank());
    }

    /**
     * Avrupa kupasında iki kulübün seviyesini maça göre düzeltir: popüler ligden kulüp popüler olmayan zayıf kulübe karşı güçlü; iki popüler kulüp de zayıf görünüyorsa ikisi de güçlü.
     *
     * @param home Ev sahibi
     * @param away Deplasman
     * @return Düzeltilmiş seviyeler
     */
    public static Pair adjustPair(TeamTier home, TeamTier away) {
        if (home == null || away == null) {
            return new Pair(home, away);
        } else if (home.popular() && away.popular() && home.level() == Tier.WEAK && away.level() == Tier.WEAK) {
            return new Pair(home.withLevel(Tier.STRONG), away.withLevel(Tier.STRONG));
        } else if (home.popular() && !away.popular() && away.level() == Tier.WEAK) {
            return new Pair(home.withLevel(Tier.STRONG), away);
        } else if (away.popular() && !home.popular() && home.level() == Tier.WEAK) {
            return new Pair(home, away.withLevel(Tier.STRONG));
        }

        return new Pair(home, away);
    }

    /**
     * Dosyadaki ad API adıyla eşleşiyor mu: tek kelimelik ad tam eşleşmeli, çok kelimelide API adının o kelimelerin hepsini içermesi yeter.
     *
     * @param listed Dosyadaki ad
     * @param name API adı
     * @return Aynı takım görünüyorsa true
     */
    public static boolean sameTeam(String listed, String name) {
        Set<String> x = words(listed);
        Set<String> y = words(name);
        if (x.isEmpty() || y.isEmpty()) {
            return false;
        }

        return x.size() == 1 ? x.equals(y) : y.containsAll(x);
    }

    private static TeamTier rankTier(Integer rank) {
        if (rank == null) {
            return null;
        } else if (rank <= STRONG_RANK) {
            return new TeamTier(Tier.STRONG, rank, false);
        } else if (rank <= AVERAGE_RANK) {
            return new TeamTier(Tier.AVERAGE, rank, false);
        }

        return new TeamTier(Tier.WEAK, rank, false);
    }

    private static RankedEntry findEntry(List<RankedEntry> entries, String name) {
        if (entries == null) {
            return null;
        }

        for (RankedEntry entry : entries) {
            List<String> names = new ArrayList<>();
            names.add(entry.name());
            if (entry.aliases() != null) {
                names.addAll(entry.aliases());
            }

            if (names.stream().anyMatch(candidate -> candidate != null && sameTeam(candidate, name))) {
                return entry;
            }
        }

        return null;
    }

    private static Set<String> words(String name) {
        String replaced = name.replace('ø', 'o').replace('Ø', 'O').replace('ð', 'd').replace('đ', 'd');

        return new HashSet<>(Arrays.stream(SquadValues.normalize(replaced).split(" ")).filter(word -> !word.isEmpty()).toList());
    }
}