package com.matchforecast.backendv2.matches;

import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import java.util.stream.Stream;

/**
 * API-Football'un yanlış yazdığı kulüp adları ve doğruları; v1'deki TeamNames ile aynı liste.
 * Düzeltme cevabın ham metninde yapılır (ApiFootballClient): maç, kadro, puan durumu ve form aynı adı kullanır, ada göre eşleştirme bozulmaz.
 * Eski adla kaydedilmiş tahminler okunurken de düzeltilir. Yeni ad eklemek için iki sürümün listesine de bir satır yeter.
 */
public final class TeamNames {

    private record Correction(String wrong, String right, Pattern escapedWrong, String escapedRight) {

        static Correction of(String wrong, String right) {
            // Kaçışlı yazımda onaltılık harfler büyük ya da küçük olabilir.
            return new Correction(wrong, right, Pattern.compile(Pattern.quote(escaped(wrong)), Pattern.CASE_INSENSITIVE), escaped(right));
        }
    }

    private static final List<Correction> CORRECTIONS = List.of(Correction.of("Muş Sport Klübü", "Muş Spor Kulübü"));

    private TeamNames() {
    }

    /**
     * Metindeki (düz metin ya da JSON) yanlış kulüp adlarını düzeltir; JSON'da kaçışlı yazılmış hali de tanınır.
     *
     * @param text Ad, cümle ya da JSON metni; null olabilir
     * @return Düzeltilmiş metin
     */
    public static String fix(String text) {
        if (text == null) {
            return null;
        }

        String result = text;
        for (Correction correction : CORRECTIONS) {
            result = result.replace(correction.wrong(), correction.right());
            result = correction.escapedWrong().matcher(result).replaceAll(Matcher.quoteReplacement(correction.escapedRight()));
        }

        return result;
    }

    /**
     * Kulübün veritabanında geçebilecek adları: doğru ad ve eski kayıtlardaki yanlış yazımı.
     *
     * @param name Kulüp adı
     * @return Aynı kulübün adları
     */
    public static List<String> variants(String name) {
        return Stream.concat(Stream.of(name), CORRECTIONS.stream().filter(correction -> correction.right().equals(name)).map(Correction::wrong)).toList();
    }

    // ASCII dışındaki harfler JSON kaçışıyla .
    private static String escaped(String name) {
        StringBuilder text = new StringBuilder();
        for (char letter : name.toCharArray()) {
            text.append(letter < 128 ? String.valueOf(letter) : String.format("\\u%04X", (int) letter));
        }

        return text.toString();
    }
}
