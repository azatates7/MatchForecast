package com.matchforecast.backendv2.matches;

import java.io.IOException;
import java.io.InputStream;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

import com.fasterxml.jackson.annotation.JsonIgnoreProperties;
import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.forecasts.SquadValues;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;
import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;
import com.matchforecast.backendv2.matches.MatchDataParsers.NamedRef;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.stereotype.Component;
import tools.jackson.databind.json.JsonMapper;

/**
 * Maçın iki teknik direktörü; v1'deki ForecastService.GetCoachesAsync, CoachLineups ve ManualNames.CoachName ile aynı kurallar.
 * Sıra: maçın resmi 11'indeki ad (maça özel) => takımın son maçının resmi 11'indeki ad (teknik direktör kaydı sonradan bir değişiklik göstermiyorsa) => elle düzeltilen tam ad (manual-names.json) => API-Football'un teknik direktör kaydı (kısaltmayı açmak için).
 * Hiçbir adım hata fırlatmaz: alınamayan kaynak atlanır.
 */
@Component
public class Coaches {

    private static final Log LOG = LogFactory.getLog(Coaches.class);
    private static final String RESOURCE = "/manual-names.json";

    /**
     * V1'deki MatchCoaches.
     *
     * @param home Ev sahibinin teknik direktörü
     * @param away Deplasmanın teknik direktörü
     */
    public record MatchCoaches(String home, String away) {
    }

    /**
     * Takımın teknik direktör kaydı; v1'deki TeamCoachRecord.
     *
     * @param current Şu anki hoca
     * @param currentSince Göreve başlama günü
     * @param former Takımdan ayrılmış hocalar
     */
    public record CoachRecord(String current, LocalDate currentSince, List<String> former) {
    }

    // ---------- API-Football coachs?team= ----------

    /**
     * @param errors Hata alanı
     * @param response Hocalar
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record CoachsResponse(Object errors, List<CoachEntry> response) implements ApiFootballModels.ApiFootballResponse {
    }

    /**
     * @param name Ad ("O. Buruk")
     * @param firstname İlk ad
     * @param team Şu anki takımı
     * @param career Kariyer
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record CoachEntry(String name, String firstname, NamedRef team, List<CareerStint> career) {
    }

    /**
     * @param team Takım
     * @param start Başlangıç (yyyy-MM-dd)
     * @param end Bitiş; sürüyorsa null
     */
    @JsonIgnoreProperties(ignoreUnknown = true)
    public record CareerStint(NamedRef team, String start, String end) {
    }

    // ---------- manual-names.json ----------

    /**
     * @param team Takım
     * @param shortName Kısaltma ("B. Yılmaz")
     * @param name Tam ad
     */
    record ManualCoach(String team, String shortName, String name) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    private record FileRoot(List<FileCoach> coaches) {
    }

    @JsonIgnoreProperties(ignoreUnknown = true)
    private record FileCoach(String team, @JsonProperty("short") String shortName, String name) {
    }

    private final MatchDataProvider data;
    private final List<ManualCoach> manual;

    /**
     * @param data Maç verileri (kadrolar, son maçlar, teknik direktör kaydı)
     * @param json JSON eşleyici (manual-names.json)
     */
    public Coaches(MatchDataProvider data, JsonMapper json) {
        this.data = data;
        this.manual = loadManual(json);
    }

    /**
     * @param match Maç
     * @param lineups Maçın resmi 11'leri; açıklanmadıysa boş ya da null
     * @return Hocalar; ikisi de bulunamazsa null
     */
    public MatchCoaches resolve(MatchSummary match, List<TeamLineup> lineups) {
        MatchCoaches fromLineups = fromLineups(match, lineups);
        String home = resolve(fromLineups.home(), match.homeTeamId(), match.homeTeam(), match);
        String away = resolve(fromLineups.away(), match.awayTeamId(), match.awayTeam(), match);

        return home == null && away == null ? null : new MatchCoaches(home, away);
    }

    private String resolve(String lineupCoach, Integer teamId, String team, MatchSummary match) {
        String coach = lineupCoach != null ? lineupCoach : lastMatchCoach(teamId, team, match);
        String manualName = manualName(team, coach);
        if (manualName != null) {
            return manualName;
        }

        return coach != null && !isAbbreviated(coach) ? coach : prefer(coach, registered(teamId));
    }

