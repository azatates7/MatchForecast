package com.matchforecast.backendv2.forecasts.absences;

import java.io.IOException;
import java.io.InputStream;
import java.io.UncheckedIOException;
import java.nio.charset.StandardCharsets;
import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.format.DateTimeFormatter;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Objects;
import java.util.Set;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.ai.AiException;
import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.ai.GeminiClient;
import com.matchforecast.backendv2.config.AbsencesProperties;
import com.matchforecast.backendv2.config.AiProperties;
import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.matches.Squads.FixtureInjury;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.AbsenceSource;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Component;
import tools.jackson.databind.JsonNode;

/**
 * Maçın eksik oyuncularını, hakemini, formunu, muhtemel 11'lerini ve yayıncısını Gemini'nin Google aramasıyla tek istekte araştırır; v1'deki GeminiAbsenceResearcher ile aynı istem ve kurallar.
 * - API-Football'un maça özel eksik listesi ve takım kadroları isteme eklenir; sonuç bunlarla tamamlanır.
 * - Türk basınının maç önü haberlerindeki eksikler de aynı şekilde eklenir (AbsenceNews). API'de bu maçın listesi yoksa takımın son lig maçındaki sakatlar şüpheli olarak eklenir (ApiFootballInjuries.carried).
 * - Basında muhtemel 11'i bulunamayan takıma son maçlarının resmi 11'lerinden muhtemel 11 kurulur (RecentLineups).
 * - Arama ücretlidir: tekrar denenmez, kullanımı ai_usages'a yazılır ve aylık sınır (Absences__MonthlySearchLimit) aranmadan önce denetlenir.
 * - Süper Lig, Türkiye Kupası ve Türk takımının Avrupa maçında aynı aramada basının yayımladığı yapay zeka skorları da istenir (Absences__PublishedScores); haberinde doğrulanmayan atılır.
 * - Yalnızca JobsV2__AbsenceResearch açıkken arar; önbellek ve zamanlama kuralları AbsenceReports'tadır.
 */
@Component
public class AbsenceResearcher {

    static final String SYSTEM = load("/prompts/absences-system.txt");

    // Muhtemel 11 için bakılan son tam 11 sayısı ve bunları bulmak için taranan maç sayısı (alt liglerde her maçın 11'i yoktur).
    private static final int RECENT_LINEUPS = 3;
    private static final int RECENT_LINEUP_SCAN = 6;
    // İsteme eklenen kadro sınırı (takım başına); token maliyetini sınırlar.
    private static final int MAX_SQUAD_IN_PROMPT = 40;
    private static final int XI = 11;
    // Yapay zeka skorlarının haberi çıkan ligler (Süper Lig, Türkiye Kupası) ve Avrupa kupaları; Avrupa maçında takımlardan biri Türkiye'den olmalıdır.
    private static final Set<Integer> SCORE_NEWS_LEAGUES = Set.of(203, 206);
    private static final Set<Integer> EUROPEAN_CUPS = Set.of(2, 3, 848);
    private static final String TURKEY = "Turkey";
    // Son lig maçı bundan eskiyse sakat listesi taşınmaz (devre arası, milli ara).
    private static final int CARRIED_DAYS = 21;
    private static final DateTimeFormatter KICKOFF = DateTimeFormatter.ofPattern("dd MMMM yyyy HH:mm", Locale.forLanguageTag("tr-TR"));
    private static final Log LOG = LogFactory.getLog(AbsenceResearcher.class);

    private final GeminiClient gemini;
    private final AiUsageStore usage;
    private final MatchDataProvider data;
    private final SourceLinkChecker links;
    private final PublishedScoreChecker publishedScores;
    private final AbsenceNews news;
    private final AiProperties ai;
    private final AbsencesProperties options;
    private final Clock clock;
    private final boolean jobEnabled;

    /**
     * @param gemini Gemini istemcisi
     * @param usage AI kullanım kaydı
     * @param data Kadro, sakatlık ve son maçlar
     * @param links Kaynak adresi denetimi
     * @param publishedScores Haberlerdeki yapay zeka skorlarını doğrular
     * @param news Maç önü haberlerindeki eksikler
     * @param ai AI ayarları
     * @param options Araştırma ayarları
     * @param jobs İş ayarları (absenceResearch)
     * @param clock Saat
     */
    public AbsenceResearcher(GeminiClient gemini, AiUsageStore usage, MatchDataProvider data, SourceLinkChecker links,
                             PublishedScoreChecker publishedScores, AbsenceNews news, AiProperties ai, AbsencesProperties options, JobsProperties jobs, Clock clock) {
        this.gemini = gemini;
        this.usage = usage;
        this.data = data;
        this.links = links;
        this.publishedScores = publishedScores;
        this.news = news;
        this.ai = ai;
        this.options = options;
        this.clock = clock;
        this.jobEnabled = jobs.absenceResearch();
    }

