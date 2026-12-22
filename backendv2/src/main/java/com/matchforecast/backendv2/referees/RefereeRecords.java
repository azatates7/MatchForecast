package com.matchforecast.backendv2.referees;

import java.math.BigDecimal;
import java.math.RoundingMode;
import java.text.Normalizer;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.function.BiFunction;
import java.util.function.Function;
import java.util.function.Predicate;
import java.util.function.ToIntFunction;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.matchforecast.backendv2.matches.ApiFootballModels;
import com.matchforecast.backendv2.matches.ApiFootballModels.FixtureItem;
import com.matchforecast.backendv2.matches.ApiFootballModels.FixturesResponse;
import com.matchforecast.backendv2.matches.MatchData.LeagueStandings;
import com.matchforecast.backendv2.matches.MatchDataParsers.NamedRef;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchSummary;
import com.matchforecast.backendv2.referees.TeamStrength.Pair;
import com.matchforecast.backendv2.referees.TeamStrength.Tier;
import com.matchforecast.backendv2.referees.TeamStrength.TeamTier;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Component;

/**
 * Hakemin bu sezon bu ligde yönettiği maçların maç türüne göre özeti; v1'deki RefereeRecordBuilder ile aynı kurallar ve aynı JSON.
 * - Kaynak yalnızca API-Football: ligin sezon maçları (hakem, skor; lig başına 12 saatte tek istek) ve hakemin son MAX_FIXTURES maçının kart / penaltı sayıları (maç başına 30 gün önbellek, 20'şerli tek istek). AI çağrılmaz.
 * - Hakem eşleşmesi: soyadı aynı ve ilk adın baş harfi aynı ("Fatih Tokail" ~ "F. Tokail"); aksan / büyük harf yok sayılır.
 * - Maç türü TeamStrength'ten; "üst" takım seviyesi yüksek olan, aynı seviyede puan durumu / sıralamada yukarıdaki.
 * - Bu turnuvada maçı MIN_FIXTURES'tan azsa önce ülkenin üst ligindeki bu sezonki maçlar, hâlâ azsa önceki sezon eklenir; başlıkta kullanılan ligler yazılır.
 * - Kart olayları alınamazsa özet sonuçlarla döner (kart sütunları boş).
 */
@Component
public class RefereeRecords {

    public static final int MAX_FIXTURES = 20;
    public static final int MIN_FIXTURES = 5;

    public static final String ALL = "All";
    public static final String BIG_MATCH = "BigMatch";
    public static final String STRONG_VS_AVERAGE = "StrongVsAverage";
    public static final String STRONG_VS_WEAK = "StrongVsWeak";
    public static final String AVERAGE_VS_AVERAGE = "AverageVsAverage";
    public static final String AVERAGE_VS_WEAK = "AverageVsWeak";
    public static final String WEAK_VS_WEAK = "WeakVsWeak";

    private static final Log LOG = LogFactory.getLog(RefereeRecords.class);
    private static final List<String> CATEGORY_ORDER = List.of(BIG_MATCH, STRONG_VS_AVERAGE, STRONG_VS_WEAK, AVERAGE_VS_AVERAGE, AVERAGE_VS_WEAK,
        WEAK_VS_WEAK);

    /**
     * Ülkenin üst ligi; kupa ya da alt lig maçında hakemin bu ligdeki maçları da kullanılır.
     *
     * @param id Lig numarası
     * @param name Lig adı
     */
    record TopLeague(int id, String name) {
    }

