package com.matchforecast.backendv2.forecasts.absences;

import java.text.Normalizer;
import java.time.Duration;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Comparator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.regex.MatchResult;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.cache.V1Keys;
import com.matchforecast.backendv2.forecasts.absences.PublishedScores.Article;
import com.matchforecast.backendv2.models.common.LocalizedText;
import com.matchforecast.backendv2.models.common.forecast.AbsenceSource;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.match.LineupPlayer;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.stereotype.Component;
import org.springframework.web.util.HtmlUtils;
import tools.jackson.databind.json.JsonMapper;

/**
 * Türk basınının maç önü haberlerindeki eksikler; Google araması ve AI çağrısı yoktur. Araştırmanın kaçırdığı, haftalar önce açıklanmış ama süren sakatlıkları yakalar. V1'deki AbsenceNews ile aynı kurallar.
 * - Sitelerin haber listeleri (ScoreNews__Pages) en sık LINKS_TTL'de bir okunur; başlığında ya da adresinde iki takım da geçen en çok MAX_ARTICLES haber açılır. Kayıtlar v1 ile ortaktır.
 * - Yalnızca iki yazım okunur: "... forma giyemeyecek / uzak kalacak" gibi kesin cümle ve "Sakatlar: ..." listesi. "Dönüyor", "bekleniyor", "yetişebilir" gibi sözler ya da başka bir maç geçen cümle atlanır.
 * - Ad, iki takımın kadrosunda tek bir oyuncuya uymalıdır: soyadı aynı, önünde ad yazıyorsa baş harfi de aynı. Uymayan ad eklenmez.
 * - Fail-open: haber okunamazsa eksikler diğer kaynaklardan gelir.
 */
@Component
public class AbsenceNews {

    private static final Log LOG = LogFactory.getLog(AbsenceNews.class);
    private static final int MAX_ARTICLES = 6;
    private static final int MAX_LINKS = 800;
    private static final int MAX_LINES = 40;
    private static final int MAX_LINE = 600;
    private static final int MAX_SOURCES = 2;
    private static final int MAX_LIST_LENGTH = 300;
    // Önünde ad yazmayan soyadı en az bu uzunluktaysa eşleşir ("Ay", "Can" gibi sözcükler karışmasın).
    private static final int MIN_BARE_NAME = 4;
    private static final int MIN_SURNAME = 3;
    private static final int MAX_FIRST_NAMES = 3;
    private static final int MAX_WAIT_SECONDS = 15;
    private static final Duration LINKS_TTL = Duration.ofMinutes(30);
    private static final Duration ARTICLES_TTL = Duration.ofHours(1);
    private static final Set<String> NAME_GAPS = Set.of(" ", "-", ".", ". ");

