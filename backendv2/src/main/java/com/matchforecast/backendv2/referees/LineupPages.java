package com.matchforecast.backendv2.referees;

import java.nio.charset.Charset;
import java.time.Duration;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.regex.MatchResult;
import java.util.regex.Pattern;

import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.matches.MatchDataProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;
import org.springframework.web.util.HtmlUtils;

/**
 * Türkiye lig ve kupa maçlarının resmi 11'leri ve yedekleri, TFF'nin maç sayfasından; API-Football iki takımın 11'ini vermediyse kullanılır (v1'deki LineupPages ile aynı kurallar).
 * - API-Football kupa maçlarında ve alt liglerde kadroyu vermeyebilir ya da geç verir.
 * - Maçın sayfa numarası hakem atamalarıyla birlikte okunur (RefereePages.Officials.matchPageId).
 * - Oyuncular takım kadrosuyla forma numarası ve soyadından eşlenir; kadroda bulunmayanın yalnızca adı ve numarası gösterilir. Sayfada diziliş yoktur, bu yüzden kadro saha yerine listede görünür.
 * - Bulunan kadro API-Football'un kadro önbelleğine yazılır: maç öncesi yenileme, bildirim ve ekran aynı kadroyu görür. KEEP_FOR dolunca önce yine API'ye sorulur.
 * - Maç başına en sık CHECK_INTERVAL'de bir okunur. Fail-open: sayfa okunamazsa eldeki kadro döner.
 */
@Component
public class LineupPages {

    static final Duration KEEP_FOR = Duration.ofMinutes(30);
    static final Duration FINISHED_KEEP_FOR = Duration.ofHours(24);

    private static final Log LOG = LogFactory.getLog(LineupPages.class);
    private static final int TEAM_SIZE = 11;
    private static final Duration CHECK_INTERVAL = Duration.ofMinutes(5);
    private static final Charset PAGE_CHARSET = Charset.forName("windows-1254");
    private static final List<String> POSITION_ORDER = List.of("Goalkeeper", "Defender", "Midfielder", "Attacker");

    // Kadrolar: ilk 11, Yedekler: yedekler, TeknikKadro: teknik sorumlu.
    private static final Pattern FIELD = Pattern.compile(
        "grdTakim([12])_rpt(Kadrolar|Yedekler|TeknikKadro)_ctl\\d+_(formaNo|lnkOyuncu|lnkTeknikSorumlu)\"[^>]*>([^<]*)<");

    private final RefereePages refereePages;
    private final MatchDataProvider data;
    private final RestClient rest;
    private final String pageUrl;

    /**
     * Sayfadaki bir oyuncu.
     *
     * @param number Forma numarası
     * @param name Adı (büyük harfle)
     */
    record Listed(Integer number, String name) {
    }

    /**
     * Sayfadaki bir takımın kadrosu.
     *
     * @param players İlk 11
     * @param substitutes Yedekler
     * @param coach Teknik sorumlu; yoksa null
     */
    record Sheet(List<Listed> players, List<Listed> substitutes, String coach) {
    }