    private static final Map<String, TopLeague> TOP_LEAGUES = Map.ofEntries(
        Map.entry("turkey", new TopLeague(203, "Süper Lig")), Map.entry("england", new TopLeague(39, "Premier League")),
        Map.entry("spain", new TopLeague(140, "La Liga")), Map.entry("italy", new TopLeague(135, "Serie A")),
        Map.entry("germany", new TopLeague(78, "Bundesliga")), Map.entry("france", new TopLeague(61, "Ligue 1")),
        Map.entry("netherlands", new TopLeague(88, "Eredivisie")), Map.entry("portugal", new TopLeague(94, "Primeira Liga")),
        Map.entry("belgium", new TopLeague(144, "Jupiler Pro League")), Map.entry("scotland", new TopLeague(179, "Premiership")),
        Map.entry("greece", new TopLeague(197, "Super League 1")), Map.entry("austria", new TopLeague(218, "Bundesliga")),
        Map.entry("switzerland", new TopLeague(207, "Super League")), Map.entry("denmark", new TopLeague(119, "Superliga")),
        Map.entry("sweden", new TopLeague(113, "Allsvenskan")), Map.entry("norway", new TopLeague(103, "Eliteserien")),
        Map.entry("poland", new TopLeague(106, "Ekstraklasa")), Map.entry("czech-republic", new TopLeague(345, "Czech Liga")),
        Map.entry("saudi-arabia", new TopLeague(307, "Pro League")), Map.entry("usa", new TopLeague(253, "Major League Soccer")),
        Map.entry("brazil", new TopLeague(71, "Serie A")), Map.entry("argentina", new TopLeague(128, "Liga Profesional")));

    // ---------- Modeller (v1 ile aynı alanlar) ----------

    /**
     * Ligin bitmiş bir maçı; v1'deki RefereeFixture.
     *
     * @param fixtureId Maç
     * @param kickoff Başlama
     * @param referee Hakem (ülke eki atılmış)
     * @param homeTeamId Ev sahibi numarası
     * @param homeTeam Ev sahibi
     * @param awayTeamId Deplasman numarası
     * @param awayTeam Deplasman
     * @param homeGoals Ev sahibi golü
     * @param awayGoals Deplasman golü
     * @param firstHalfHome Ev sahibinin ilk yarı golü; bilinmiyorsa null
     * @param firstHalfAway Deplasmanın ilk yarı golü; bilinmiyorsa null
     */
    public record RefereeFixture(int fixtureId, OffsetDateTime kickoff, String referee, Integer homeTeamId, String homeTeam, Integer awayTeamId,
                                 String awayTeam, Integer homeGoals, Integer awayGoals, Integer firstHalfHome, Integer firstHalfAway) {

        /**
         * İlk yarı skoru bilinmeyen maç.
         */
        public RefereeFixture(int fixtureId, OffsetDateTime kickoff, String referee, Integer homeTeamId, String homeTeam, Integer awayTeamId,
                              String awayTeam, Integer homeGoals, Integer awayGoals) {
            this(fixtureId, kickoff, referee, homeTeamId, homeTeam, awayTeamId, awayTeam, homeGoals, awayGoals, null, null);
        }
    }

    /**
     * Maçın kart ve penaltı sayıları; v1'deki FixtureDiscipline.
     *
     * @param fixtureId Maç
     * @param homeYellow Ev sahibi sarı
     * @param awayYellow Deplasman sarı
     * @param homeRed Ev sahibi kırmızı (ikinci sarı dahil)
     * @param awayRed Deplasman kırmızı
     * @param homePenalties Ev sahibine verilen penaltı (atılan + kaçan)
     * @param awayPenalties Deplasmana verilen penaltı
     */
    public record FixtureDiscipline(int fixtureId, int homeYellow, int awayYellow, int homeRed, int awayRed, int homePenalties, int awayPenalties) {
    }

    /**
     * V1'deki RefereeRecord.
     *
     * @param referee Hakem
     * @param league Lig (birden çok ligin maçı kullanıldıysa " · " ile)
     * @param matchCategory Bu maçın türü; bilinmiyorsa null
     * @param categories "All" ve maç türüne göre özetler
     */
    public record RefereeRecord(String referee, String league, String matchCategory, List<CategoryStats> categories) {
    }

    /**
     * V1'deki RefereeCategoryStats (alan adları ve sırası aynı).
     */
    public record CategoryStats(String category, int matches, Double goalsPerMatch, Double yellowPerMatch, Double redPerMatch, Double penaltiesPerMatch,
                                int strongerWins, int strongerDraws, int strongerLosses, Double strongerYellowPerMatch, Double weakerYellowPerMatch,
                                Integer strongerPenalties, Integer weakerPenalties, int homeWins, int homeDraws, int homeLosses, Double homeYellowPerMatch,
                                Double awayYellowPerMatch, Integer homePenalties, Integer awayPenalties) {
    }