    private static final Pattern HIDDEN = Pattern.compile("<(script|style|noscript)\\b.*?</\\1\\s*>|<!--.*?-->", Pattern.CASE_INSENSITIVE | Pattern.DOTALL);
    private static final Pattern BLOCK = Pattern.compile("[\\r\\n]*<(?:br|/?(?:p|div|li|ul|ol|h\\d|td|tr|table|section|article|title))\\b[^>]*>", Pattern.CASE_INSENSITIVE);
    private static final Pattern TAG = Pattern.compile("<[^>]*>");
    private static final Pattern SPACE = Pattern.compile("[\\s\\u00A0]+");
    // "L. Trossard" ve "18. hafta" cümle sonu değildir.
    private static final Pattern SENTENCE = Pattern.compile("(?<=[^\\s.\\d][^\\s.\\d][.!?…])\\s+");
    private static final Pattern WORD = Pattern.compile("\\p{L}+");
    // Büyük harf arandığı için özgün metinde; "Trossard maçta" başka maç değildir.
    private static final Pattern OTHER_MATCH = Pattern.compile(
        "(?<name>(?:\\p{Lu}[\\p{L}'’]+\\s+){1,3})(?:ile\\s+(?:oyna|yap)|maçı|karşısında|karşılaşması|mücadelesi|önünde|deplasmanı)");
    // Buradan sonrakiler fold edilmiş metinde aranır.
    private static final Pattern PREVIEW = Pattern.compile("\\b(?:mac|muhtemel|sakat|eksik|cezali|kadro|konuk|agirl|karsil|kanal|hazir|deplasman|kupa)");
    private static final Pattern SQUAD_NEWS = Pattern.compile("\\b(?:muhtemel|sakat|eksik|cezali|kadro)");
    private static final Pattern OTHER_TEAM = Pattern.compile("\\bu ?1\\d\\b|\\b(?:kadin|basket|voleybol|hentbol|akademi)");
    // Kesin ve bu maça ait yüklem; ardından isim gelen sıfat-fiil ("forma giyemeyecek Trossard'ın yerine") sayılmaz.
    private static final Pattern OUT = Pattern.compile("\\b(?:uzak kal(?:acak|iyor)|forma giy(?:eme|me)(?:yecek)|forma giyemiyor"
        + "|(?:gorev|yer(?:ini|lerini)?) (?:al|yap)a?m(?:ayacak|iyor)|oyna(?:ya)?mayacak|oynayamiyor|yararlanam(?:ayacak|iyor)|sahada ola?mayacak"
        + "|kadroda (?:yok|bulunmuyor|olmayacak))(?:lar|ler)?(?=\\s*(?:$|[.,;:!?)\"”…]))");
    private static final Pattern LIST = Pattern.compile("\\b(?:(?:sakat|cezali|eksik|supheli)(?:lar|ler)?(?: ve | veya | ya da |, ?|/| - ))?"
        + "(?:sakat|cezali|eksik|supheli)(?:lar|ler)?(?: (?:oyuncular|futbolcular|isimler))?\\s*:");
    private static final Pattern LABEL = Pattern.compile("[a-z0-9']+(?: [a-z0-9']+)?\\s*:");
    private static final Pattern CONTRAST = Pattern.compile("\\b\\w+(?:rken|iken)\\b|\\b(?:ancak|ama|fakat|ise)\\b|;");
    private static final Pattern VETO = Pattern.compile("atlat|iyiles|\\bdon(?:en|du|uyor|mesi|ecek|us)|yebil|abil|netles|belirsiz|beklen|ihtimal|haric|disinda|degil"
        + "|\\bgecen (?:hafta|mac|sezon)|gectigimiz|onceki|yerine\\b|yoklug|iddia|olursa|gorurse|sinirinda");
    private static final Pattern DOUBT = Pattern.compile("supheli|belirsiz|soru isareti|son karar");
    private static final Pattern KIND = Pattern.compile("\\b(?:sakat|ameliyat|kirik|kirig|cezali|cezasi|kirmizi kart|sari kart|hasta(?!ne)|rahatsiz|iltihap|iltihab|saglik|grip"
        + "|enfeksiyon|izinli|dinlendir|kadro disi|lisans|statu)");
    private static final Pattern INJURED = Pattern.compile("\\b(?:sakat|ameliyat|kirik|kirig)");
    private static final Pattern SUSPENDED = Pattern.compile("\\b(?:cezali|cezasi|kirmizi kart|sari kart)");
    private static final Pattern ILL = Pattern.compile("\\b(?:hasta(?!ne)|rahatsiz|iltihap|iltihab|saglik|grip|enfeksiyon)");
    private static final Pattern TITLE = Pattern.compile("\\w{4,}l[iu]|kaptan|kaleci|ayrica|sakat|yildiz|golcu|stoper|forvet|futbolcu");
    private static final Pattern SUFFIX = Pattern.compile("^ ?'(?:(?<from>[dt][ae]n)\\b|[a-z]+(?<also> yani sira)?)");

    private final PublishedScoreChecker pages;
    private final StringRedisTemplate redis;
    private final JsonMapper json;
    private final String keyPrefix;
    private final List<String> addresses;