    /**
     * @param refereePages Maçların TFF'deki sayfa numaraları
     * @param data Takım kadroları ve kadro önbelleği
     * @param pageUrl TFF'nin maç sayfası (sonuna sayfa numarası eklenir); boşsa okunmaz
     */
    public LineupPages(RefereePages refereePages, MatchDataProvider data,
                       @Value("${Referees__MatchPageUrl:https://www.tff.org/Default.aspx?pageID=29&macID=}") String pageUrl) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(3));
        requestFactory.setReadTimeout(Duration.ofSeconds(5));
        this.rest = RestClient.builder()
            .requestFactory(requestFactory)
            .defaultHeader("User-Agent", "MatchForecast/1.0 (https://matchforecast.online)")
            .build();
        this.refereePages = refereePages;
        this.data = data;
        this.pageUrl = pageUrl;
    }

    /**
     * İki takımın resmi 11'i tam değilse eksik olanı TFF'nin sayfasından tamamlar.
     *
     * @param match Maç
     * @param known API-Football'un verdiği resmi 11'ler
     * @return Tamamlanan kadrolar; sayfada yoksa known
     */
    public List<TeamLineup> complete(MatchSummary match, List<TeamLineup> known) {
        if (known.size() >= 2 || pageUrl.isBlank()) {
            return known;
        }

        try {
            RefereePages.Officials officials = refereePages.find(match);
            if (officials == null || officials.matchPageId() == null || !data.markLineupPageCheck(match.id(), CHECK_INTERVAL)) {
                return known;
            }

            byte[] page = rest.get().uri(pageUrl + officials.matchPageId()).retrieve().body(byte[].class);
            String html = page == null ? "" : new String(page, PAGE_CHARSET);
            List<TeamLineup> result = new ArrayList<>();
            add(result, known, html, 1, match.homeTeam(), match.homeTeamId());
            add(result, known, html, 2, match.awayTeam(), match.awayTeamId());
            if (result.size() <= known.size()) {
                return known;
            }

            data.saveLineups(match.id(), result, MatchStatus.isFinished(match.status()) ? FINISHED_KEEP_FOR : KEEP_FOR);
            LOG.info("Lineups of fixture " + match.id() + " were read from the TFF match page (" + result.size() + " teams).");

            return result;
        } catch (RuntimeException ex) {
            LOG.warn("TFF match page of fixture " + match.id() + " could not be read: " + ex.getMessage());

            return known;
        }
    }

    private void add(List<TeamLineup> result, List<TeamLineup> known, String html, int number, String team, Integer teamId) {
        TeamLineup official = known.stream().filter(lineup -> lineup.team().equals(team)).findFirst().orElse(null);
        Sheet sheet = official == null ? parse(html, number) : null;
        if (official != null) {
            result.add(official);
        } else if (sheet != null) {
            result.add(toLineup(team, sheet, teamId == null ? List.of() : data.squad(teamId)));
        }
    }

    /**
     * Sayfadaki takımın kadrosu.
     *
     * @param html Sayfanın HTML'i
     * @param team 1: ev sahibi, 2: deplasman takımı
     * @return Kadro; ilk 11 tam değilse null
     */
    static Sheet parse(String html, int team) {
        List<Listed> players = new ArrayList<>();
        List<Listed> substitutes = new ArrayList<>();
        Integer number = null;
        String coach = null;
        for (MatchResult field : FIELD.matcher(html).results().toList()) {
            if (!field.group(1).equals(String.valueOf(team))) {
                continue;
            }

            String text = HtmlUtils.htmlUnescape(field.group(4)).strip().replaceAll("\\s+", " ");
            if (field.group(3).equals("formaNo")) {
                number = text.matches("\\d{1,3}\\.?") ? Integer.valueOf(text.replace(".", "")) : null;
            } else if (text.isEmpty()) {
                continue;
            } else if (field.group(3).equals("lnkOyuncu")) {
                (field.group(2).equals("Kadrolar") ? players : substitutes).add(new Listed(number, text));
                number = null;
            } else if (coach == null) {
                coach = RefereePages.personName(text);
            }
        }

        return players.size() == TEAM_SIZE ? new Sheet(players, substitutes, coach) : null;
    }

    /**
     * Sayfadaki kadroyu takım kadrosuyla eşler.
     *
     * @param team Takımın bizdeki adı
     * @param sheet Sayfadaki kadro
     * @param squad Takım kadrosu; bilinmiyorsa boş
     * @return Resmi 11; kaleciden hücuma, mevkisi bilinmeyenler sonda
     */
    static TeamLineup toLineup(String team, Sheet sheet, List<LineupPlayer> squad) {
        Set<Integer> used = new HashSet<>();
        List<LineupPlayer> players = sheet.players().stream().map(listed -> toPlayer(listed, squad, used)).toList();
        List<LineupPlayer> substitutes = sheet.substitutes().stream().map(listed -> toPlayer(listed, squad, used)).toList();

        return new TeamLineup(team, null, players.stream().sorted(Comparator.comparingInt(LineupPages::order)).toList(), TeamLineup.OFFICIAL, sheet.coach(),
            substitutes.isEmpty() ? null : substitutes);
    }

    private static int order(LineupPlayer player) {
        return player.position() == null ? POSITION_ORDER.size() : POSITION_ORDER.indexOf(player.position());
    }

    // Soyadı tutmalı; ayrıca forma numarası ya da adın baş harfi aynı olmalı (numara önce gelir).
    private static LineupPlayer toPlayer(Listed listed, List<LineupPlayer> squad, Set<Integer> used) {
        List<String> words = TeamMentions.tokens(listed.name());
        LineupPlayer best = null;
        int bestScore = 0;
        for (LineupPlayer player : squad) {
            int score = used.contains(player.playerId()) ? 0 : score(listed, words, player);
            if (score > bestScore) {
                best = player;
                bestScore = score;
            }
        }

        if (best != null) {
            used.add(best.playerId());

            return new LineupPlayer(best.name(), listed.number() == null ? best.number() : listed.number(), best.position(), best.playerId(), best.photo());
        }

        String[] names = RefereePages.personName(listed.name()).split(" ");
        String name = names.length < 2 ? names[0] : names[0].charAt(0) + ". " + names[names.length - 1];

        return new LineupPlayer(name, listed.number(), null, null, null);
    }

    private static int score(Listed listed, List<String> words, LineupPlayer player) {
        List<String> name = TeamMentions.tokens(player.name());
        if (name.isEmpty() || !words.contains(name.get(name.size() - 1))) {
            return 0;
        }

        return (listed.number() != null && listed.number().equals(player.number()) ? 2 : 0)
            + (words.stream().anyMatch(word -> word.charAt(0) == name.get(0).charAt(0)) ? 1 : 0);
    }
}
