package com.matchforecast.backendv2.forecasts.absences;

import java.net.URI;
import java.time.LocalDate;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.regex.MatchResult;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Collectors;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.springframework.web.util.HtmlUtils;
import tools.jackson.databind.JsonNode;

/**
 * Basının yayımladığı yapay zeka skorları (ChatGPT, Gemini, Claude, Grok, Kumru): araştırma cevabından okuma ve haber sayfasında doğrulama; v1'deki PublishedScores ile aynı kurallar.
 * Saf mantık; sayfayı PublishedScoreChecker açar. Bir skor ancak şu koşulların hepsi sağlanırsa kabul edilir:
 * - Haber bu maçındır: başlığında ya da özetinde iki takım da geçer ve en fazla MAX_AGE_DAYS gün önce, en geç maç günü yayımlanmıştır (eski derbilerin haberi elenir).
 * - Modelin adından sonra, başka bir modelin adı gelmeden yazan ilk skor budur.
 * - Skor kazanan takım başa alınarak yazılmışsa ("Galatasaray 2-1 kazanır", Galatasaray deplasmanda) çevrilerek karşılaştırılır.
 * Haber bir modele hem 1-2 hem 2-1 yazmışsa (biri kazanan başta) yanında takım adı olan okuma geçerlidir.
 * scores ise araştırma olmadan, skoru doğrudan haberden alır (ScoreNews). Karşılaştıracak ikinci kaynak olmadığı için hangi takımın golü olduğu belli olmayan yazım atlanır (isClear).
 */
final class PublishedScores {

    private static final int MAX_CLAIMS = 8;
    private static final int MAX_AGE_DAYS = 7;
    private static final int MAX_SITE_NAME = 30;
    // Skor modelin adından en fazla bu kadar karakter sonra aranır.
    private static final int SCORE_DISTANCE = 300;
    // Skorun hangi takımla başladığını anlamak için bakılan metin.
    private static final int TEAMS_BEFORE = 60;
    private static final int TEAMS_AFTER = 30;
    // Geçmiş maçın ya da ilk yarının skorunu anlamak için bakılan metin.
    private static final int CONTEXT_BEFORE = 40;
    // Skorun hemen önündeki takım.
    private static final int TEAM_NEAR = 25;

    private static final Pattern PUBLISHED = Pattern.compile(
        "(?:published_time|datePublished)[\"'\\s:=]{1,6}(?:content\\s*=\\s*[\"'])?(?<date>\\d{4}-\\d{2}-\\d{2})", Pattern.CASE_INSENSITIVE);
    private static final Pattern HEADLINE = Pattern.compile("<title[^>]*>[^<]*|<meta\\b[^>]*\\b(?:og:title|description)\\b[^>]*>", Pattern.CASE_INSENSITIVE);
    private static final Pattern SITE_NAME = Pattern.compile("og:site_name[\"']\\s+content\\s*=\\s*[\"'](?<name>[^\"'<>]*)", Pattern.CASE_INSENSITIVE);
    private static final Pattern HIDDEN = Pattern.compile("<(script|style|noscript)\\b.*?</\\1\\s*>|<!--.*?-->", Pattern.CASE_INSENSITIVE | Pattern.DOTALL);
    private static final Pattern TAG = Pattern.compile("<[^>]*>");
    private static final Pattern SPACE = Pattern.compile("[\\s\\u00A0]+");
    // Skorları karışmasın diye gösterilmeyen modellerin adı da tanınır.
    private static final Pattern MODEL = Pattern.compile("\\b(?:chatgpt|gpt|gemini|claude|grok|deepseek|copilot|perplexity|kumru|cloud|meta ai|mistral)");
    // Diziliş (4-2-3-1), tarih ve iki basamaklı sayılar skor sayılmaz.
    private static final Pattern SCORE = Pattern.compile("(?<![\\d.,-])(\\d)\\s?[-–—]\\s?(\\d)(?![\\d-]|[.,]\\d|\\s?[-–—]\\s?\\d)");
    private static final Pattern CLOUD = Pattern.compile("\\bcloud\\b");
    // Tahmin olmayan skorlar: ilk yarı ve oynanmış maçlar.
    private static final Pattern OTHER_SCORE = Pattern.compile("ilk yari|ilk devre|ilk maç|son maç|geçen|alinan|oynanan|yendiği");
    private static final Pattern DOUBT = Pattern.compile("karşisinda|önünde|deplasman|kaybe|mağlup|yenil");
    private static final Pattern WIN = Pattern.compile("kazan|galip|galibiyet|yener|üstün");
    // "Skor tahmini: 1-2" ve "ChatGPT 1-2": skorun önünde iki nokta ya da yalnızca model adı.
    private static final Pattern LABEL = Pattern.compile("(?:.*:)?[ \\-–\"“]*", Pattern.DOTALL);
    private static final List<String> PROVIDERS = List.of(AiScore.GPT, AiScore.GEMINI, AiScore.CLAUDE, AiScore.GROK, AiScore.KUMRU);
    private static final Pattern GOALS = Pattern.compile("\\d");