    // ---------- fixtures?ids= cevabı (olaylarla) ----------

    /**
     * @param errors Hata alanı
     * @param response Maçlar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record FixturesWithEventsResponse(Object errors, List<FixtureWithEvents> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param fixture Maç
     * @param teams Takımlar
     * @param events Olaylar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record FixtureWithEvents(ApiFootballModels.Fixture fixture, ApiFootballModels.Teams teams, List<DisciplineEvent> events) {
    }

    /**
     * @param team Takım
     * @param type Card / Goal / ...
     * @param detail Ayrıntı
     * @param comments Açıklama
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record DisciplineEvent(NamedRef team, String type, String detail, String comments) {
    }

    private final MatchDataProvider data;
    private final TeamStrength strength;

    /**
     * @param data Maç verileri (sezon maçları, kart / penaltı sayıları)
     * @param strength Takım gücü
     */
    public RefereeRecords(MatchDataProvider data, TeamStrength strength) {
        this.data = data;
        this.strength = strength;
    }

    /**
     * Maçın hakeminin özetini yükler.
     *
     * @param match Maç
     * @param standings Puan durumu (takım gücü için); yoksa null
     * @return Özet; hakem, lig ya da sezon bilinmiyorsa veya hakemin maçı yoksa null
     */
    public RefereeRecord load(MatchSummary match, LeagueStandings standings) {
        if (match.referee() == null || match.leagueId() == null || match.season() == null) {
            return null;
        }

        String referee = match.referee();
        List<RefereeFixture> fixtures = new ArrayList<>(refereeFixtures(data.seasonFixtures(match.leagueId(), match.season()), match, referee));
        List<String> leagues = new ArrayList<>(List.of(match.league()));

        // Kupa / alt lig maçında hakemin bu turnuvadaki maçı azdır: ülkenin üst liginde bu sezon yönettiği maçlar eklenir.
        TopLeague top = TOP_LEAGUES.get(match.country().toLowerCase(Locale.ROOT));
        if (fixtures.size() < MIN_FIXTURES && top != null && top.id() != match.leagueId()) {
            List<RefereeFixture> added = tryFixtures(top.id(), match.season(), match, referee);
            if (!added.isEmpty()) {
                fixtures.addAll(added);
                leagues.add(top.name());
            }
        }

        // Hâlâ azsa (sezon başı, lige yeni gelen hakem) önceki sezonun maçları da eklenir.
        if (fixtures.size() < MIN_FIXTURES) {
            fixtures.addAll(tryFixtures(match.leagueId(), match.season() - 1, match, referee));
        }

        fixtures.sort(Comparator.comparing(RefereeFixture::kickoff).reversed());
        List<RefereeFixture> latest = fixtures.stream().limit(MAX_FIXTURES).toList();
        if (latest.isEmpty()) {
            return null;
        }

        List<FixtureDiscipline> discipline = List.of();
        try {
            discipline = data.discipline(latest.stream().map(RefereeFixture::fixtureId).toList());
        } catch (RuntimeException ex) {
            LOG.warn("Referee record: card events unavailable for fixture " + match.id() + "; summary built from results only: " + ex.getMessage());
        }

        RefereeRecord record = build(match, referee, latest, discipline, standings);
        if (record != null && leagues.size() > 1) {
            return new RefereeRecord(record.referee(), String.join(" · ", leagues), record.matchCategory(), record.categories());
        }

        return record;
    }

    private List<RefereeFixture> tryFixtures(int league, int season, MatchSummary match, String referee) {
        try {
            return refereeFixtures(data.seasonFixtures(league, season), match, referee);
        } catch (RuntimeException ex) {
            LOG.warn("Referee record: fixtures unavailable for league " + league + " season " + season + ": " + ex.getMessage());

            return List.of();
        }
    }

    private static List<RefereeFixture> refereeFixtures(List<RefereeFixture> season, MatchSummary match, String referee) {
        return (season == null ? List.<RefereeFixture>of() : season).stream()
            .filter(fixture -> fixture.fixtureId() != match.id() && fixture.kickoff().isBefore(match.kickoff()) && fixture.referee() != null
                && sameReferee(fixture.referee(), referee))
            .toList();
    }

    // ---------- Özet ----------

