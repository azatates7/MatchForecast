package com.matchforecast.backendv2.forecasts;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Yayıncı kanal adını tek biçime getirir; v1'deki GeminiAbsenceResearcher.BroadcasterName ve Precise.
 * Okunurken uygulanır: ana sayfa kartları (öne çıkan maçlar) elle girilen kanalı ve araştırmanın bulduğunu bu biçimde gösterir.
 * Invariant: dil kuralı kullanılmaz (Locale.ROOT); Türkçe kuralla "TIVIBU" => "tıvıbu" olmasın.
 */
public final class Broadcasters {

    // Kanal adında büyük harfle kalan kısaltmalar (bunlar dışında tamamı büyük en fazla 3 harflik parçalar da korunur).
    private static final Set<String> ACRONYMS = Set.of("TRT", "TNT", "HBO", "ATV", "NTV", "TV", "TV8", "TOD", "DAZN", "BBC", "ESPN", "CBC", "HD");

    // Birden fazla kanalı ayıran yazımlar: virgül, "/", ";", " ve ", " and ", " & ", " + ". Rakamdan önceki virgül ayırıcı değildir: "TV8,5" tek kanaldır.
    private static final Pattern SEPARATOR = Pattern.compile("\\s*(?:,(?!\\d)|[;/])\\s*|\\s+(?:ve|and|&|\\+)\\s+", Pattern.CASE_INSENSITIVE);

    // Markanın kendi yazımı: "Bein Sports Max 1" => "beIN SPORTS MAX 1" (kelime kelime biçimlemeden sonra uygulanır).
    private static final Pattern BEIN_BRAND = Pattern.compile("^Bein Sports(?: (Max|Haber))?\\b");

    private static final String BEIN = "beIN SPORTS";
    private static final String BEIN_HD = "beIN SPORTS HD";

    private Broadcasters() {
    }

    /**
     * Kanal adı tek biçimde: kelime başları büyük ("tabii spor" => "Tabii Spor"); bilinen kısaltmalar (TRT, TNT…) ve tamamı büyük en fazla 3 harflik parçalar korunur.
     * Birden fazla kanal virgülle yazılır ("TRT Spor ve beIN SPORTS MAX 1" => "TRT Spor, beIN SPORTS MAX 1"); aynı kanal bir kez yazılır.
     *
     * @param name Kanal adı (elle girilen)
     * @return Biçimlenmiş kanal adı
     */
    public static String name(String name) {
        return String.join(", ", channels(name));
    }

    /**
     * Araştırmanın bulduğu kanal: name() biçimi; kanal kalmazsa null.
     * Numarasız marka ("beIN SPORTS") yalnızca aynı markanın numaralı kanalı da yazılmışsa atılır ("beIN SPORTS, beIN SPORTS 2" => "beIN SPORTS 2"); tek başına ise gösterilir.
     *
     * @param name Kanal adı (birden fazla olabilir)
     * @return Kanallar ya da null
     */
    public static String precise(String name) {
        if (name == null || name.isBlank()) {
            return null;
        }

        List<String> channels = channels(name);
        boolean numbered = channels.stream().anyMatch(channel -> channel.startsWith(BEIN + " ") && !channel.equals(BEIN_HD));
        if (numbered) {
            channels = channels.stream().filter(channel -> !channel.equals(BEIN) && !channel.equals(BEIN_HD)).toList();
        }

        return channels.isEmpty() ? null : String.join(", ", channels);
    }

    /**
     * @param name Bir ya da birden fazla kanal adı
     * @return Biçimlenmiş kanal adları; boş ve tekrar edenler (büyük / küçük harf farkı gözetmeden) atılır
     */
    private static List<String> channels(String name) {
        List<String> result = new ArrayList<>();
        for (String channel : SEPARATOR.split(name)) {
            List<String> words = new ArrayList<>();
            for (String word : channel.split(" ")) {
                if (!word.isEmpty()) {
                    List<String> parts = new ArrayList<>();
                    for (String part : word.split("-", -1)) {
                        parts.add(titlePart(part));
                    }
                    words.add(String.join("-", parts));
                }
            }

            String formatted = brand(String.join(" ", words));
            if (!formatted.isEmpty() && result.stream().noneMatch(existing -> existing.equalsIgnoreCase(formatted))) {
                result.add(formatted);
            }
        }

        return result;
    }

    /**
     * @param channel Biçimlenmiş kanal adı
     * @return beIN markası kendi yazımıyla
     */
    private static String brand(String channel) {
        Matcher matcher = BEIN_BRAND.matcher(channel);
        if (!matcher.find()) {
            return channel;
        }

        String suffix = matcher.group(1) == null ? "" : " " + matcher.group(1).toUpperCase(Locale.ROOT);

        return BEIN + suffix + channel.substring(matcher.end());
    }

    /**
     * @param part Kanal adının tek kelimesi
     * @return Kısaltmaysa büyük, değilse ilk harf büyük gerisi küçük; harf yoksa (ör. "1") olduğu gibi
     */
    private static String titlePart(String part) {
        long letters = part.chars().filter(Character::isLetter).count();
        if (letters == 0) {
            return part;
        }

        boolean allUpper = part.chars().filter(Character::isLetter).allMatch(Character::isUpperCase);
        if (ACRONYMS.contains(part.toUpperCase(Locale.ROOT)) || (letters <= 3 && allUpper)) {
            return part.toUpperCase(Locale.ROOT);
        }

        String lower = part.toLowerCase(Locale.ROOT);
        int first = 0;
        while (!Character.isLetter(lower.charAt(first))) {
            first++;
        }

        return lower.substring(0, first) + Character.toUpperCase(lower.charAt(first)) + lower.substring(first + 1);
    }
}