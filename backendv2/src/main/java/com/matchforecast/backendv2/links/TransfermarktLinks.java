package com.matchforecast.backendv2.links;

import java.nio.charset.StandardCharsets;
import java.text.Normalizer;
import java.util.Arrays;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.stream.Collectors;

/**
 * Transfermarkt adresleri; v1'deki TransfermarktLinks ile aynı kurallar.
 * Profil: "/{ad}/profil/spieler/{id}" (oyuncu), "/{ad}/startseite/verein/{id}" (kulüp), "/{ad}/profil/trainer/{id}" (teknik direktör); sayfayı belirleyen numaradır, ad kısmı okunurluk içindir. Eşleşme yoksa hızlı arama sayfası.
 * Dil: İngilizce arayüzde transfermarkt.com, diğerlerinde transfermarkt.com.tr.
 */
public final class TransfermarktLinks {

    public static final String TEAM = "team";
    public static final String PLAYER = "player";
    // Teknik direktör: veritabanında eşleştirmesi yok; elle girilmiş numara ya da Transfermarkt araması.
    public static final String COACH = "coach";

    // Ad anahtarında yok sayılan kulüp kısaltmaları: "FC Barcelona" ~ "Barcelona", "Beşiktaş JK" ~ "Besiktas".
    private static final Set<String> CLUB_AFFIXES = Set.of("fc", "afc", "cf", "sc", "ac", "as", "ss", "ssc", "cd", "sd", "ud", "rc", "sk", "jk", "fk",
        "nk", "sv", "vfb", "vfl", "tsg", "bsc", "kv", "krc", "rsc", "1", "club", "calcio");

    // Bu kelimeleri içeren kulüp adı ana takım değildir (kadın, genç, rezerv); adla bulmada elenir.
    private static final Set<String> NOT_FIRST_TEAM = Set.of("women", "woman", "ladies", "w", "wfc", "lfc", "femenino", "feminin", "feminine",
        "femminile", "frauen", "kadin", "dames", "ii", "iii", "b", "reserves", "reserve", "youth", "academy", "junior", "juniors", "primavera", "u15",
        "u16", "u17", "u18", "u19", "u20", "u21", "u22", "u23");

    private TransfermarktLinks() {
    }

    /**
     * Ad eşleştirmesinde aday kulüp.
     *
     * @param nameKey Ad anahtarı
     * @param transfermarktId Transfermarkt numarası
     */
    public record Candidate(String nameKey, int transfermarktId) {
    }

    /**
     * @param lang Arayüz dili
     * @return Alan adı
     */
    public static String host(String lang) {
        return lang != null && lang.toLowerCase(Locale.ROOT).startsWith("en") ? "www.transfermarkt.com" : "www.transfermarkt.com.tr";
    }

    /**
     * @param kind team / player / coach
     * @param transfermarktId Transfermarkt numarası
     * @param name Ad (adres okunurluğu için)
     * @param lang Arayüz dili
     * @return Profil adresi
     */
    public static String profileUrl(String kind, int transfermarktId, String name, String lang) {
        String path = switch (kind) {
            case TEAM -> "/startseite/verein/";
            case COACH -> "/profil/trainer/";
            default -> "/profil/spieler/";
        };

        return "https://" + host(lang) + "/" + slug(name) + path + transfermarktId;
    }

    /**
     * @param name Aranacak ad
     * @param lang Arayüz dili
     * @return Hızlı arama adresi
     */
    public static String searchUrl(String name, String lang) {
        return "https://" + host(lang) + "/schnellsuche/ergebnis/schnellsuche?query=" + escape(name == null ? "" : name.strip());
    }

    /**
     * Kulüp adı arama anahtarı: "Beşiktaş JK" => "besiktas", "1. FC Köln" => "koln", "Paris Saint-Germain" => "paris saint germain".
     *
     * @param name Kulüp adı
     * @return Anahtar
     */
    public static String nameKey(String name) {
        return Arrays.stream(slug(name).split("-"))
            .filter(token -> !token.isEmpty() && !CLUB_AFFIXES.contains(token))
            .collect(Collectors.joining(" "));
    }