    private PublishedScores() {
    }

    /**
     * Modelin bir haberde gördüğünü yazdığı skor; sayfada doğrulanmadan gösterilmez.
     *
     * @param provider AiScore sabitleri
     * @param home Ev sahibinin golü
     * @param away Deplasman takımının golü
     * @param url Haberin adresi
     */
    record Claim(String provider, int home, int away, String url) {
    }

    /**
     * Açılmış bir haberin skor aranan kısmı; kaydı v1 ile ortaktır.
     *
     * @param link Haberin listedeki adresi; aynı haber yeniden açılmaz
     * @param url Yönlendirmelerden sonraki adres
     * @param site Haber sitesinin adı
     * @param published Yayın günü ("2026-12-24")
     * @param headline Başlığın ve özetin sözcükleri
     * @param text Model adları ve onları izleyen metin; model adı geçmiyorsa boş
     */
    record Article(@JsonProperty("Link") String link, @JsonProperty("Url") String url, @JsonProperty("Site") String site,
                   @JsonProperty("Published") String published, @JsonProperty("Headline") String headline, @JsonProperty("Text") String text) {
    }

    // Skor ev sahibi başta; named: önünde takım adı geçiyor, clear: hangi sayının hangi takıma ait olduğu belli.
    private record Reading(int home, int away, boolean named, boolean clear) {
    }

    /**
     * Araştırma isteğine eklenen bölüm; yalnızca haberi çıkan maçlarda (Süper Lig, Türkiye Kupası, Türk takımının Avrupa maçı) eklenir.
     *
     * @param match Maç
     * @return İstek metni
     */
    static String prompt(MatchSummary match) {
        return String.join("\n",
            "Yapay zeka skorları: basının bu maç için yayımladığı yapay zeka skor tahminlerini de ara (ör. \"yapay zeka " + match.homeTeam() + " " + match.awayTeam()
                + " skor tahmini\"). Cevaptaki JSON'a şu alanı ekle:",
            "\"aiScores\": [ { \"model\": \"ChatGPT|Gemini|Claude|Grok|Kumru\", \"home\": 2, \"away\": 1, \"url\": \"https://...\" } ]",
            "home " + match.homeTeam() + " takımının, away " + match.awayTeam()
                + " takımının golüdür; haber kazananı başa yazmışsa çevir. Model birden çok skor verdiyse ilkini yaz.",
            "Yalnızca bu maçın haberinde açıkça yazan skoru ve o haberin tam adresini yaz; kendin tahmin etme. Bulamadıysan boş liste yaz.");
    }

    /**
     * Model cevabındaki aiScores; tanınmayan model, geçersiz skor ve adressiz satır atılır.
     *
     * @param raw Model cevabındaki aiScores
     * @return Doğrulanacak skorlar; alan yoksa ya da bozuksa boş
     */
    static List<Claim> claims(JsonNode raw) {
        Set<Claim> claims = new LinkedHashSet<>();
        if (raw.isArray()) {
            for (JsonNode item : raw) {
                String provider = provider(text(item, "model"));
                Integer home = goals(item.path("home"));
                Integer away = goals(item.path("away"));
                String url = text(item, "url").strip();
                if (provider != null && home != null && away != null && !url.isEmpty()) {
                    claims.add(new Claim(provider, home, away, url));
                }
            }
        }

        return claims.stream().limit(MAX_CLAIMS).toList();
    }

    /**
     * Haber sayfasında skoru arar.
     *
     * @param html Sayfanın HTML'i
     * @param page Sayfanın adresi (yönlendirmelerden sonra)
     * @param match Maç
     * @param claim Aranan skor
     * @return Kaynağıyla skor; sayfa bu maçın haberi değilse ya da skor yazmıyorsa null
     */
    static AiScore verify(String html, URI page, MatchSummary match, Claim claim) {
        Article article = article(html, page, page.toASCIIString());
        if (article == null || !isArticleOf(article, match)) {
            return null;
        }

        List<Reading> readings = readings(article.text(), claim.provider(), match);
        List<Reading> found = readings.stream().filter(r -> r.home() == claim.home() && r.away() == claim.away()).toList();
        boolean mirrored = claim.home() != claim.away() && readings.stream().anyMatch(r -> r.home() == claim.away() && r.away() == claim.home());
        if (found.isEmpty() || (mirrored && found.stream().noneMatch(Reading::named))) {
            return null;
        }

        return new AiScore(claim.provider(), claim.home(), claim.away(), article.site(), article.url());
    }