    /**
     * @param pages Yalnızca açık internete bağlanan sayfa okuyucu
     * @param redis Spring'in string Redis istemcisi
     * @param json JSON eşleyici
     * @param redisInstanceName V1'in Redis öneki
     * @param addresses Haber listelerinin adresleri, virgülle ayrılır; boşsa okunmaz
     */
    public AbsenceNews(PublishedScoreChecker pages, StringRedisTemplate redis, JsonMapper json,
                       @Value("${Redis__InstanceName:MatchForecast:}") String redisInstanceName,
                       @Value("${ScoreNews__Pages:" + ScoreNews.DEFAULT_PAGES + "}") String addresses) {
        this.pages = pages;
        this.redis = redis;
        this.json = json;
        this.keyPrefix = redisInstanceName;
        this.addresses = Arrays.stream(addresses.split(",")).map(String::strip).filter(a -> !a.isEmpty() && !a.contains("yapay-zeka")).toList();
    }

    /**
     * Maç önü haberlerinde yazan eksikler.
     *
     * @param players Kadrodaki oyuncuyla eşleşen eksikler
     * @param sources Eksiklerin yazdığı haberler
     */
    record Report(List<TeamAbsence> players, List<AbsenceSource> sources) {

        static final Report EMPTY = new Report(List.of(), List.of());
    }

    /**
     * Haber listesindeki bir maç haberi; kaydı v1 ile ortaktır.
     *
     * @param url Adresi
     * @param words Adresinin ve başlığının aksansız sözcükleri
     */
    record NewsLink(@JsonProperty("Url") String url, @JsonProperty("Words") String words) {
    }

    // Metinde geçen kadro oyuncusu ve soyadının yeri.
    private record FoundName(String team, LineupPlayer player, int start, int end) {
    }

    private record Kind(String status, LocalizedText reason) {
    }

    /**
     * Maçın haberlerinde yazan eksikler.
     *
     * @param match Maç
     * @param squads Takım adı => kadro
     * @return Eksikler ve kaynakları; hata fırlatmaz
     */
    Report find(MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        if (squads.isEmpty()) {
            return Report.EMPTY;
        }

        try {
            String stored = redis.opsForValue().get(keyPrefix + V1Keys.ABSENCE_NEWS + match.id());
            List<Article> articles = stored != null ? List.of(json.readValue(stored, Article[].class))
                : pages.inBackground(() -> read(match)).get(MAX_WAIT_SECONDS, TimeUnit.SECONDS);

            return report(articles, match, squads);
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();
        } catch (ExecutionException | TimeoutException | RuntimeException ex) {
            LOG.warn("Absence news for fixture " + match.id() + " could not be read; using the other sources: " + ex);
        }

        return Report.EMPTY;
    }

    private List<Article> read(MatchSummary match) {
        if (addresses.isEmpty()) {
            return List.of();
        }

        List<NewsLink> links = links();
        List<String> opened = links.stream().filter(l -> isAbout(l.words(), match))
            .sorted(Comparator.comparing((NewsLink l) -> SQUAD_NEWS.matcher(l.words()).find()).reversed()).map(NewsLink::url).limit(MAX_ARTICLES).toList();
        List<Article> articles = new ArrayList<>();
        for (PublishedScoreChecker.Page page : pages.read(opened)) {
            Article article = PublishedScores.article(page.html(), page.address(), page.asked());
            String text = text(page.html());
            if (article != null && !text.isEmpty() && isAbout(article.headline(), match) && PublishedScores.isArticleOf(article, match)) {
                articles.add(new Article(article.link(), article.url(), article.site(), article.published(), article.headline(), text));
            }
        }

        // Haber listeleri okunamadıysa boş sonuç saklanmaz.
        if (!links.isEmpty()) {
            redis.opsForValue().set(keyPrefix + V1Keys.ABSENCE_NEWS + match.id(), json.writeValueAsString(articles), articles.isEmpty() ? LINKS_TTL : ARTICLES_TTL);
        }

        LOG.info("Absence news for fixture " + match.id() + ": " + opened.size() + " articles opened, " + articles.size() + " with absences.");

        return articles;
    }