    /**
     * Aramada denenecek anahtarlar: önce düz anahtar ("Bayern München" => "bayern munchen"), farklıysa Almanca yazımı ("bayern muenchen").
     *
     * @param name Kulüp adı
     * @return Anahtarlar
     */
    public static List<String> nameKeys(String name) {
        String plain = nameKey(name);
        String german = nameKey((name == null ? "" : name).replace("ä", "ae").replace("ö", "oe").replace("ü", "ue")
            .replace("Ä", "Ae").replace("Ö", "Oe").replace("Ü", "Ue").replace("ß", "ss"));

        return german.equals(plain) ? List.of(plain) : List.of(plain, german);
    }

    /**
     * Ada göre kulüp seçimi (API-Football numarasıyla eşleşme yoksa). Adaylar ad anahtarı key'e eşit olanlar ya da "key " ile başlayanlardır ("Coventry" => "Coventry City").
     * Tam eşit olan önce gelir; ana takım olmayanlar (kadın, genç, rezerv) elenir. Birden fazla aday kalırsa Transfermarkt numarası en küçük olan (köklü kulüplerin numarası küçüktür: "Inter" => Inter Milan).
     *
     * @param candidates Adaylar
     * @param key Aranan anahtar
     * @return Transfermarkt numarası; aday yoksa null (bağlantı aramaya düşer)
     */
    public static Integer pickTeam(List<Candidate> candidates, String key) {
        if (key.length() < 3) {
            return null;
        }

        List<Candidate> exact = candidates.stream().filter(c -> c.nameKey().equals(key)).toList();
        List<Candidate> pool = !exact.isEmpty() ? exact : candidates.stream()
            .filter(c -> c.nameKey().startsWith(key + " ")
                && Arrays.stream(c.nameKey().substring(key.length() + 1).split(" ")).noneMatch(NOT_FIRST_TEAM::contains))
            .toList();

        return pool.stream().mapToInt(Candidate::transfermarktId).min().stream().boxed().findFirst().orElse(null);
    }

    /**
     * "Barış Alper Yılmaz" => "baris-alper-yilmaz"; boşsa "-". Yalnızca ASCII harf ve rakam kalır (v1'deki char.IsAsciiLetterOrDigit).
     *
     * @param name Ad
     * @return Adres parçası
     */
    public static String slug(String name) {
        String decomposed = Normalizer.normalize((name == null ? "" : name).replace('ı', 'i').replace('İ', 'I'), Normalizer.Form.NFD);
        StringBuilder sb = new StringBuilder(decomposed.length());
        for (int i = 0; i < decomposed.length(); i++) {
            char c = decomposed.charAt(i);
            if (Character.getType(c) == Character.NON_SPACING_MARK) {
                continue;
            }

            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) {
                sb.append(Character.toLowerCase(c));
            } else if (!sb.isEmpty() && sb.charAt(sb.length() - 1) != '-') {
                sb.append('-');
            }
        }

        String slug = sb.toString().replaceAll("^-+|-+$", "");

        return slug.isEmpty() ? "-" : slug;
    }

    /**
     * .NET'teki Uri.EscapeDataString: RFC 3986'nın ayrılmamış karakterleri (harf, rakam, - _ . ~) dışındaki her bayt %XX (boşluk %20, "+" değil).
     *
     * @param value Metin
     * @return Kodlanmış metin
     */
    static String escape(String value) {
        StringBuilder sb = new StringBuilder();
        for (byte b : value.getBytes(StandardCharsets.UTF_8)) {
            char c = (char) (b & 0xFF);
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~') {
                sb.append(c);
            } else {
                sb.append('%').append(String.format(Locale.ROOT, "%02X", b & 0xFF));
            }
        }

        return sb.toString();
    }
}