    private record Row(RefereeFixture fixture, String category, Boolean strongerHome, FixtureDiscipline discipline) {
    }

    /**
     * Hakemin maçlarından maç türüne göre özet; v1'deki Build.
     *
     * @param match Bu maç
     * @param referee Hakem
     * @param fixtures Hakemin bitmiş maçları
     * @param discipline Kart / penaltı sayıları (bulunanlar)
     * @param standings Puan durumu; yoksa null
     * @return Özet; maç yoksa null
     */
    public RefereeRecord build(MatchSummary match, String referee, List<RefereeFixture> fixtures, List<FixtureDiscipline> discipline,
                               LeagueStandings standings) {
        if (fixtures.isEmpty()) {
            return null;
        }

        BiFunction<Integer, String, TeamTier> tierOf = strength.classifier(match, standings);
        Map<Integer, FixtureDiscipline> cards = new HashMap<>();
        discipline.forEach(item -> cards.putIfAbsent(item.fixtureId(), item));

        List<Row> rows = fixtures.stream().map(fixture -> {
            Pair pair = TeamStrength.adjustPair(tierOf.apply(fixture.homeTeamId(), fixture.homeTeam()), tierOf.apply(fixture.awayTeamId(), fixture.awayTeam()));

            return new Row(fixture, category(pair.home(), pair.away()), strongerHome(pair.home(), pair.away()), cards.get(fixture.fixtureId()));
        }).toList();

        List<CategoryStats> categories = new ArrayList<>();
        categories.add(stats(ALL, rows));
        for (String category : CATEGORY_ORDER) {
            List<Row> inCategory = rows.stream().filter(row -> category.equals(row.category())).toList();
            if (!inCategory.isEmpty()) {
                categories.add(stats(category, inCategory));
            }
        }

        Pair matchPair = TeamStrength.adjustPair(tierOf.apply(match.homeTeamId(), match.homeTeam()), tierOf.apply(match.awayTeamId(), match.awayTeam()));

        return new RefereeRecord(referee, standings != null ? standings.league() : match.league(), category(matchPair.home(), matchPair.away()), categories);
    }

    /**
     * İki takımın gücünden maç türü (sıra önemsiz).
     *
     * @param home Ev sahibi
     * @param away Deplasman
     * @return Tür; birinin gücü bilinmiyorsa null
     */
    public static String category(TeamTier home, TeamTier away) {
        if (home == null || away == null) {
            return null;
        }

        Tier a = home.level().ordinal() <= away.level().ordinal() ? home.level() : away.level();
        Tier b = home.level().ordinal() <= away.level().ordinal() ? away.level() : home.level();
        if (a == Tier.STRONG) {
            return switch (b) {
                case STRONG -> BIG_MATCH;
                case AVERAGE -> STRONG_VS_AVERAGE;
                case WEAK -> STRONG_VS_WEAK;
            };
        } else if (a == Tier.AVERAGE) {
            return b == Tier.AVERAGE ? AVERAGE_VS_AVERAGE : AVERAGE_VS_WEAK;
        }

        return WEAK_VS_WEAK;
    }

    /**
     * Aynı hakem mi: soyadı aynı ve ilk parçaların baş harfi aynı; aksan ve büyük / küçük harf yok sayılır.
     *
     * @param a Birinci ad
     * @param b İkinci ad
     * @return Aynı kişi görünüyorsa true
     */
    public static boolean sameReferee(String a, String b) {
        List<String> x = tokens(a);
        List<String> y = tokens(b);

        return !x.isEmpty() && !y.isEmpty() && x.get(x.size() - 1).equals(y.get(y.size() - 1)) && x.get(0).charAt(0) == y.get(0).charAt(0);
    }

    private static Boolean strongerHome(TeamTier home, TeamTier away) {
        if (home == null || away == null) {
            return null;
        } else if (home.level() != away.level()) {
            return home.level().ordinal() < away.level().ordinal();
        }

        return home.order() != away.order() && home.order() != Integer.MAX_VALUE && away.order() != Integer.MAX_VALUE ? home.order() < away.order() : null;
    }