    private List<NewsLink> links() {
        String stored = redis.opsForValue().get(keyPrefix + V1Keys.MATCH_NEWS);
        if (stored != null) {
            return List.of(json.readValue(stored, NewsLink[].class));
        }

        Map<String, NewsLink> links = new LinkedHashMap<>();
        for (PublishedScoreChecker.Page list : pages.read(addresses)) {
            ScoreNews.entries(list.html(), list.address()).stream().filter(l -> PREVIEW.matcher(l.words()).find()).forEach(l -> links.putIfAbsent(l.url(), l));
        }

        List<NewsLink> result = links.values().stream().limit(MAX_LINKS).toList();
        if (!result.isEmpty()) {
            redis.opsForValue().set(keyPrefix + V1Keys.MATCH_NEWS, json.writeValueAsString(result), LINKS_TTL);
        }

        return result;
    }

    // Altyapı, kadın takımı ve diğer branşların haberleri A takımının maçı değildir.
    private static boolean isAbout(String words, MatchSummary match) {
        List<String> tokens = List.of(words.split(" "));

        return !OTHER_TEAM.matcher(words).find() && TeamMentions.score(tokens, match.homeTeam(), "") >= 1 && TeamMentions.score(tokens, match.awayTeam(), "") >= 1;
    }

    /**
     * Haberlerdeki eksikleri kadrolarla eşleştirir.
     *
     * @param articles Maçın haberleri (text: eksik yazan satırlar)
     * @param match Maç
     * @param squads Takım adı => kadro
     * @return Eksikler ve kaynakları; bir haber kesin, diğeri şüpheli yazdıysa kesin olan geçerlidir
     */
    static Report report(List<Article> articles, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        Map<Integer, TeamAbsence> players = new LinkedHashMap<>();
        List<AbsenceSource> sources = new ArrayList<>();
        for (Article article : articles) {
            List<TeamAbsence> found = article.text().lines().flatMap(line -> absences(line, match, squads).stream()).toList();
            for (TeamAbsence absence : found) {
                TeamAbsence known = players.get(absence.playerId());
                if (known == null || (TeamAbsence.DOUBTFUL.equals(known.status()) && !TeamAbsence.DOUBTFUL.equals(absence.status()))) {
                    players.put(absence.playerId(), absence);
                }
            }

            if (!found.isEmpty() && sources.size() < MAX_SOURCES) {
                sources.add(new AbsenceSource(article.site(), article.url()));
            }
        }

        return new Report(List.copyOf(players.values()), sources);
    }

    /**
     * Haberin eksik yazan satırları.
     *
     * @param html Sayfanın HTML'i
     * @return Satır sonuyla ayrılmış cümleler ve listeler; yoksa boş metin
     */
    static String text(String html) {
        String text = BLOCK.matcher(HIDDEN.matcher(html).replaceAll(" ")).replaceAll("\n");
        text = Normalizer.normalize(HtmlUtils.htmlUnescape(TAG.matcher(text).replaceAll(" ")), Normalizer.Form.NFC);
        List<String> blocks = Arrays.stream(text.split("\n")).map(b -> SPACE.matcher(b).replaceAll(" ").strip()).filter(b -> !b.isEmpty()).toList();
        List<String> lines = new ArrayList<>();
        for (int i = 0; i < blocks.size(); i++) {
            String block = blocks.get(i);
            if (LIST.matcher(fold(block)).find()) {
                // Adlar başlığın altındaki satırda da olabilir.
                lines.add(block.endsWith(":") && i + 1 < blocks.size() ? block + " " + blocks.get(i + 1) : block);
            } else {
                Arrays.stream(SENTENCE.split(block)).filter(s -> OUT.matcher(fold(s)).find()).forEach(lines::add);
            }
        }

        return lines.stream().filter(l -> l.length() <= MAX_LINE).distinct().limit(MAX_LINES).collect(Collectors.joining("\n"));
    }

    private static List<TeamAbsence> absences(String line, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        String folded = fold(line);
        List<MatchResult> lists = LIST.matcher(folded).results().toList();
        List<TeamAbsence> result = new ArrayList<>();
        if (lists.isEmpty()) {
            stated(result, line, folded, match, squads);
        }

        lists.forEach(label -> listed(result, line, folded, label, match, squads));

        return result;
    }