    private String registered(Integer teamId) {
        if (teamId == null) {
            return null;
        }

        try {
            CoachRecord record = data.coachRecord(teamId);

            return record == null ? null : record.current();
        } catch (RuntimeException ex) {
            LOG.warn("Coach of team " + teamId + " could not be loaded: " + ex.getMessage());

            return null;
        }
    }

    /**
     * Takımın bu maçtan önceki son maçının resmi 11'indeki hoca; teknik direktör kaydı o maçtan sonra bir değişiklik gösteriyorsa kullanılmaz.
     */
    private String lastMatchCoach(Integer teamId, String team, MatchSummary match) {
        if (teamId == null) {
            return null;
        }

        try {
            TeamRecentMatch last = data.recentMatches(teamId).stream()
                .filter(recent -> recent.fixtureId() > 0 && recent.fixtureId() != match.id() && recent.kickoff().isBefore(match.kickoff()))
                .findFirst()
                .orElse(null);
            if (last == null) {
                return null;
            }

            String coach = forTeam(data.lineups(last.fixtureId()), team);

            return coach == null ? null : unlessReplaced(coach, teamId, last.kickoff());
        } catch (RuntimeException ex) {
            LOG.warn("Coach of team " + teamId + " from its last match could not be loaded: " + ex.getMessage());

            return null;
        }
    }

    /**
     * V1'deki UnlessReplacedAsync:
     * - Kayıttaki şu anki hoca başka biri ve görevi son maç günü ya da sonrasında başlamışsa => kayıttaki hoca.
     * - Son maçın hocası kayıtta ayrılmış görünüyorsa => kayıttaki şu anki hoca (yoksa null).
     * Kayıt alınamazsa son maçın hocası kalır.
     */
    private String unlessReplaced(String lastCoach, int teamId, OffsetDateTime lastKickoff) {
        CoachRecord record;
        try {
            record = data.coachRecord(teamId);
        } catch (RuntimeException ex) {
            LOG.warn("Coach record of team " + teamId + " could not be loaded; keeping the coach of its last match: " + ex.getMessage());

            return lastCoach;
        }

        if (record == null) {
            return lastCoach;
        }

        String current = record.current();
        boolean replaced = current != null && !samePerson(current, lastCoach);
        LocalDate lastDay = lastKickoff.atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        if (replaced && record.currentSince() != null && !record.currentSince().isBefore(lastDay)) {
            return current;
        }

        if (record.former().stream().anyMatch(former -> samePerson(former, lastCoach)) && (current == null || replaced)) {
            return current;
        }

        return lastCoach;
    }

    // ---------- Kurallar (v1'deki CoachLineups) ----------

    /**
     * Maçın resmi 11'indeki hocalar; takım adıyla, ad tutmazsa (iki kadro varsa) sırayla eşlenir.
     *
     * @param match Maç
     * @param lineups Kadrolar
     * @return Hocalar (bulunamayan null)
     */
    static MatchCoaches fromLineups(MatchSummary match, List<TeamLineup> lineups) {
        if (lineups == null || lineups.isEmpty()) {
            return new MatchCoaches(null, null);
        }

        TeamLineup home = find(lineups, match.homeTeam());
        TeamLineup away = find(lineups, match.awayTeam());
        if (home == null && lineups.size() == 2) {
            home = lineups.get(0);
        }

        if (away == null && lineups.size() == 2) {
            away = lineups.get(1);
        }

        return new MatchCoaches(clean(home == null ? null : home.coach()), clean(away == null ? null : away.coach()));
    }

    /**
     * Başka bir maçın kadrosunda bu takımın hocası; yalnızca ad eşleşirse (sıraya güvenilmez).
     */
    static String forTeam(List<TeamLineup> lineups, String team) {
        if (lineups == null || lineups.isEmpty()) {
            return null;
        }

        TeamLineup lineup = find(lineups, team);

        return clean(lineup == null ? null : lineup.coach());
    }

    /**
     * Kısaltılmış addaki ("A. Schreuder") kayıttaki tam ad yalnızca aynı soyadla bitiyorsa kullanılır; ad yoksa kayıttaki ad.
     */
    static String prefer(String lineupCoach, String registered) {
        if (lineupCoach == null) {
            return registered;
        }

        String surname = lineupCoach.substring(lineupCoach.lastIndexOf(' ') + 1);

        return registered != null && registered.toLowerCase(Locale.ROOT).endsWith(" " + surname.toLowerCase(Locale.ROOT)) ? registered : lineupCoach;
    }