    private static CategoryStats stats(String category, List<Row> rows) {
        List<Row> scored = rows.stream().filter(row -> row.fixture().homeGoals() != null && row.fixture().awayGoals() != null).toList();
        List<Row> withCards = rows.stream().filter(row -> row.discipline() != null).toList();
        List<Row> ranked = scored.stream().filter(row -> row.strongerHome() != null).toList();
        List<Row> rankedCards = withCards.stream().filter(row -> row.strongerHome() != null).toList();

        // Üst takımın gözünden: [attığı, yediği] / [üst, alt].
        Function<Row, int[]> goals = row -> Boolean.TRUE.equals(row.strongerHome())
            ? new int[] {row.fixture().homeGoals(), row.fixture().awayGoals()}
            : new int[] {row.fixture().awayGoals(), row.fixture().homeGoals()};
        Function<Row, int[]> yellow = row -> side(row, FixtureDiscipline::homeYellow, FixtureDiscipline::awayYellow);
        Function<Row, int[]> penalties = row -> side(row, FixtureDiscipline::homePenalties, FixtureDiscipline::awayPenalties);

        return new CategoryStats(
            category,
            rows.size(),
            average(scored, row -> row.fixture().homeGoals() + row.fixture().awayGoals()),
            average(withCards, row -> row.discipline().homeYellow() + row.discipline().awayYellow()),
            average(withCards, row -> row.discipline().homeRed() + row.discipline().awayRed()),
            average(withCards, row -> row.discipline().homePenalties() + row.discipline().awayPenalties()),
            count(ranked, row -> goals.apply(row)[0] > goals.apply(row)[1]),
            count(ranked, row -> goals.apply(row)[0] == goals.apply(row)[1]),
            count(ranked, row -> goals.apply(row)[0] < goals.apply(row)[1]),
            average(rankedCards, row -> yellow.apply(row)[0]),
            average(rankedCards, row -> yellow.apply(row)[1]),
            rankedCards.isEmpty() ? null : rankedCards.stream().mapToInt(row -> penalties.apply(row)[0]).sum(),
            rankedCards.isEmpty() ? null : rankedCards.stream().mapToInt(row -> penalties.apply(row)[1]).sum(),
            count(scored, row -> row.fixture().homeGoals() > row.fixture().awayGoals()),
            count(scored, row -> row.fixture().homeGoals().equals(row.fixture().awayGoals())),
            count(scored, row -> row.fixture().homeGoals() < row.fixture().awayGoals()),
            average(withCards, row -> row.discipline().homeYellow()),
            average(withCards, row -> row.discipline().awayYellow()),
            withCards.isEmpty() ? null : withCards.stream().mapToInt(row -> row.discipline().homePenalties()).sum(),
            withCards.isEmpty() ? null : withCards.stream().mapToInt(row -> row.discipline().awayPenalties()).sum());
    }

    private static int[] side(Row row, ToIntFunction<FixtureDiscipline> home, ToIntFunction<FixtureDiscipline> away) {
        int homeValue = home.applyAsInt(row.discipline());
        int awayValue = away.applyAsInt(row.discipline());

        return Boolean.TRUE.equals(row.strongerHome()) ? new int[] {homeValue, awayValue} : new int[] {awayValue, homeValue};
    }

    private static int count(List<Row> rows, Predicate<Row> condition) {
        return (int) rows.stream().filter(condition).count();
    }

    private static Double average(List<Row> rows, ToIntFunction<Row> value) {
        if (rows.isEmpty()) {
            return null;
        }

        double mean = rows.stream().mapToInt(value).average().orElse(0);

        // C# Math.Round varsayılanı (çifte yuvarlama).
        return new BigDecimal(mean).setScale(2, RoundingMode.HALF_EVEN).doubleValue();
    }

    private static List<String> tokens(String name) {
        String decomposed = Normalizer.normalize(name.replace('ı', 'i').replace('İ', 'I'), Normalizer.Form.NFD);
        StringBuilder sb = new StringBuilder(decomposed.length());
        for (int i = 0; i < decomposed.length(); i++) {
            char c = decomposed.charAt(i);
            if (Character.getType(c) != Character.NON_SPACING_MARK) {
                sb.append(Character.toLowerCase(c));
            }
        }

        List<String> tokens = new ArrayList<>();
        for (String token : sb.toString().split("[ .\\-']")) {
            if (!token.isEmpty()) {
                tokens.add(token);
            }
        }

        return tokens;
    }