    // "Sakatlar: Agbadou, Trossard, Taylan Bulut (Şüpheli)".
    private static void listed(List<TeamAbsence> result, String line, String folded, MatchResult label, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        Matcher next = LABEL.matcher(folded);
        int end = Math.min(next.find(label.end()) ? next.start() : line.length(), label.end() + MAX_LIST_LENGTH);
        for (FoundName name : names(line, folded, label.end(), end, match, squads, "")) {
            int stop = folded.indexOf(',', name.end());
            String note = folded.substring(name.end(), stop < 0 || stop > end ? end : stop);
            if (DOUBT.matcher(note).find() || label.group().contains("supheli")) {
                result.add(absence(name, new Kind(TeamAbsence.DOUBTFUL, LocalizedText.of("Şüpheli", "Doubtful"))));
            } else {
                result.add(absence(name, kind(note.contains("(") && KIND.matcher(note).find() ? note : label.group())));
            }
        }
    }

    // "Sakatlıkları süren Trossard ve Agbadou, Eskişehirspor maçında forma giyemeyecek."
    private static void stated(List<TeamAbsence> result, String line, String folded, MatchSummary match, Map<String, List<LineupPlayer>> squads) {
        int start = 0;
        Matcher verb = OUT.matcher(folded);
        while (verb.find()) {
            // Karşıt cümleciğin oyuncuları eksik değildir ("Rashica ilk 11'de başlarken Trossard ...").
            int from = start;
            Matcher contrast = CONTRAST.matcher(folded.substring(start, verb.start()));
            while (contrast.find()) {
                from = start + contrast.end();
            }

            start = verb.end();
            String clause = folded.substring(from, verb.start());
            if (VETO.matcher(clause).find() || isOtherMatch(line.substring(from, verb.start()), match)) {
                continue;
            }

            List<MatchResult> kinds = KIND.matcher(clause).results().toList();
            for (FoundName name : names(line, folded, from, verb.start(), match, squads, verb.group())) {
                // Oyuncunun gerekçesi önünde yazar; yazmıyorsa arkasındaki.
                String reason = kinds.isEmpty() ? "" : kinds.get(0).group();
                for (MatchResult kind : kinds) {
                    reason = from + kind.start() < name.start() ? kind.group() : reason;
                }

                result.add(absence(name, kind(reason)));
            }
        }
    }

    // "Göztepe maçında oynamayacak": bu maçın takımı ya da turnuvası değilse cümle başka maç içindir.
    private static boolean isOtherMatch(String clause, MatchSummary match) {
        Matcher other = OTHER_MATCH.matcher(clause);
        while (other.find()) {
            List<String> words = TeamMentions.tokens(other.group("name"));
            if (TeamMentions.score(words, match.homeTeam(), match.awayTeam()) < 1 && words.stream().noneMatch(w -> w.startsWith("kupa") || w.startsWith("lig"))) {
                return true;
            }
        }

        return false;
    }

    private static TeamAbsence absence(FoundName name, Kind kind) {
        LineupPlayer player = name.player();

        return new TeamAbsence(name.team(), player.name(), kind.status(), kind.reason(), player.playerId(), player.position(), player.number(), player.photo());
    }

    private static Kind kind(String text) {
        boolean injured = INJURED.matcher(text).find();
        boolean suspended = SUSPENDED.matcher(text).find();
        if (injured && suspended) {
            return new Kind(TeamAbsence.NOT_IN_SQUAD, LocalizedText.of("Sakat ya da cezalı", "Injured or suspended"));
        } else if (injured) {
            return new Kind(TeamAbsence.INJURED, LocalizedText.of("Sakatlık", "Injury"));
        } else if (suspended) {
            return new Kind(TeamAbsence.SUSPENDED, LocalizedText.of("Cezalı", "Suspended"));
        } else if (ILL.matcher(text).find()) {
            return new Kind(TeamAbsence.INJURED, LocalizedText.of("Sağlık sorunu", "Illness"));
        }

        return new Kind(TeamAbsence.NOT_IN_SQUAD, LocalizedText.of("Bu maçta oynamayacak", "Will not play in this match"));
    }