    /**
     * @return Soyadlar (son kelime) aynıysa true
     */
    static boolean samePerson(String a, String b) {
        return surname(a).equalsIgnoreCase(surname(b));
    }

    /**
     * @param name Ad
     * @return "X. Soyad" biçiminde mi
     */
    static boolean isAbbreviated(String name) {
        return name != null && name.length() > 3 && Character.isLetter(name.charAt(0)) && name.charAt(1) == '.' && name.charAt(2) == ' ';
    }

    /**
     * Teknik direktör kaydı; v1'deki ParseCoachRecord.
     * Şu anki: kariyerinde bu takım için bitişi boş olan; birden fazlaysa başlangıcı en yeni olan. Kariyer yoksa üst düzey takım bu takımsa o.
     * Ayrılanlar: bu takımdaki bir görevi bitmiş ve şu an yeniden başında olmayanlar.
     *
     * @param response Cevap
     * @param teamId Takım
     * @return Kayıt
     */
    public static CoachRecord parseRecord(CoachsResponse response, int teamId) {
        if (response == null || response.response() == null) {
            return new CoachRecord(null, null, List.of());
        }

        String bestName = null;
        String bestStart = "";
        List<String> former = new ArrayList<>();
        for (CoachEntry coach : response.response()) {
            String name = coach == null ? null : PlayerRatings.fullName(coach.name(), coach.firstname());
            if (name == null || name.isEmpty()) {
                continue;
            }

            String start = null;
            boolean ended = false;
            if (coach.career() != null && !coach.career().isEmpty()) {
                for (CareerStint stint : coach.career()) {
                    if (stint == null || stint.team() == null || stint.team().id() == null || stint.team().id() != teamId) {
                        continue;
                    }

                    if (stint.end() == null) {
                        if (start == null) {
                            start = stint.start() == null ? "" : stint.start();
                        }
                    } else {
                        ended = true;
                    }
                }
            } else if (coach.team() != null && coach.team().id() != null && coach.team().id() == teamId) {
                start = "";
            }

            if (start == null && ended) {
                former.add(name);
            }

            if (start != null && (bestName == null || start.compareTo(bestStart) > 0)) {
                bestName = name;
                bestStart = start;
            }
        }

        LocalDate since = null;
        if (bestName != null && !bestStart.isEmpty()) {
            try {
                since = LocalDate.parse(bestStart.length() > 10 ? bestStart.substring(0, 10) : bestStart);
            } catch (DateTimeParseException ex) {
                since = null;
            }
        }

        return new CoachRecord(bestName, since, List.copyOf(former));
    }

    /**
     * Elle girilmiş tam ad: takım ve kısaltma birlikte eşleşirse.
     */
    String manualName(String team, String coach) {
        if (coach == null || coach.isBlank()) {
            return null;
        }

        String key = SquadValues.normalize(team);

        return manual.stream()
            .filter(entry -> SquadValues.normalize(entry.team()).equals(key) && entry.shortName().trim().equalsIgnoreCase(coach.trim()))
            .map(ManualCoach::name)
            .findFirst()
            .orElse(null);
    }

    private static List<ManualCoach> loadManual(JsonMapper json) {
        try (InputStream stream = Coaches.class.getResourceAsStream(RESOURCE)) {
            if (stream == null) {
                throw new IllegalStateException("Resource " + RESOURCE + " not found.");
            }

            FileRoot root = json.readValue(stream, FileRoot.class);

            return root.coaches() == null ? List.of() : root.coaches().stream()
                .filter(coach -> coach.team() != null && coach.shortName() != null && coach.name() != null)
                .map(coach -> new ManualCoach(coach.team(), coach.shortName(), coach.name()))
                .toList();
        } catch (IOException ex) {
            throw new IllegalStateException("manual-names.json could not be read.", ex);
        }
    }

    private static TeamLineup find(List<TeamLineup> lineups, String team) {
        return lineups.stream().filter(lineup -> lineup.team() != null && lineup.team().equalsIgnoreCase(team)).findFirst().orElse(null);
    }

    private static String clean(String name) {
        return name == null || name.isBlank() ? null : name.trim();
    }

    private static String surname(String name) {
        String trimmed = name.trim();

        return trimmed.substring(trimmed.lastIndexOf(' ') + 1);
    }
}