    // ---------- API-Football cevaplarının ayrıştırılması ----------

    /**
     * fixtures?league=&season=&status=FT-AET-PEN => bitmiş maçlar (hakem adı ülke eki atılmış), en yeni önce; v1'deki ParseSeasonFixtures.
     *
     * @param response Cevap
     * @return Maçlar
     */
    public static List<RefereeFixture> seasonFixtures(FixturesResponse response) {
        List<RefereeFixture> result = new ArrayList<>();
        if (response == null || response.response() == null) {
            return result;
        }

        for (FixtureItem item : response.response()) {
            if (item == null || item.fixture() == null || item.teams() == null || item.goals() == null || item.fixture().date() == null
                || item.teams().home() == null || item.teams().away() == null) {
                continue;
            }

            OffsetDateTime kickoff;
            try {
                kickoff = OffsetDateTime.parse(item.fixture().date());
            } catch (DateTimeParseException ex) {
                continue;
            }

            ApiFootballModels.Goals halfTime = item.score() == null ? null : item.score().halftime();
            result.add(new RefereeFixture(item.fixture().id(), kickoff, refereeName(item.fixture().referee()), item.teams().home().id(),
                item.teams().home().name() == null ? "" : item.teams().home().name(), item.teams().away().id(),
                item.teams().away().name() == null ? "" : item.teams().away().name(), item.goals().home(), item.goals().away(),
                halfTime == null ? null : halfTime.home(), halfTime == null ? null : halfTime.away()));
        }

        result.sort(Comparator.comparing(RefereeFixture::kickoff).reversed());

        return result;
    }

    /**
     * fixtures?ids= cevabındaki her maçın olaylarından kart ve penaltı sayıları; v1'deki ParseDiscipline.
     * Sarı: "Yellow Card"; kırmızı: "Red Card" ve "Second Yellow card"; penaltı: atılan ve kaçan. Penaltı atışları sayılmaz; olayı olmayan maç atlanır.
     *
     * @param response Cevap
     * @return Sayılar
     */
    public static List<FixtureDiscipline> discipline(FixturesWithEventsResponse response) {
        List<FixtureDiscipline> result = new ArrayList<>();
        if (response == null || response.response() == null) {
            return result;
        }

        for (FixtureWithEvents item : response.response()) {
            if (item == null || item.fixture() == null || item.teams() == null || item.events() == null || item.events().isEmpty()) {
                continue;
            }

            Integer homeId = item.teams().home() == null ? null : item.teams().home().id();
            Integer awayId = item.teams().away() == null ? null : item.teams().away().id();
            int[] counts = new int[6];
            for (DisciplineEvent event : item.events()) {
                if (event == null || (event.comments() != null && event.comments().toLowerCase(Locale.ROOT).contains("shootout"))) {
                    continue;
                }

                Integer teamId = event.team() == null ? null : event.team().id();
                boolean home = teamId != null && teamId.equals(homeId);
                boolean away = teamId != null && teamId.equals(awayId);
                if (!home && !away) {
                    continue;
                }

                String type = event.type() == null ? "" : event.type();
                String detail = event.detail() == null ? "" : event.detail().toLowerCase(Locale.ROOT);
                if (type.equalsIgnoreCase("Card")) {
                    boolean red = detail.contains("red") || detail.contains("second");
                    counts[(red ? 2 : 0) + (home ? 0 : 1)]++;
                } else if (type.equalsIgnoreCase("Goal") && detail.contains("penalty")) {
                    counts[4 + (home ? 0 : 1)]++;
                }
            }

            result.add(new FixtureDiscipline(item.fixture().id(), counts[0], counts[1], counts[2], counts[3], counts[4], counts[5]));
        }

        return result;
    }

    /**
     * @param referee API-Football hakem alanı ("Ad Soyad, Ülke")
     * @return Ülke eki atılmış ad; boşsa null
     */
    static String refereeName(String referee) {
        if (referee == null) {
            return null;
        }

        String name = referee.split(",", 2)[0].trim();

        return name.isEmpty() ? null : name;
    }
}