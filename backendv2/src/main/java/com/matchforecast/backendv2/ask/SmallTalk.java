package com.matchforecast.backendv2.ask;

import java.util.List;
import java.util.stream.Stream;

import com.matchforecast.backendv2.web.Lang;

/**
 * Selam, hâl hatır ve teşekkür mesajlarına hazır cevap (AI çağrılmaz, günlük soru sınırından düşmez); v1'deki SmallTalk ile aynı liste.
 * Mesajın tamamı bu kalıplardan oluşmalıdır: "Merhaba, Galatasaray maçı ne olur ?" normal soru olarak cevaplanır.
 */
public final class SmallTalk {

    /**
     * Mesajda birden fazlası varsa sonra gelen cevaplanır: "Merhaba, nasılsın ?" => hâl hatır.
     */
    private enum Kind { FILLER, GREETING, THANKS, FINE, HOW_ARE_YOU }

    /**
     * @param kind Tür
     * @param words Kalıbın sözcükleri
     */
    private record Phrase(Kind kind, List<String> words) {
    }

    // Aksansız, küçük harfli sözcükler (TeamMentions.tokens).
    private static final List<Phrase> PHRASES = Stream.of(
        phrases(Kind.GREETING, "merhaba", "merhabalar", "selam", "selamlar", "selamun aleykum", "slm", "mrb", "gunaydin", "iyi gunler", "iyi aksamlar", "iyi geceler",
            "hi", "hello", "hey", "good morning", "good afternoon", "good evening", "hallo", "guten morgen", "guten tag", "guten abend", "servus"),
        phrases(Kind.HOW_ARE_YOU, "nasilsin", "nasilsiniz", "nasil gidiyor", "naber", "ne haber", "iyi misin", "how are you", "how are you doing", "how is it going", "how s it going",
            "wie geht es dir", "wie geht s", "wie geht s dir", "wie gehts", "wie gehts dir"),
        phrases(Kind.FINE, "iyiyim", "iyi", "ben de iyiyim", "bende iyiyim", "i am fine", "i m fine", "i am good", "i m good", "fine", "mir geht es gut", "mir geht s gut", "gut"),
        phrases(Kind.THANKS, "tesekkurler", "tesekkur ederim", "tesekkur ederiz", "tesekkur", "sag ol", "sagol", "sag olun", "sagolun", "eyvallah", "tsk", "tskler",
            "thanks", "thank you", "thx", "danke", "danke dir", "danke schon", "dankeschon", "vielen dank"),
        phrases(Kind.FILLER, "cok", "tamam", "tamamdir", "peki", "super", "ok", "okay", "sana", "size", "a lot", "very much", "so much", "sehr"))
        .flatMap(stream -> stream)
        .toList();

    private static final int LONGEST_PHRASE = PHRASES.stream().mapToInt(phrase -> phrase.words().size()).max().orElse(0);

    private SmallTalk() {
    }

    /**
     * Mesaj yalnızca selam, hâl hatır ya da teşekkürse hazır cevabı döner.
     *
     * @param message Kullanıcının yazdığı mesaj
     * @return İstek dilinde cevap; soru içeren mesajda null
     */
    public static String reply(String message) {
        Kind kind = kindOf(TeamMentions.tokens(message));
        if (kind == null) {
            return null;
        }

        return switch (kind) {
            case GREETING -> Lang.t("Merhaba, nasıl yardımcı olabilirim ?", "Hello, how can I help you ?", "Hallo, wie kann ich dir helfen ?");
            case HOW_ARE_YOU -> Lang.t("İyiyim, sen nasılsın ?", "I'm fine, how are you ?", "Mir geht es gut, und dir ?");
            case FINE -> Lang.t("Sevindim, nasıl yardımcı olabilirim ?", "Glad to hear that, how can I help you ?", "Das freut mich, wie kann ich dir helfen ?");
            case THANKS -> Lang.t("Rica ederim, başka sorun varsa alabilirim.", "You're welcome, I can take another question if you have one.",
                "Gern geschehen, du kannst gerne weitere Fragen stellen.");
            case FILLER -> null;
        };
    }

    private static Kind kindOf(List<String> words) {
        Kind found = null;
        int index = 0;
        while (index < words.size()) {
            Phrase phrase = longest(words, index);
            if (phrase == null) {
                return null;
            }

            if (found == null || phrase.kind().compareTo(found) > 0) {
                found = phrase.kind();
            }

            index += phrase.words().size();
        }

        return found;
    }

    private static Phrase longest(List<String> words, int start) {
        for (int length = Math.min(LONGEST_PHRASE, words.size() - start); length > 0; length--) {
            for (Phrase phrase : PHRASES) {
                if (phrase.words().size() == length && matches(words, start, phrase.words())) {
                    return phrase;
                }
            }
        }

        return null;
    }

    private static boolean matches(List<String> words, int start, List<String> phrase) {
        for (int i = 0; i < phrase.size(); i++) {
            if (!same(words.get(start + i), phrase.get(i))) {
                return false;
            }
        }

        return true;
    }

    // Uzatılmış son harf de tutar: "selammm", "merhabaaa".
    private static boolean same(String typed, String word) {
        char last = word.charAt(word.length() - 1);

        return typed.startsWith(word) && typed.substring(word.length()).chars().allMatch(letter -> letter == last);
    }

    private static Stream<Phrase> phrases(Kind kind, String... phrases) {
        return Stream.of(phrases).map(phrase -> new Phrase(kind, List.of(phrase.split(" "))));
    }
}