    private static List<FoundName> names(String line, String folded, int from, int to, MatchSummary match, Map<String, List<LineupPlayer>> squads, String verb) {
        List<MatchResult> words = WORD.matcher(line).results().filter(w -> w.start() >= from && w.end() <= to).toList();
        List<FoundName> result = new ArrayList<>();
        for (int i = 0; i < words.size(); i++) {
            MatchResult found = words.get(i);
            if (!isCapital(found) || !isSubject(folded.substring(found.end(), to), verb) || isFirstName(line, words, i, match)) {
                continue;
            }

            String word = folded.substring(found.start(), found.end());
            List<String> firstNames = firstNames(line, words, i);
            List<FoundName> candidates = new ArrayList<>();
            squads.forEach((team, squad) -> squad.stream().filter(p -> p.playerId() != null && fits(TeamMentions.tokens(p.name()), word, firstNames))
                .forEach(p -> candidates.add(new FoundName(team, p, found.start(), found.end()))));
            if (candidates.size() == 1) {
                result.add(candidates.get(0));
            }
        }

        return result;
    }

    private static boolean isCapital(MatchResult word) {
        return Character.isUpperCase(word.group().charAt(0));
    }

    // Hemen ardından büyük harfli başka bir ad geliyorsa sözcük soyadı değildir; takım adı olabilir ("Trossard Eskişehirspor karşısında").
    private static boolean isFirstName(String line, List<MatchResult> words, int i, MatchSummary match) {
        if (i + 1 >= words.size() || !isCapital(words.get(i + 1))) {
            return false;
        }

        String gap = line.substring(words.get(i).end(), words.get(i + 1).start());

        return (" ".equals(gap) || "-".equals(gap)) && TeamMentions.score(List.of(fold(words.get(i + 1).group())), match.homeTeam(), match.awayTeam()) < 1;
    }

    // Soyadının önündeki bitişik adlar; "Belçikalı", "Kaptan" gibi sıfatlar ad değildir.
    private static List<String> firstNames(String line, List<MatchResult> words, int i) {
        List<String> names = new ArrayList<>();
        for (int j = i - 1; j >= 0 && j >= i - MAX_FIRST_NAMES; j--) {
            String name = fold(words.get(j).group());
            if (!NAME_GAPS.contains(line.substring(words.get(j).end(), words.get(j + 1).start())) || !isCapital(words.get(j)) || TITLE.matcher(name).matches()) {
                break;
            }

            names.add(name);
        }

        return names;
    }

    private static boolean fits(List<String> parts, String word, List<String> firstNames) {
        if (parts.isEmpty() || !parts.get(parts.size() - 1).equals(word)) {
            return false;
        }

        // Kadroda tek adla yazılan oyuncu ("Talisca") ya da haberde yalnızca soyadı.
        if (parts.size() == 1 || firstNames.isEmpty()) {
            return word.length() >= MIN_BARE_NAME;
        }

        return word.length() >= MIN_SURNAME
            && firstNames.stream().anyMatch(first -> parts.subList(0, parts.size() - 1).stream().anyMatch(p -> p.charAt(0) == first.charAt(0)));
    }

    // Kesme işaretli ek, oyuncunun cümlenin öznesi olmadığını gösterir ("Trossard'ın yerine"); "X'ten yararlanamayacak" ve "X'in yanı sıra" dışında.
    private static boolean isSubject(String rest, String verb) {
        Matcher suffix = SUFFIX.matcher(rest);

        return !suffix.find() || suffix.group("also") != null || (verb.startsWith("yararlan") && suffix.group("from") != null);
    }

    // Aksansız, küçük harfli metin; harflerin yeri değişmez.
    private static String fold(String text) {
        StringBuilder folded = new StringBuilder(text.length());
        for (char c : text.toCharArray()) {
            if (c == 'İ' || c == 'ı') {
                folded.append('i');
            } else if (Character.isLetter(c)) {
                folded.append(Character.toLowerCase(Normalizer.normalize(String.valueOf(c), Normalizer.Form.NFD).charAt(0)));
            } else {
                folded.append(c == '’' || c == '‘' || c == '`' ? '\'' : c);
            }
        }

        return folded.toString();
    }
}
