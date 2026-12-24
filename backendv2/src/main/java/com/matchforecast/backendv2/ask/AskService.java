package com.matchforecast.backendv2.ask;

import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.Clock;
import java.time.Duration;
import java.time.LocalDate;
import java.time.OffsetDateTime;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HexFormat;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Optional;
import java.util.Set;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import com.matchforecast.backendv2.ai.AiCalls;
import com.matchforecast.backendv2.ai.AiCompletion;
import com.matchforecast.backendv2.ai.AiUsageStore;
import com.matchforecast.backendv2.cache.V2Cache;
import com.matchforecast.backendv2.config.AskProperties;
import com.matchforecast.backendv2.fixtures.FixtureCalendarStore;
import com.matchforecast.backendv2.forecasts.DailyMatchLimit;
import com.matchforecast.backendv2.forecasts.FeaturedImportance;
import com.matchforecast.backendv2.forecasts.ForecastLiveDetails;
import com.matchforecast.backendv2.forecasts.ForecastReader;
import com.matchforecast.backendv2.forecasts.ForecastService;
import com.matchforecast.backendv2.forecasts.engine.ForecastException;
import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.forecast.ForecastResult;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.request.AskRequest;
import com.matchforecast.backendv2.models.response.ask.AskResponse;
import com.matchforecast.backendv2.models.response.ask.AskSource;
import com.matchforecast.backendv2.web.Lang;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.dao.DataAccessException;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.stereotype.Service;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * "Bana Sor": soruyu projenin kendi kayıtlarıyla cevaplar; v1'deki AskService ile aynı kurallar.
 * 1. Sorulan maç bulunur (AI'sız): "bu maç" => ekranda açık maç; takım adı => dünün, bugünün ve yarının maçları, orada yoksa geçmiş tahminler; "bugün" gibi genel soru => günün maçları.
 * - Yakın günlerde maçı olmayan takımın ya da "ne zaman / fikstür" sorusunun maçı haftalık fikstür dosyasından gelir (FixtureCalendarStore); bugün ve yarın her zaman güncel listeden okunur.
 * 2. Maçın tahmini önce önbellekten, yoksa veritabanından okunur.
 * 3. Tahmini olmayan maçta yalnızca tarih ve saat verilir. Soru geçmişle ilgiliyse aynı takımların son maçları (tahmin + sonuç) eklenir.
 * 4. Hiç kayıt yoksa AI çağrılmaz, hazır cevap döner. Selam, hâl hatır ve teşekküre de hazır cevap verilir (SmallTalk).
 * Sohbet yeni tahmin üretmez. Erişim kuralları tahmin ekranıyla aynıdır: misafir yalnızca bugünün izinli maçları (kapanınca tahminsiz), günlük maç hakkı önbellekte olmayan açık maçta düşer.
 */
@Service
public class AskService {

    private static final Log LOG = LogFactory.getLog(AskService.class);

    private static final int MAX_MATCHES = 3;
    private static final int MAX_DAY_MATCHES = 15;
    private static final int MAX_FIXTURES = 5;
    private static final int MAX_SIMILAR = 6;
    private static final int MAX_SOURCES = 5;
    private static final int HISTORY_DAYS = 120;
    private static final int CACHE_KEY_LENGTH = 32;
    // En çok bu uzunluktaki sözcük tam eşleşmeli ("son", "when"); daha uzunu sözcük başı olarak aranır.
    private static final int EXACT_WORD_LENGTH = 4;

    // Aksansız, küçük harfli sözcük başları (TeamMentions.tokens).
    private static final List<String> DAY_WORDS = List.of("bugun", "yarin", "gunun", "today", "tonight", "tomorrow");
    private static final List<String> TOMORROW_WORDS = List.of("yarin", "tomorrow");
    private static final List<String> PAST_WORDS = List.of("gecmis", "gecen", "onceki", "son", "daha", "history", "past", "last", "previous", "recent",
        "zuletzt", "letzte");
    // Sıradaki maç soruluyor ("ne zaman", "sonraki maçı"); PROGRAM_WORDS birden fazla maç ister ("fikstürü").
    private static final List<String> NEXT_WORDS = List.of("zaman", "sonraki", "siradaki", "gelecek", "onumuzdeki", "upcoming", "next", "when", "wann", "nachste");
    private static final List<String> PROGRAM_WORDS = List.of("fikstur", "takvim", "programi", "maclari", "fixture", "schedule", "matches", "spielplan", "spiele");

    private final AskStore store;
    private final V2Cache cache;
    private final MatchProvider matches;
    private final FixtureCalendarStore calendar;
    private final ForecastService forecasts;
    private final ForecastReader reader;
    private final ForecastLiveDetails liveDetails;
    private final DailyMatchLimit dailyLimit;
    private final AiCalls ai;
    private final AiUsageStore usage;
    private final AskProperties properties;
    private final JsonMapper json;
    private final Clock clock;

    /**
     * Sorunun eşleştirildiği maç.
     *
     * @param id Maç numarası
     * @param home Ev sahibi
     * @param away Deplasman
     * @param kickoff Başlama anı
     * @param match Güncel maç bilgisi; kayıtlı tahminden gelen bitmiş ya da geçmiş maçta null
     */
    private record Candidate(int id, String home, String away, OffsetDateTime kickoff, MatchSummary match) {

        static Candidate of(MatchSummary match) {
            return new Candidate(match.id(), match.homeTeam(), match.awayTeam(), match.kickoff(), match);
        }

        String name() {
            return home + " – " + away;
        }

        boolean sharesTeam(Candidate other) {
            return home.equals(other.home) || home.equals(other.away) || away.equals(other.home) || away.equals(other.away);
        }
    }

    /**
     * Modele verilecek metin ve dayandığı kayıtlar.
     *
     * @param text Kayıtlar
     * @param sources Dayandığı maçlar
     * @param fixtureId Kullanım kaydına yazılacak maç; tek maç değilse 0
     */
    private record Context(String text, List<AskSource> sources, int fixtureId) {
    }

    /**
     * @param forecast Tahmin; yoksa ya da misafire kapalıysa null
     * @param kind Kaynağın türü
     */
    private record Found(AskForecast forecast, String kind) {
    }

    /**
     * Soruyu soranın erişimi.
     *
     * @param jwt Doğrulanmış token
     * @param guest Misafir mi
     * @param league Misafirin ligi
     */
    private record Viewer(Jwt jwt, boolean guest, GuestLeague league) {
    }

    /**
     * @param store Kayıtlı tahmin sorguları
     * @param cache V2 önbelleği (cevaplar)
     * @param matches Maç sağlayıcı
     * @param calendar Haftalık fikstür dosyası
     * @param forecasts Tahmin servisi (yalnızca kayıtlı tahmin okunur)
     * @param reader Tahminin v1 önbelleğinde olup olmadığı
     * @param liveDetails Tahmine okunurken eklenen güncel bilgiler
     * @param dailyLimit Günlük maç hakkı
     * @param ai AI çağrıları
     * @param usage AI kullanım kaydı (sohbetin günlük sınırı)
     * @param properties Sohbet ayarları
     * @param json JSON eşleyici
     * @param clock Saat
     */
    public AskService(AskStore store, V2Cache cache, MatchProvider matches, FixtureCalendarStore calendar, ForecastService forecasts,
                      ForecastReader reader, ForecastLiveDetails liveDetails, DailyMatchLimit dailyLimit, AiCalls ai, AiUsageStore usage,
                      AskProperties properties, JsonMapper json, Clock clock) {
        this.store = store;
        this.cache = cache;
        this.matches = matches;
        this.calendar = calendar;
        this.forecasts = forecasts;
        this.reader = reader;
        this.liveDetails = liveDetails;
        this.dailyLimit = dailyLimit;
        this.ai = ai;
        this.usage = usage;
        this.properties = properties;
        this.json = json;
        this.clock = clock;
    }

    /**
     * Soruyu cevaplar.
     *
     * @param request Soru ve ekranda açık maç
     * @param jwt Soran kullanıcı (erişim kuralları için)
     * @param guestLeague Misafirin görebileceği lig
     * @return Cevap ve kullanılan kayıtlar
     * @throws ForecastException Sohbet kapalıysa (503), günlük maç hakkı ya da soru sınırı dolduysa (429), AI cevabı okunamadıysa (502)
     */
    public AskResponse ask(AskRequest request, Jwt jwt, GuestLeague guestLeague) {
        if (!properties.enabled()) {
            throw new ForecastException(HttpStatus.SERVICE_UNAVAILABLE, Lang.t("Yapay zeka sohbeti şu an kapalı.",
                "The AI chat is currently turned off.", "Der KI-Chat ist derzeit ausgeschaltet."));
        }

        String reply = SmallTalk.reply(request.question());
        if (reply != null) {
            return new AskResponse(reply, List.of());
        }

        Context context = retrieve(request, new Viewer(jwt, MatchAccess.isGuest(jwt), guestLeague));
        if (context == null) {
            return new AskResponse(Lang.t(
                "Bu soruyla ilgili bir maç kaydı bulamadım. Takım adını yazarak (ör. \"Galatasaray maçı ne olur ?\") ya da bir maçı açıp \"Bu maç ne olur ?\" diye sorabilirsin.",
                "I could not find a match record for this question. Try naming a team (e.g. \"What about the Galatasaray match?\") or open a match and ask \"What will happen in this match?\".",
                "Zu dieser Frage habe ich kein Spiel gefunden. Nenne ein Team (z. B. \"Wie geht das Bayern-Spiel aus?\") oder öffne ein Spiel und frage \"Wie geht dieses Spiel aus?\"."),
                List.of());
        }

        String prompt = AskPrompt.buildUser(request.question(), context.text(), now());
        // Anahtar istemin tamamından: tahmin, kadro ya da skor değişince eski cevap kullanılmaz.
        String key = "ask:" + hash(prompt);
        Optional<String> cached = cache.get(key, String.class).filter(text -> !text.isEmpty());
        if (cached.isPresent()) {
            return new AskResponse(cached.get(), context.sources());
        }

        ensureWithinDailyLimit();
        // Çağrı "Ask" olarak kaydedilir; tahminlerin günlük AI sınırına takılmaz ve onu harcamaz.
        AiCompletion completion = ai.complete(context.fixtureId(), AiUsageStore.PURPOSE_ASK, AskPrompt.SYSTEM, prompt, true,
            properties.thinkingLevel());
        String answer = AskPrompt.parseAnswer(completion.text());
        if (answer == null) {
            throw new ForecastException(HttpStatus.BAD_GATEWAY, Lang.t("Yapay zeka cevap veremedi. Tekrar dener misin ?",
                "The AI could not answer. Please try again.", "Die KI konnte nicht antworten. Bitte versuche es erneut."));
        }

        if (properties.cacheMinutes() > 0) {
            cache.set(key, answer, Duration.ofMinutes(properties.cacheMinutes()));
        }

        return new AskResponse(answer, context.sources());
    }

    /**
     * Sorunun dayanacağı kayıtları bulur.
     *
     * @param request İstek
     * @param viewer Soran
     * @return Kayıtlar; bulunamazsa null
     */
    private Context retrieve(AskRequest request, Viewer viewer) {
        List<String> words = TeamMentions.tokens(request.question());

        // "Bu maç ne olur ?": soruda başka takım adına benzeyen sözcük olsa da açık maç kastedilir.
        if (request.fixtureId() != null && asksThisMatch(words)) {
            Candidate thisMatch = openMatch(request.fixtureId(), viewer);
            if (thisMatch != null) {
                return matchesContext(List.of(thisMatch), words, viewer, selectedTeam(request, thisMatch));
            }
        }

        List<Candidate> current = currentCandidates(viewer);
        List<Candidate> upcoming = viewer.guest() ? List.of() : upcoming();

        // Açık maçta takım seçildiyse soru o takım içindir; soruda maçın dışından bir takım adı geçiyorsa seçim yok sayılır.
        Candidate selected = request.team() != null && request.fixtureId() != null ? openMatch(request.fixtureId(), viewer) : null;
        if (selected != null) {
            Candidate open = selected;
            List<Candidate> others = Stream.concat(current.stream(), upcoming.stream()).filter(candidate -> !candidate.sharesTeam(open)).toList();
            if (topScore(words, others) >= 1) {
                selected = null;
            }
        }

        String team = selected == null ? null : selectedTeam(request, selected);
        List<String> asked = team == null ? words : Stream.concat(words.stream(), TeamMentions.tokens(team).stream()).toList();
        boolean program = has(words, PROGRAM_WORDS);
        boolean past = has(words, PAST_WORDS);
        if (!viewer.guest() && (program || has(words, NEXT_WORDS)) && !past) {
            OffsetDateTime now = now();
            List<Candidate> coming = Stream.concat(current.stream().filter(candidate -> candidate.kickoff().isAfter(now)), upcoming.stream()).toList();
            List<Candidate> next = best(asked, coming, program ? MAX_FIXTURES : 1);
            if (!next.isEmpty()) {
                return matchesContext(next, words, viewer, null);
            }
        }

        if (selected != null) {
            return matchesContext(List.of(selected), words, viewer, team);
        }

        List<Candidate> mentioned = best(words, current, MAX_MATCHES);
        // İki takımı da yazılan ileri tarihli maç, yakın günlerde yalnızca biri oynayan maçtan önce gelir.
        if (!past && topScore(words, upcoming) > topScore(words, current)) {
            mentioned = best(words, upcoming, 1);
        }

        if (!mentioned.isEmpty()) {
            return matchesContext(mentioned, words, viewer, null);
        }

        // Yakın günlerde maçı olmayan takım: geçmiş kayıtları. Misafire geçmiş maç gösterilmez.
        Context history = viewer.guest() ? null : historyContext(words);
        if (history != null) {
            return history;
        }

        if (!has(words, DAY_WORDS) && request.fixtureId() != null) {
            Candidate opened = openMatch(request.fixtureId(), viewer);
            if (opened != null) {
                return matchesContext(List.of(opened), words, viewer, null);
            }
        }

        return dayContext(current, has(words, TOMORROW_WORDS), viewer.guest());
    }

    private static String selectedTeam(AskRequest request, Candidate match) {
        if (AskRequest.HOME.equals(request.team())) {
            return match.home();
        }

        return AskRequest.AWAY.equals(request.team()) ? match.away() : null;
    }

    private static boolean asksThisMatch(List<String> words) {
        for (int i = 0; i + 1 < words.size(); i++) {
            String next = words.get(i + 1);
            if (("bu".equals(words.get(i)) || "this".equals(words.get(i)))
                && (next.startsWith("mac") || "match".equals(next) || "game".equals(next))) {
                return true;
            }
        }

        return false;
    }

    private static boolean has(List<String> words, List<String> starts) {
        return words.stream().anyMatch(word -> starts.stream()
            .anyMatch(start -> start.length() <= EXACT_WORD_LENGTH ? word.equals(start) : word.startsWith(start)));
    }

    /**
     * Soruda en çok geçen maçlar: iki takımı da yazılan maç, tek takımı yazılana göre önce gelir; eşitlikte şu ana yakın olan.
     *
     * @param words Sorunun sözcükleri
     * @param candidates Adaylar
     * @param count En fazla maç
     * @return Maçlar; takım adı geçmiyorsa boş
     */
    private List<Candidate> best(List<String> words, List<Candidate> candidates, int count) {
        double top = topScore(words, candidates);
        if (top < 1) {
            return List.of();
        }

        OffsetDateTime now = now();

        return candidates.stream()
            .filter(candidate -> TeamMentions.score(words, candidate.home(), candidate.away()) == top)
            .sorted(Comparator.comparing(candidate -> Duration.between(now, candidate.kickoff()).abs()))
            .limit(count)
            .toList();
    }

    // Takım adı geçmeyen (1'in altındaki) eşleşme sayılmaz.
    private static double topScore(List<String> words, List<Candidate> candidates) {
        return candidates.stream()
            .mapToDouble(candidate -> TeamMentions.score(words, candidate.home(), candidate.away()))
            .filter(score -> score >= 1)
            .max()
            .orElse(0);
    }

    // Fikstür dosyasındaki yarından sonraki maçlar. Dosyada bugüne ya da yarına kalmış maç alınmaz: güncel listede yoksa ertelenmiştir.
    private List<Candidate> upcoming() {
        LocalDate tomorrow = today().plusDays(1);

        return calendar.read().stream()
            .flatMap(saved -> saved.matches().stream())
            .filter(match -> localDate(match.kickoff()).isAfter(tomorrow))
            .map(Candidate::of)
            .toList();
    }

    /**
     * @param fixtureId Maç numarası
     * @param viewer Soran
     * @return Maç; yoksa ya da soranın görmesine izin yoksa null
     */
    private Candidate openMatch(int fixtureId, Viewer viewer) {
        MatchSummary match = matches.getMatch(fixtureId).orElse(null);
        if (match == null) {
            return null;
        }

        boolean allowed = viewer.guest()
            ? MatchAccess.isGuestAllowedToday(match, viewer.league(), today())
            : MatchAccess.isDateAllowed(viewer.jwt(), localDate(match.kickoff()), today());

        return allowed ? Candidate.of(match) : null;
    }

    /**
     * Dünün, bugünün ve yarının maçları (misafirde yalnızca bugünün izinli ligi).
     * Maç listesi bitmiş maçları içermez; onlar kayıtlı tahminlerden eklenir. Liste alınamazsa kayıtlı tahminlerle devam edilir.
     *
     * @param viewer Soran
     * @return Maçlar
     */
    private List<Candidate> currentCandidates(Viewer viewer) {
        LocalDate today = today();
        List<MatchSummary> listed = new ArrayList<>();
        try {
            if (viewer.guest()) {
                listed.addAll(MatchAccess.filterForGuest(matches.getMatches(today), viewer.league()));
            } else {
                List<MatchSummary> todays = matches.getMatchesWithCarryOver(today);
                List<MatchSummary> tomorrows = matches.getMatches(today.plusDays(1));
                listed.addAll(todays);
                listed.addAll(tomorrows);
            }
        } catch (RuntimeException ex) {
            LOG.warn("Match list for the AI chat could not be loaded; continuing with saved forecasts.", ex);
        }

        List<Candidate> list = distinct(listed.stream().map(Candidate::of));
        LocalDate from = viewer.guest() ? today : today.minusDays(MatchAccess.DAYS_BACK);
        LocalDate to = today.plusDays(viewer.guest() ? 1 : MatchAccess.DAYS_AHEAD + 1);
        List<Candidate> saved = candidates(store.savedMatches(startOf(from), startOf(to), viewer.guest() ? viewer.league() : null));

        return distinct(Stream.concat(list.stream(), saved.stream()));
    }

    // Aynı maçtan ilki kalır (güncel liste kayıttan önce gelir).
    private static List<Candidate> distinct(Stream<Candidate> candidates) {
        return List.copyOf(candidates
            .collect(Collectors.toMap(Candidate::id, candidate -> candidate, (first, second) -> first, LinkedHashMap::new))
            .values());
    }

    private static List<Candidate> candidates(List<AskStore.SavedMatch> saved) {
        return saved.stream().map(match -> new Candidate(match.fixtureId(), match.homeTeam(), match.awayTeam(), match.kickoff(), null)).toList();
    }

    private Context matchesContext(List<Candidate> candidates, List<String> words, Viewer viewer, String team) {
        StringBuilder text = new StringBuilder();
        if (team != null) {
            text.append("SORULAN TAKIM: ").append(team).append('\n');
        }

        List<AskSource> sources = new ArrayList<>();
        for (Candidate candidate : candidates) {
            Found found = forecast(candidate, viewer);
            sources.add(new AskSource(found.kind(), candidate.id(), candidate.name()));
            if (found.forecast() != null) {
                text.append(AskPrompt.describe(found.forecast(), now()));
            } else if (candidate.match() != null) {
                text.append(AskPrompt.describeWithoutForecast(candidate.match(), now()));
            } else {
                text.append("MAÇ: ").append(candidate.name()).append(". Tahmini yok.");
            }

            text.append('\n');
            if (viewer.guest() || !has(words, PAST_WORDS)) {
                continue;
            }

            List<String> teams = team == null ? List.of(candidate.home(), candidate.away()) : List.of(team);
            text.append(pastOfTeams(teams, candidate.id(), candidate.kickoff(), sources));
        }

        return new Context(text.toString(), limited(sources), candidates.get(0).id());
    }

    /**
     * Maçın tahmini: önce önbellek, yoksa veritabanı.
     * Önbellekte olmayan açık maç günlük haktan düşer (tahmin ekranıyla aynı kural); hak yoksa 429.
     * V1'in önbelleğindeki tahmin veritabanındakiyle aynı olduğu için içerik oradan okunur, önbellekte yalnızca varlığına bakılır.
     *
     * @param candidate Maç
     * @param viewer Soran
     * @return Tahmin ve kaynağı
     */
    private Found forecast(Candidate candidate, Viewer viewer) {
        boolean closed = candidate.match() == null || ForecastService.closedReason(candidate.match(), now()) != null;
        if (closed && viewer.guest()) {
            return new Found(null, AskSource.FIXTURE);
        }

        boolean cached = isCached(candidate.id());
        ForecastResult stored = forecasts.stored(candidate.id()).orElse(null);
        AskForecast forecast = read(stored, candidate.id());
        if (forecast == null) {
            return new Found(null, AskSource.FIXTURE);
        }

        if (!cached && !closed && !dailyLimit.isExempt(viewer.jwt())) {
            if (!dailyLimit.canOpen(viewer.jwt(), candidate.id())) {
                String used = "(" + dailyLimit.limit() + "/" + dailyLimit.limit() + ")";

                throw new ForecastException(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                    "Günlük analiz hakkın doldu " + used + ". Bugün açtığın maçları sormaya devam edebilirsin.",
                    "You have used all your daily analyses " + used + ". You can still ask about the matches you opened today.",
                    "Du hast alle Analysen für heute aufgebraucht " + used + ". Zu den heute geöffneten Spielen kannst du weiter fragen."));
            }

            dailyLimit.record(viewer.jwt(), candidate.id());
        }

        try {
            // Resmi 11, güncel skor ve kadroyla uzlaştırılmış eksikler; alınamazsa kayıttaki hali kullanılır.
            AskForecast current = read(liveDetails.apply(stored), candidate.id());
            forecast = current == null ? forecast : current;
        } catch (RuntimeException ex) {
            LOG.warn("Live details of fixture " + candidate.id() + " could not be added for the AI chat.", ex);
        }

        return new Found(forecast, cached ? AskSource.CACHE : AskSource.DATABASE);
    }

    private boolean isCached(int fixtureId) {
        return reader.cachedIds(List.of(fixtureId)).contains(fixtureId);
    }

    /**
     * @param forecast Tahmin; null olabilir
     * @param fixtureId Maç numarası (log için)
     * @return Sohbette kullanılan kısmı; yoksa ya da okunamıyorsa null
     */
    private AskForecast read(ForecastResult forecast, int fixtureId) {
        if (forecast == null) {
            return null;
        }

        try {
            return json.convertValue(forecast, AskForecast.class);
        } catch (JacksonException ex) {
            LOG.warn("Saved forecast of fixture " + fixtureId + " could not be read for the AI chat: " + ex.getMessage());

            return null;
        }
    }

    private Context historyContext(List<String> words) {
        List<Candidate> best = best(words, candidates(store.savedMatches(startOf(today().minusDays(HISTORY_DAYS)), null, null)), MAX_MATCHES);
        if (best.isEmpty()) {
            return null;
        }

        // Yalnızca soruda geçen takımlar: rakibin diğer maçları cevaba karışmasın.
        List<String> teams = best.stream()
            .flatMap(candidate -> Stream.of(candidate.home(), candidate.away()))
            .filter(team -> TeamMentions.score(words, team, "") >= 1)
            .distinct()
            .toList();
        List<AskSource> sources = new ArrayList<>();
        String past = pastOfTeams(teams, 0, now(), sources);
        if (sources.isEmpty()) {
            return null;
        }

        String weeks = calendar.read().isEmpty() ? "" : " ya da önümüzdeki haftaların fikstüründe";

        return new Context("Bu takımların bugün ve yarın" + weeks + " maçı görünmüyor.\n" + past, limited(sources), 0);
    }

    /**
     * Takımların verilen andan önceki son maçları: tahmin ve kesin sonuç, en yeni önce.
     *
     * @param teams Takımlar
     * @param exceptFixtureId Alınmayacak maç
     * @param before Bu andan önce
     * @param sources Bulunan maçların ekleneceği kaynak listesi
     * @return Kayıt metni; maç yoksa boş
     */
    private String pastOfTeams(List<String> teams, int exceptFixtureId, OffsetDateTime before, List<AskSource> sources) {
        List<AskStore.PastMatch> past = store.pastMatches(teams, exceptFixtureId, before, MAX_SIMILAR);
        if (past.isEmpty()) {
            return "";
        }

        StringBuilder text = new StringBuilder("TAKIMLARIN GEÇMİŞ MAÇLARI:\n");
        for (AskStore.PastMatch match : past) {
            AskForecast forecast = match.forecast();
            text.append(AskPrompt.describePast(forecast, match.homeGoals(), match.awayGoals(), now()));
            sources.add(new AskSource(AskSource.SIMILAR, match.fixtureId(), forecast.match().homeTeam() + " – " + forecast.match().awayTeam()));
        }

        return text.toString();
    }

    /**
     * Günün maçları (önem sırasıyla, en çok MAX_DAY_MATCHES): tahmini hazır olanların kısa özeti. Ana sayfadaki öne çıkan maçlar gibi günlük haktan düşmez.
     *
     * @param candidates Yakın günlerin maçları
     * @param tomorrow Yarın mı soruluyor
     * @param guest Misafir mi (kapanmış maç gösterilmez)
     * @return Kayıtlar; tahmini hazır maç yoksa null
     */
    private Context dayContext(List<Candidate> candidates, boolean tomorrow, boolean guest) {
        LocalDate day = today().plusDays(tomorrow ? 1 : 0);
        OffsetDateTime now = now();
        List<Candidate> listed = candidates.stream()
            .filter(candidate -> candidate.match() != null && localDate(candidate.kickoff()).equals(day))
            .filter(candidate -> !guest || ForecastService.closedReason(candidate.match(), now) == null)
            .sorted(Comparator.comparingInt((Candidate candidate) -> FeaturedImportance.score(candidate.match().country(), candidate.match().league(), null))
                .reversed()
                .thenComparing(Candidate::kickoff))
            .toList();
        Set<Integer> analyzed = store.analyzedIds(listed.stream().map(Candidate::id).toList());

        StringBuilder text = new StringBuilder();
        List<AskSource> sources = new ArrayList<>();
        for (Candidate candidate : listed.stream().filter(item -> analyzed.contains(item.id())).limit(MAX_DAY_MATCHES).toList()) {
            AskForecast forecast = read(forecasts.stored(candidate.id()).orElse(null), candidate.id());
            if (forecast == null) {
                continue;
            }

            text.append(AskPrompt.describeShort(forecast, now));
            sources.add(new AskSource(isCached(candidate.id()) ? AskSource.CACHE : AskSource.DATABASE, candidate.id(), candidate.name()));
        }

        if (sources.isEmpty()) {
            return null;
        }

        return new Context((tomorrow ? "YARININ" : "BUGÜNÜN") + " ANALİZİ HAZIR MAÇLARI (1 ev sahibi, X beraberlik, 2 deplasman):\n" + text,
            limited(sources), 0);
    }

    // Sohbetin günlük AI çağrı sınırı; sayı okunamazsa sınır yok sayılır (fail-open).
    private void ensureWithinDailyLimit() {
        int limit = properties.dailyCallLimit();
        if (limit <= 0) {
            return;
        }

        int calls;
        try {
            calls = usage.askCallsToday();
        } catch (DataAccessException ex) {
            LOG.warn("Today's AI chat call count could not be read; continuing without the limit: " + ex.getMessage());

            return;
        }

        if (calls >= limit) {
            throw new ForecastException(HttpStatus.TOO_MANY_REQUESTS, Lang.t(
                "Yapay zeka sohbetinin bugünkü soru sınırı doldu. Yarın tekrar deneyebilirsin.",
                "The AI chat has reached today's question limit. Please try again tomorrow.",
                "Der KI-Chat hat das heutige Fragenlimit erreicht. Bitte versuche es morgen erneut."));
        }
    }

    private static List<AskSource> limited(List<AskSource> sources) {
        return sources.stream().limit(MAX_SOURCES).toList();
    }

    private static String hash(String text) {
        try {
            byte[] digest = MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8));

            return HexFormat.of().formatHex(digest).substring(0, CACHE_KEY_LENGTH);
        } catch (NoSuchAlgorithmException ex) {
            throw new IllegalStateException(ex);
        }
    }

    private OffsetDateTime now() {
        return OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL));
    }

    private LocalDate today() {
        return now().toLocalDate();
    }

    private static LocalDate localDate(OffsetDateTime time) {
        return time.atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
    }

    private static OffsetDateTime startOf(LocalDate day) {
        return day.atStartOfDay(MatchProvider.ISTANBUL).toOffsetDateTime();
    }
}