    /**
     * Haberin yazdığı bütün skorlar; araştırma cevabı gerekmez.
     *
     * @param article Haber
     * @param match Maç
     * @return Model başına en çok bir skor; haber bu maçın değilse boş
     */
    static List<AiScore> scores(Article article, MatchSummary match) {
        if (article.text().isEmpty() || !isArticleOf(article, match)) {
            return List.of();
        }

        List<AiScore> scores = new ArrayList<>();
        for (String provider : PROVIDERS) {
            List<Reading> clear = readings(article.text(), provider, match).stream().filter(Reading::clear).toList();
            // Takım adı yazmayan skorlar birbirini tutmuyorsa hangisinin tahmin olduğu bilinemez.
            boolean agree = clear.stream().map(r -> List.of(r.home(), r.away())).distinct().count() == 1;
            clear.stream().filter(r -> r.named() || agree).findFirst()
                .ifPresent(r -> scores.add(new AiScore(provider, r.home(), r.away(), article.site(), article.url())));
        }

        return scores;
    }

    /**
     * Sayfanın skor aranan kısmını ayırır.
     *
     * @param html Sayfanın HTML'i
     * @param page Sayfanın adresi (yönlendirmelerden sonra)
     * @param link Haberin listedeki adresi
     * @return Haber; yayın günü yazmıyorsa null
     */
    static Article article(String html, URI page, String link) {
        Matcher published = PUBLISHED.matcher(html);
        if (!published.find()) {
            return null;
        }

        List<String> headline = TeamMentions.tokens(HtmlUtils.htmlUnescape(HEADLINE.matcher(html).results().map(MatchResult::group).collect(Collectors.joining(" "))));
        String text = plain(html);
        // Bazı haberler Claude'u "Cloud" diye yazar; başka bir şeyle karışmasın diye haberde Claude da geçmelidir.
        if (text.contains("claude") || headline.stream().anyMatch(word -> word.startsWith("claude"))) {
            text = CLOUD.matcher(text).replaceAll("claude");
        }

        return new Article(link, page.toASCIIString(), siteName(html, page), published.group("date"),
            headline.stream().distinct().collect(Collectors.joining(" ")), modelText(text));
    }

    /**
     * Haber bu maçın mı: başlığında ya da özetinde iki takım da geçer ve maçtan en çok MAX_AGE_DAYS gün önce yayımlanmıştır.
     *
     * @param article Haber
     * @param match Maç
     * @return Bu maçın haberiyse true
     */
    static boolean isArticleOf(Article article, MatchSummary match) {
        LocalDate date;
        try {
            date = LocalDate.parse(article.published());
        } catch (DateTimeParseException ex) {
            return false;
        }

        LocalDate matchDay = match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        if (date.isAfter(matchDay) || date.isBefore(matchDay.minusDays(MAX_AGE_DAYS))) {
            return false;
        }

        List<String> words = List.of(article.headline().split(" "));

        return mentions(words, match.homeTeam()) && mentions(words, match.awayTeam());
    }

    // Yalnızca model adlarının ardından skor aranan parçalar; üst üste binenler birleşir.
    private static String modelText(String text) {
        StringBuilder parts = new StringBuilder();
        int end = 0;
        for (MatchResult model : MODEL.matcher(text).results().toList()) {
            int start = Math.max(end, model.start());
            if (model.start() > end && !parts.isEmpty()) {
                parts.append(' ');
            }

            end = Math.min(text.length(), model.end() + SCORE_DISTANCE);
            parts.append(text, start, end);
        }

        return parts.toString();
    }

    // Modelin adının her geçişinden sonraki ilk skor; geçmiş maçın ve ilk yarının skoru atlanır.
    private static List<Reading> readings(String text, String provider, MatchSummary match) {
        List<MatchResult> models = MODEL.matcher(text).results().toList();
        List<Reading> readings = new ArrayList<>();
        for (int i = 0; i < models.size(); i++) {
            if (!provider.equals(provider(models.get(i).group()))) {
                continue;
            }

            int start = models.get(i).end();
            int next = models.stream().skip(i + 1L).filter(m -> !provider.equals(provider(m.group()))).mapToInt(MatchResult::start).findFirst().orElse(text.length());
            String segment = text.substring(start, Math.min(next, Math.min(text.length(), start + SCORE_DISTANCE)));
            Matcher score = SCORE.matcher(segment);
            int previous = 0;
            while (score.find()) {
                String context = segment.substring(Math.max(previous, score.start() - CONTEXT_BEFORE), score.start());
                previous = score.end();
                if (!OTHER_SCORE.matcher(context).find()) {
                    readings.add(reading(segment, score, match));

                    break;
                }
            }
        }

        return readings;
    }