    /**
     * @return Aramayı v2 yapıyorsa true (JobsV2__AbsenceResearch açık ve Gemini anahtarı var)
     */
    public boolean isEnabled() {
        return jobEnabled && ai.gemini().apiKey() != null && !ai.gemini().apiKey().isBlank();
    }

    /**
     * Sayaç okunamazsa arama engellenmez: maliyet koruması özelliği tamamen durdurmamalı.
     *
     * @return Bu ayki arama sınırı dolduysa true
     */
    public boolean monthlyLimitReached() {
        if (options.monthlySearchLimit() <= 0) {
            return false;
        }

        try {
            int used = usage.searchQueriesThisMonth();
            if (used < options.monthlySearchLimit()) {
                return false;
            }

            LOG.warn("Absence search skipped: monthly Google search limit reached (" + used + "/" + options.monthlySearchLimit()
                + "). Absences:MonthlySearchLimit");

            return true;
        } catch (RuntimeException ex) {
            LOG.warn("Monthly search count could not be read; searching anyway: " + ex.getMessage());

            return false;
        }
    }

    /**
     * Tek ücretli arama; kullanımı her durumda kaydeder. Gemini cevap verdiyse cevap okunamasa da başarılı çağrı sayılır (faturalanır).
     *
     * @param match Maç
     * @param daysAhead Maç gününe kalan gün; 0 ise maç günü, büyükse rapor "Preliminary"
     * @return Rapor
     * @throws RuntimeException Arama yapılamazsa ya da cevap okunamazsa
     */
    public AbsenceReport search(MatchSummary match, int daysAhead) {
        Map<String, List<LineupPlayer>> squads = squads(match);
        Known known = known(match, squads);
        String model = options.model() == null || options.model().isBlank() ? ai.gemini().model() : options.model();

        boolean scoreNews = hasScoreNews(match);
        AiCompletion completion = null;
        int queries = 0;
        Integer failedStatus = null;
        JsonNode candidate;
        long started = System.nanoTime();
        try {
            JsonNode root = gemini.search(model, options.thinkingLevel(), SYSTEM, userPrompt(match, daysAhead, squads, known.merge(List.of())) + (scoreNews ? "\n" + PublishedScores.prompt(match) : ""));
            completion = ResearchResponse.usage(root);
            candidate = root.path("candidates").path(0);
            queries = candidate.isObject() ? ResearchResponse.searchQueries(candidate) : 0;
        } catch (AiException ex) {
            failedStatus = ex.getUpstreamStatus();

            throw ex;
        } finally {
            usage.recordSearch(match.id(), model, completion, queries, failedStatus, Duration.ofNanos(System.nanoTime() - started));
        }

        JsonNode response = ResearchResponse.json(ResearchResponse.text(candidate));
        List<TeamAbsence> players = known.merge(ResearchResponse.players(response, match, squads));
        List<AbsenceSource> sources = ResearchResponse.groundingSources(candidate);
        if (sources.isEmpty()) {
            sources = links.reachable(ResearchResponse.writtenSources(response));
        }

        List<AiScore> aiScores = scoreNews
            ? publishedScores.verify(match, PublishedScores.claims(response.path("aiScores")), ResearchResponse.searchPages(candidate))
            : List.of();
        List<TeamLineup> lineups = withRecentLineups(match, ResearchResponse.lineups(response.path("lineups"), match, squads, players), players);

        return new AbsenceReport(daysAhead > 0 ? AbsenceReport.PRELIMINARY : AbsenceReport.READY, players, withNews(sources, known.news()),
            OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)), ResearchResponse.referee(response.path("referee"), match.referee()),
            ResearchResponse.form(response.path("form"), match), lineups, ResearchResponse.broadcaster(response.path("broadcast")),
            ResearchResponse.interest(response.path("globalInterest")), ResearchResponse.closedDoors(response.path("closedDoors")),
            aiScores.isEmpty() ? null : aiScores);
    }

    // Yapay zeka skorlarının haberi çıkan maç mı.
    private boolean hasScoreNews(MatchSummary match) {
        if (!options.publishedScores() || match.leagueId() == null) {
            return false;
        }

        return SCORE_NEWS_LEAGUES.contains(match.leagueId()) || hasTurkishTeamInEurope(match);
    }

    // Türk basınının maç önü haberi yazdığı maç mı: Türkiye'deki maçlar ve Türk takımının Avrupa maçı.
    private boolean hasMatchNews(MatchSummary match) {
        return TURKEY.equals(match.country()) || (match.leagueId() != null && (SCORE_NEWS_LEAGUES.contains(match.leagueId()) || hasTurkishTeamInEurope(match)));
    }

    // Son maçlar önbelleklidir; alınamazsa Türk takımı yok sayılır.
    private boolean hasTurkishTeamInEurope(MatchSummary match) {
        if (!EUROPEAN_CUPS.contains(match.leagueId())) {
            return false;
        }

        try {
            return playsInTurkey(match, match.homeTeamId()) || playsInTurkey(match, match.awayTeamId());
        } catch (RuntimeException ex) {
            LOG.warn("Recent matches for fixture " + match.id() + " could not be loaded; Turkish news is not searched: " + ex.getMessage());

            return false;
        }
    }

    private boolean playsInTurkey(MatchSummary match, Integer teamId) {
        return teamId != null && RecentForms.playsInTurkey(data.recentMatches(teamId), match.kickoff());
    }

    /**
     * Önbellekteki raporu API-Football'un güncel eksik listesi, maç önü haberlerindeki eksikler ve yedek muhtemel 11'le tamamlar: arama günde bir yapılır, sonradan açıklanan ceza böylece yine görünür.
     *
     * @param match Maç
     * @param report Önbellekteki rapor
     * @return Tamamlanmış rapor; arama yapılmamış raporda ya da hata olursa kendisi
     */
    public AbsenceReport supplement(MatchSummary match, AbsenceReport report) {
        if (!AbsenceReport.READY.equals(report.state()) && !AbsenceReport.PRELIMINARY.equals(report.state())) {
            return report;
        }

        try {
            Known known = known(match, squads(match));
            List<TeamAbsence> players = known.merge(report.players() == null ? List.of() : report.players());
            List<TeamLineup> lineups = report.lineups() == null ? List.of()
                : report.lineups().stream().filter(lineup -> !RecentLineups.includesRuledOut(lineup, players)).toList();

            return new AbsenceReport(report.state(), players, withNews(report.sources(), known.news()), report.checkedAt(), report.referee(), report.form(),
                withRecentLineups(match, lineups, players), report.broadcast(), report.globalInterest(), report.closedDoors(), report.aiScores());
        } catch (RuntimeException ex) {
            LOG.warn("Absences for fixture " + match.id() + " could not be supplemented; using the cached report.", ex);

            return report;
        }
    }

    /**
     * @param match Maç
     * @param daysAhead Maç gününe kalan gün
     * @param squads Takım kadroları
     * @param api API-Football'un eksikleri
     * @return Kullanıcı istemi
     */
    static String userPrompt(MatchSummary match, int daysAhead, Map<String, List<LineupPlayer>> squads, List<TeamAbsence> api) {
        return String.join("\n",
            "Maç: " + match.homeTeam() + " (ev) - " + match.awayTeam() + " (deplasman)",
            "Turnuva: " + match.league() + " (" + match.country() + ")",
            "Tarih: " + KICKOFF.format(match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL)),
            "Takım adları (team alanına birebir bunlardan birini yaz): \"" + match.homeTeam() + "\", \"" + match.awayTeam() + "\"",
            match.referee() == null
                ? "Hakem: henüz bilinmiyor; resmi atama açıklandıysa bul, açıklanmadıysa referee alanını null yaz."
                : "Hakem (resmi atama): " + match.referee() + ". Bu hakemin istatistiklerini ve tarzını ara.",
            daysAhead > 0
                ? "Not: Bugün maç günü değil, maça " + daysAhead + " gün var. Bugüne kadar açıklanmış ceza ve sakatlıkları yaz; maç gününe kadar netleşmeyecek durumları Doubtful yaz."
                : "",
            squadPrompt(squads),
            ApiFootballInjuries.prompt(api));
    }

    private static String squadPrompt(Map<String, List<LineupPlayer>> squads) {
        if (squads.isEmpty()) {
            return "";
        }

        StringBuilder text = new StringBuilder("Kadrolar (eksik oyuncunun playerId alanı için; id: ad):");
        squads.forEach((team, squad) -> text.append('\n').append(team).append(": ")
            .append(squad.stream().limit(MAX_SQUAD_IN_PROMPT).map(p -> p.playerId() + ": " + p.name()).collect(Collectors.joining("; "))));

        return text.toString();
    }

    /**
     * Muhtemel 11'i olmayan takıma son maçlarından 11, her muhtemel 11'e de muhtemel yedekler ekler. Veri alınamayan takım atlanır.
     *
     * @param match Maç
     * @param lineups Bilinen muhtemel 11'ler
     * @param players Eksik oyuncular
     * @return Muhtemel 11'ler, ev sahibi önce
     */
    private List<TeamLineup> withRecentLineups(MatchSummary match, List<TeamLineup> lineups, List<TeamAbsence> players) {
        Map<String, TeamLineup> result = new LinkedHashMap<>();
        lineups.forEach(lineup -> result.put(lineup.team(), lineup));
        addRecentLineup(match, match.homeTeam(), match.homeTeamId(), result, players);
        addRecentLineup(match, match.awayTeam(), match.awayTeamId(), result, players);

        return result.values().stream().sorted(Comparator.comparingInt(lineup -> lineup.team().equals(match.homeTeam()) ? 0 : 1)).toList();
    }

    private void addRecentLineup(MatchSummary match, String team, Integer teamId, Map<String, TeamLineup> result, List<TeamAbsence> players) {
        TeamLineup existing = result.get(team);
        if (teamId == null || (existing != null && (!TeamLineup.PROBABLE.equals(existing.kind()) || existing.substitutes() != null))) {
            return;
        }

        try {
            List<TeamLineup> recent = recentLineups(match, team, teamId);
            List<TeamAbsence> ruledOut = RecentLineups.ruledOut(team, players);
            TeamLineup probable = existing != null ? existing : RecentLineups.build(team, recent, ruledOut);
            if (probable == null) {
                return;
            }

            List<LineupPlayer> bench = RecentLineups.bench(probable, recent, ruledOut);
            result.put(team, new TeamLineup(probable.team(), probable.formation(), probable.players(), probable.kind(), probable.coach(),
                bench.isEmpty() ? null : bench));
        } catch (RuntimeException ex) {
            LOG.warn("Recent line-ups for team " + teamId + " could not be loaded; no probable XI or bench: " + ex.getMessage());
        }
    }

    // 11'i eksiksiz verilmiş son maçlar (en yeni önce); 11'i olmayan ya da eksik maç atlanır.
    private List<TeamLineup> recentLineups(MatchSummary match, String team, int teamId) {
        List<TeamRecentMatch> matches = data.recentMatches(teamId).stream()
            .filter(m -> m.fixtureId() > 0 && m.kickoff().isBefore(match.kickoff().minusMinutes(30)))
            .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed())
            .limit(RECENT_LINEUP_SCAN)
            .toList();
        List<TeamLineup> result = new ArrayList<>();
        for (TeamRecentMatch recent : matches) {
            List<TeamLineup> lineups = data.finishedLineups(recent.fixtureId());
            if (lineups != null) {
                lineups.stream().filter(l -> team.equalsIgnoreCase(l.team())).findFirst().filter(l -> l.players().size() == XI).ifPresent(result::add);
            }

            if (result.size() == RECENT_LINEUPS) {
                break;
            }
        }

        return result;
    }

    /**
     * Araştırmadan bağımsız bilinen eksikler.
     *
     * @param api API-Football'un bu maç için listesi
     * @param news Maç önü haberleri
     * @param carried Son lig maçının sakatları (şüpheli)
     */
    private record Known(List<TeamAbsence> api, AbsenceNews.Report news, List<TeamAbsence> carried) {

        List<TeamAbsence> merge(List<TeamAbsence> researched) {
            return ApiFootballInjuries.merge(ApiFootballInjuries.merge(ApiFootballInjuries.merge(researched, api, false), news.players(), true), carried, false);
        }
    }

    private Known known(MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        List<FixtureInjury> injuries = injuries(match);
        AbsenceNews.Report found = hasMatchNews(match) ? news.find(match, squads) : AbsenceNews.Report.EMPTY;
        List<TeamAbsence> carried = new ArrayList<>();
        if (injuries.isEmpty()) {
            carried.addAll(carried(match, match.homeTeam(), match.homeTeamId(), squads));
            carried.addAll(carried(match, match.awayTeam(), match.awayTeamId(), squads));
        }

        return new Known(ApiFootballInjuries.toAbsences(injuries, match, squads), found, carried);
    }

    // Takımın son lig maçındaki sakatlar (ApiFootballInjuries.carried); istekler önbelleklidir, hata olursa boş.
    private List<TeamAbsence> carried(MatchSummary match, String team, Integer teamId, Map<String, List<LineupPlayer>> squads) {
        if (teamId == null) {
            return List.of();
        }

        try {
            List<TeamLineup> since = new ArrayList<>();
            List<TeamRecentMatch> matches = data.recentMatches(teamId).stream()
                .filter(m -> m.fixtureId() > 0 && m.fixtureId() != match.id() && m.kickoff().isBefore(match.kickoff()) && m.kickoff().isAfter(match.kickoff().minusDays(CARRIED_DAYS)))
                .sorted(Comparator.comparing(TeamRecentMatch::kickoff).reversed()).toList();
            TeamRecentMatch league = matches.stream().filter(m -> Boolean.TRUE.equals(m.isLeague())).findFirst().orElse(null);
            if (league == null) {
                return List.of();
            }

            List<FixtureInjury> injuries = data.injuries(league.fixtureId()).stream().filter(i -> i.teamId() == teamId).toList();
            if (injuries.isEmpty()) {
                return List.of();
            }

            for (TeamRecentMatch recent : matches.subList(0, matches.indexOf(league) + 1)) {
                List<TeamLineup> lineups = data.finishedLineups(recent.fixtureId());
                if (lineups != null) {
                    lineups.stream().filter(l -> team.equalsIgnoreCase(l.team())).forEach(since::add);
                }
            }

            return ApiFootballInjuries.carried(injuries, since, match, squads);
        } catch (RuntimeException ex) {
            LOG.warn("Injuries of team " + teamId + " from its last league match could not be loaded: " + ex.getMessage());

            return List.of();
        }
    }

    private static List<AbsenceSource> withNews(List<AbsenceSource> sources, AbsenceNews.Report found) {
        List<AbsenceSource> result = new ArrayList<>(sources == null ? List.of() : sources);
        found.sources().stream().filter(s -> result.stream().noneMatch(known -> known.url().equals(s.url()))).forEach(result::add);

        return result;
    }

    private List<FixtureInjury> injuries(MatchSummary match) {
        try {
            List<FixtureInjury> injuries = data.injuries(match.id());

            return injuries == null ? List.of() : injuries;
        } catch (RuntimeException ex) {
            LOG.warn("Injuries for fixture " + match.id() + " could not be loaded; using the search only: " + ex.getMessage());

            return List.of();
        }
    }

    // Takım adı => kadro; numarası olmayan ya da kadrosu alınamayan takım atlanır, eksikleri yalnızca adla listelenir.
    private Map<String, List<LineupPlayer>> squads(MatchSummary match) {
        Map<String, List<LineupPlayer>> squads = new LinkedHashMap<>();
        addSquad(match.homeTeam(), match.homeTeamId(), squads);
        addSquad(match.awayTeam(), match.awayTeamId(), squads);

        return squads;
    }

    private void addSquad(String team, Integer teamId, Map<String, List<LineupPlayer>> squads) {
        if (teamId == null || squads.containsKey(team)) {
            return;
        }

        try {
            List<LineupPlayer> squad = data.squad(teamId);
            if (squad != null && !squad.isEmpty()) {
                squads.put(team, squad);
            }
        } catch (RuntimeException ex) {
            LOG.warn("Squad of team " + teamId + " could not be loaded; absences are listed by name only: " + ex.getMessage());
        }
    }

    private static String load(String resource) {
        try (InputStream stream = AbsenceResearcher.class.getResourceAsStream(resource)) {
            Objects.requireNonNull(stream, "Resource " + resource + " not found.");

            return new String(stream.readAllBytes(), StandardCharsets.UTF_8);
        } catch (IOException ex) {
            throw new UncheckedIOException(ex);
        }
    }
}
