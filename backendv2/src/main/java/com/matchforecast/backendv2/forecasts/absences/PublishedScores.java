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

import com.matchforecast.backendv2.ask.TeamMentions;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.springframework.web.util.HtmlUtils;
import tools.jackson.databind.JsonNode;

/**
 * Basının yayımladığı yapay zeka skorları (ChatGPT, Gemini, Claude, Grok): araştırma cevabından okuma ve haber sayfasında doğrulama; v1'deki PublishedScores ile aynı kurallar.
 * Saf mantık; sayfayı PublishedScoreChecker açar. Bir skor ancak şu koşulların hepsi sağlanırsa kabul edilir:
 * - Haber bu maçındır: başlığında ya da özetinde iki takım da geçer ve en fazla MAX_AGE_DAYS gün önce, en geç maç günü yayımlanmıştır (eski derbilerin haberi elenir).
 * - Modelin adından sonra, başka bir modelin adı gelmeden yazan ilk skor budur.
 * - Skor kazanan takım başa alınarak yazılmışsa ("Galatasaray 2-1 kazanır", Galatasaray deplasmanda) çevrilerek karşılaştırılır.
 * Haber bir modele hem 1-2 hem 2-1 yazmışsa (biri kazanan başta) yanında takım adı olan okuma geçerlidir.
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

    // Skor ev sahibi başta; named: yanında takım adı geçiyor.
    private record Reading(int home, int away, boolean named) {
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
            "\"aiScores\": [ { \"model\": \"ChatGPT|Gemini|Claude|Grok\", \"home\": 2, \"away\": 1, \"url\": \"https://...\" } ]",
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
        if (!isArticleOf(html, match)) {
            return null;
        }

        List<Reading> readings = readings(plain(html), claim.provider(), match);
        List<Reading> found = readings.stream().filter(r -> r.home() == claim.home() && r.away() == claim.away()).toList();
        boolean mirrored = claim.home() != claim.away() && readings.stream().anyMatch(r -> r.home() == claim.away() && r.away() == claim.home());
        if (found.isEmpty() || (mirrored && found.stream().noneMatch(Reading::named))) {
            return null;
        }

        return new AiScore(claim.provider(), claim.home(), claim.away(), siteName(html, page), page.toASCIIString());
    }

    private static boolean isArticleOf(String html, MatchSummary match) {
        Matcher published = PUBLISHED.matcher(html);
        if (!published.find()) {
            return false;
        }

        LocalDate date;
        try {
            date = LocalDate.parse(published.group("date"));
        } catch (DateTimeParseException ex) {
            return false;
        }

        LocalDate matchDay = match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
        if (date.isAfter(matchDay) || date.isBefore(matchDay.minusDays(MAX_AGE_DAYS))) {
            return false;
        }

        List<String> words = TeamMentions.tokens(HtmlUtils.htmlUnescape(HEADLINE.matcher(html).results().map(MatchResult::group).collect(Collectors.joining(" "))));

        return mentions(words, match.homeTeam()) && mentions(words, match.awayTeam());
    }

    // Modelin adının her geçişinden sonraki ilk skor, ev sahibi başta olacak biçimde.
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
            if (score.find()) {
                readings.add(reading(segment, score, match));
            }
        }

        return readings;
    }

    private static Reading reading(String segment, Matcher score, MatchSummary match) {
        int first = Integer.parseInt(score.group(1));
        int second = Integer.parseInt(score.group(2));
        List<String> before = TeamMentions.tokens(segment.substring(Math.max(0, score.start() - TEAMS_BEFORE), score.start()));
        List<String> after = TeamMentions.tokens(segment.substring(score.end(), Math.min(segment.length(), score.end() + TEAMS_AFTER)));
        boolean homeBefore = mentions(before, match.homeTeam());
        boolean awayBefore = mentions(before, match.awayTeam());
        // Skorun başındaki tek takım deplasmansa ilk sayı onundur; "Galatasaray 1-2 kaybeder" gibi belirsiz yazım çevrilmez.
        boolean awayFirst = awayBefore && !homeBefore && (first > second || mentions(after, match.homeTeam()));

        return new Reading(awayFirst ? second : first, awayFirst ? first : second, homeBefore || awayBefore);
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

        return name.contains("grok") ? AiScore.GROK : null;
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