    private static Reading reading(String segment, Matcher score, MatchSummary match) {
        int first = Integer.parseInt(score.group(1));
        int second = Integer.parseInt(score.group(2));
        String before = segment.substring(Math.max(0, score.start() - TEAMS_BEFORE), score.start());
        String after = segment.substring(score.end(), Math.min(segment.length(), score.end() + TEAMS_AFTER));
        Sides teamsBefore = Sides.of(before, match);
        Sides teamsAfter = Sides.of(after, match);
        // Skorun başındaki tek takım deplasmansa ilk sayı onundur; "Galatasaray 1-2 kaybeder" gibi belirsiz yazım çevrilmez.
        boolean awayFirst = teamsBefore.away() && !teamsBefore.home() && (first > second || teamsAfter.home());
        boolean label = LABEL.matcher(segment.substring(0, score.start())).matches();
        boolean clear = first == second || isClear(first > second, awayFirst, label, before, after, match);

        return new Reading(awayFirst ? second : first, awayFirst ? first : second, teamsBefore.home() || teamsBefore.away(), clear);
    }

    // Metinde geçen takımlar.
    private record Sides(boolean home, boolean away) {

        static Sides of(String text, MatchSummary match) {
            List<String> words = TeamMentions.tokens(text);

            return new Sides(mentions(words, match.homeTeam()), mentions(words, match.awayTeam()));
        }

        boolean onlyHome() {
            return home && !away;
        }

        boolean onlyAway() {
            return away && !home;
        }
    }

    private static boolean isClear(boolean firstWins, boolean awayFirst, boolean label, String before, String after, MatchSummary match) {
        Sides near = Sides.of(before.substring(Math.max(0, before.length() - TEAM_NEAR)), match);
        Sides next = Sides.of(after, match);
        // "Fenerbahçe 2-1 Trabzonspor": iki yanında iki takım.
        if (near.onlyHome() && next.onlyAway()) {
            return true;
        } else if (near.onlyAway() && next.onlyHome()) {
            return awayFirst;
        }

        // "Trabzonspor karşısında 2-1", "Fenerbahçe 2-1 kaybeder": ilk sayının kimin olduğu belli değil.
        if (DOUBT.matcher(before).find() || DOUBT.matcher(after).find()) {
            return false;
        }

        // Etiketli skor ev sahibi başta yazılır; "sarı-lacivertliler 2-1 kazanır" yazılmayabilir.
        boolean wins = WIN.matcher(after).find();
        Sides teams = Sides.of(before, match);
        if (teams.home() == teams.away()) {
            return (teams.home() || label) && !wins;
        }

        return teams.home() ? firstWins || !wins : awayFirst || label;
    }

    private static boolean mentions(List<String> words, String team) {
        return TeamMentions.score(words, team, "") >= 1;
    }

    private static String provider(String model) {
        String name = model.toLowerCase(Locale.ROOT);
        if (name.contains("gpt")) {
            return AiScore.GPT;
        } else if (name.contains("gemini")) {
            return AiScore.GEMINI;
        } else if (name.contains("claude")) {
            return AiScore.CLAUDE;
        }

        return name.contains("grok") ? AiScore.GROK : name.contains("kumru") ? AiScore.KUMRU : null;
    }

    private static String text(JsonNode item, String name) {
        JsonNode value = item.path(name);

        return value.isString() ? value.stringValue() : "";
    }

    private static Integer goals(JsonNode value) {
        String text = value.isNumber() ? value.asString() : value.isString() ? value.stringValue() : "";

        return GOALS.matcher(text).matches() ? Integer.valueOf(text) : null;
    }

    private static String siteName(String html, URI page) {
        Matcher site = SITE_NAME.matcher(html);
        String name = site.find() ? HtmlUtils.htmlUnescape(site.group("name")).strip() : "";
        if (!name.isEmpty() && name.length() <= MAX_SITE_NAME) {
            return name;
        }

        return page.getHost().toLowerCase(Locale.ROOT).replaceFirst("^www\\.", "");
    }

    // Etiketsiz, küçük harfli metin; "GEMİNİ" de bulunabilsin diye İ ve ı sadeleştirilir.
    private static String plain(String html) {
        String text = HtmlUtils.htmlUnescape(TAG.matcher(HIDDEN.matcher(html).replaceAll(" ")).replaceAll(" "));
        StringBuilder clean = new StringBuilder(text.length());
        for (int i = 0; i < text.length(); i++) {
            char c = text.charAt(i);
            clean.append(c == 'İ' || c == 'ı' ? 'i' : Character.toLowerCase(c));
        }

        return SPACE.matcher(clean).replaceAll(" ");
    }
}
