package com.matchforecast.backendv2.forecasts.engine;

import java.math.RoundingMode;
import java.text.DecimalFormat;
import java.text.DecimalFormatSymbols;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.function.Predicate;

import com.matchforecast.backendv2.matches.MatchDetails.EventTypes;
import com.matchforecast.backendv2.models.common.match.MatchEvent;
import com.matchforecast.backendv2.models.common.match.MatchStatistics;
import com.matchforecast.backendv2.models.common.match.MatchSummary;

/**
 * İkinci yarı analizi prompt'u; v1'deki SecondHalfPrompt ile aynı metin. Model yalnızca ikinci yarının beklenen değerlerini verir (ev / deplasman golü, korner, sarı kart); olasılıklar SecondHalfBuilder'da hesaplanır.
 * Girdi: devre arası skoru, ilk yarı olayları ve istatistikleri, ilk yarıdaki oyuncu değişiklikleri (çıkan / giren ve çıkanın takımdaki önemi), maç öncesi tahminin beklentileri (başlangıç noktası).
 * Maç öncesi tahmin kayıttaki JSON'dur (Map): v1 ya da v2 üretmiş olabilir; eksik alan atlanır.
 */
public final class SecondHalfPrompt {

    public static final String SYSTEM = """
        Sen deneyimli bir futbol analistisin. Maç devre arasında. Görevin, İKİNCİ YARI için (uzatmalar hariç, normal süre ve
        ikinci yarının uzatma dakikaları dahil) aşağıdakilerin BEKLENEN değerlerini tahmin etmek:
        - homeGoals: ev sahibinin ikinci yarıda atacağı gol
        - awayGoals: deplasman takımının ikinci yarıda atacağı gol
        - corners: ikinci yarıdaki toplam korner (iki takım)
        - yellowCards: ikinci yarıdaki toplam sarı kart (iki takım)

        Kurallar:
        - Değerler ortalama beklentidir, skor tahmini değildir; ondalıklı yaz (ör. 0.8).
        - Başlangıç noktası maç öncesi tahmindir: ikinci yarı, maçın golünün yaklaşık %55'ini, kornerinin yaklaşık yarısını,
          sarı kartının yaklaşık %60'ını içerir. Bunu ilk yarıda olanlara göre ayarla.
        - İlk yarı üstünlüğünü skordan çok şut, isabetli şut ve xG gösterir; topa sahip olma tek başına zayıf bir göstergedir.
          Az sayıda şuttan gelen golü kalıcı üstünlük sayma.
        - Kırmızı kart: 10 kişi kalan takımın gol beklentisini belirgin düşür (~%30), rakibinkini artır (~%20-30).
        - Oyun durumu: geride olan takım ikinci yarıda daha çok risk alır (gol ve korner beklentisi artar), önde olan takım
          skoru korumaya yönelebilir. Fark büyükse (3+) tempo genelde düşer.
        - Kartlar: ilk yarıda kart görmüş oyuncular ve faul sayısı yüksek maçlar ikinci yarıda kart beklentisini artırır.
        - İlk yarıdaki oyuncu değişiklikleri: ikinci yarıya bu kadroyla başlanır. Çıkan oyuncu "kilit" olarak işaretliyse
          (takımın golcüsü / asistçisi ya da düzenli ilk 11'i) o takımın beklentisini düşür; gol ve asist katkısı yüksekse
          hücum beklentisini belirgin düşür. 45. dakikadan önceki değişiklik çoğu zaman sakatlık ya da kötü gidişten
          kaynaklanır (zorunlu değişiklik); sakatlık yazılı değilse sebep uydurma, yalnızca etkisini değerlendir. İlk yarıda
          değişiklik yapan takımın ikinci yarıdaki değişiklik hakkı azalır.
        - Olay listesinde olmayan hiçbir şeyi (sakatlık, oyuncu değişikliği, kart) varsayma; isim uydurma.
        - summary: ikinci yarı beklentisini 2-3 cümleyle Türkçe özetle (ilk yarının kilit noktaları ve beklenen senaryo);
          summaryEn: aynı metnin İngilizcesi.

        Sadece şu JSON'u döndür, başka metin yazma:
        {"homeGoals": 0.8, "awayGoals": 0.6, "corners": 4.5, "yellowCards": 2.2, "summary": "...", "summaryEn": "..."}
        """;

    // Maç öncesi tahminden prompt'a giren beklentiler.
    private static final Set<String> BASELINE_METRICS = Set.of("HomeGoals", "AwayGoals", "FirstHalfGoals", "Corners", "YellowCards");

    private SecondHalfPrompt() {
    }

    /**
     * İkinci yarı analizi isteğinin kullanıcı mesajı.
     *
     * @param match Güncel maç bilgisi (durum HT, skor ilk yarı skoru)
     * @param baseline Maç öncesi tahmin (beklenen değerler başlangıç noktasıdır)
     * @param stats İlk yarı istatistikleri; alınamadıysa null
     * @param events Maçın olayları (yalnızca ilk yarınınkiler yazılır)
     * @return Kullanıcı mesajı
     */
    public static String buildUser(MatchSummary match, Map<String, Object> baseline, MatchStatistics stats, List<MatchEvent> events) {
        StringBuilder sb = new StringBuilder();
        line(sb, "Maç: " + match.homeTeam() + " (ev) - " + match.awayTeam() + " (deplasman)");
        line(sb, "Lig: " + match.league() + " (" + match.country() + ")");
        line(sb, "Devre arası skoru: " + orZero(match.homeGoals()) + "-" + orZero(match.awayGoals()));
        line(sb, "");

        line(sb, "Maç öncesi tahmin (tüm maç için beklenen değerler):");
        if (baseline.get("stats") instanceof List<?> list) {
            DecimalFormat format = new DecimalFormat("0.0#", DecimalFormatSymbols.getInstance(Locale.ROOT));
            format.setRoundingMode(RoundingMode.HALF_UP);
            for (Object item : list) {
                if (item instanceof Map<?, ?> stat && stat.get("metric") instanceof String metric && BASELINE_METRICS.contains(metric)
                    && stat.get("expected") instanceof Number expected) {
                    line(sb, "- " + metric + ": " + format.format(expected.doubleValue()));
                }
            }
        }

        if (baseline.get("outcomes") instanceof Map<?, ?> o) {
            line(sb, "- Maç sonucu olasılıkları: ev %" + o.get("home") + ", beraberlik %" + o.get("draw") + ", deplasman %" + o.get("away"));
        }

        line(sb, "");

        if (stats != null && stats.home() != null && stats.away() != null) {
            line(sb, "İlk yarı istatistikleri (ev / deplasman):");
            statLine(sb, "Şut", stats.home().shots(), stats.away().shots());
            statLine(sb, "İsabetli şut", stats.home().shotsOnTarget(), stats.away().shotsOnTarget());
            statLine(sb, "Topa sahip olma %", stats.home().possession(), stats.away().possession());
            statLine(sb, "Korner", stats.home().corners(), stats.away().corners());
            statLine(sb, "Faul", stats.home().fouls(), stats.away().fouls());
            statLine(sb, "Sarı kart", stats.home().yellowCards(), stats.away().yellowCards());
            statLine(sb, "Kırmızı kart", stats.home().redCards(), stats.away().redCards());
            if (stats.home().expectedGoals() != null && stats.away().expectedGoals() != null) {
                line(sb, String.format(Locale.ROOT, "- xG: %.2f / %.2f", stats.home().expectedGoals(), stats.away().expectedGoals()));
            }
        } else {
            line(sb, "İlk yarı istatistikleri alınamadı; skor, olaylar ve maç öncesi tahmine dayan.");
        }

        line(sb, "");

        List<MatchEvent> first = events.stream().filter(e -> e.minute() <= 45).toList();
        if (first.isEmpty()) {
            line(sb, "İlk yarı olayları: önemli olay yok.");
        } else {
            line(sb, "İlk yarı olayları:");
            for (MatchEvent e : first) {
                String team = "home".equals(e.side()) ? match.homeTeam() : match.awayTeam();
                // Değişiklikte giren ve çıkan oyuncu ayrı yazılır (aşağıdaki değişiklik bölümüyle aynı); diğerlerinde olayın oyuncusu.
                String who = EventTypes.SUBSTITUTION.equals(e.type()) || e.player() == null ? "" : " (" + e.player() + ")";
                line(sb, "- " + minute(e) + "' " + team + ": " + eventText(e) + who);
            }
        }

        appendSubstitutions(sb, match, baseline, first);

        return sb.toString();
    }

    /**
     * İlk yarıdaki oyuncu değişiklikleri, takım takım: çıkan => giren, dakika ve çıkan oyuncunun önemi.
     * Önem, maç öncesi tahmindeki takım formunun kilit oyuncularından (keyPlayers) okunur; oyuncu numarasıyla, yoksa adla eşleşir. Değişiklik yoksa bölüm yazılmaz.
     */
    private static void appendSubstitutions(StringBuilder sb, MatchSummary match, Map<String, Object> baseline, List<MatchEvent> first) {
        List<MatchEvent> subs = first.stream().filter(e -> EventTypes.SUBSTITUTION.equals(e.type())).toList();
        if (subs.isEmpty()) {
            return;
        }

        line(sb, "");
        line(sb, "İlk yarıdaki oyuncu değişiklikleri (ikinci yarıya bu kadroyla başlanır):");
        for (String side : List.of("home", "away")) {
            String team = "home".equals(side) ? match.homeTeam() : match.awayTeam();
            List<MatchEvent> teamSubs = subs.stream().filter(e -> side.equals(e.side())).toList();
            if (teamSubs.isEmpty()) {
                continue;
            }

            List<?> keyPlayers = keyPlayers(baseline, team);
            line(sb, "- " + team + ": " + teamSubs.size() + " değişiklik");
            for (MatchEvent e : teamSubs) {
                String forced = e.minute() < 45 ? ", 45. dakikadan önce" : "";
                line(sb, "  - " + minute(e) + "': çıkan " + orUnknown(e.related()) + ", giren " + orUnknown(e.player()) + forced + keyNote(e, keyPlayers));
            }
        }
    }

    /**
     * @param baseline Maç öncesi tahmin
     * @param team Takım adı
     * @return Takımın kilit oyuncuları (absences.form[].keyPlayers); yoksa boş
     */
    private static List<?> keyPlayers(Map<String, Object> baseline, String team) {
        if (baseline.get("absences") instanceof Map<?, ?> absences && absences.get("form") instanceof List<?> form) {
            for (Object row : form) {
                if (row instanceof Map<?, ?> f && team.equals(f.get("team")) && f.get("keyPlayers") instanceof List<?> players) {
                    return players;
                }
            }
        }

        return List.of();
    }

    // Çıkan oyuncu takımın kilit oyuncusuysa kısa not: "; çıkan kilit oyuncu: sezonda 14/16 maçta ilk 11, 6 gol, 2 asist".
    private static String keyNote(MatchEvent e, List<?> keyPlayers) {
        Map<?, ?> key = null;
        if (e.relatedId() != null) {
            key = find(keyPlayers, k -> k.get("playerId") instanceof Number id && id.intValue() == e.relatedId());
        }

        if (key == null && e.related() != null) {
            key = find(keyPlayers, k -> k.get("name") instanceof String name && name.equalsIgnoreCase(e.related()));
        }

        return key == null ? "" : "; çıkan kilit oyuncu: sezonda " + number(key.get("starts")) + "/" + number(key.get("teamMatches")) + " maçta ilk 11, "
            + number(key.get("goals")) + " gol, " + number(key.get("assists")) + " asist";
    }

    private static Map<?, ?> find(List<?> players, Predicate<Map<?, ?>> match) {
        for (Object player : players) {
            if (player instanceof Map<?, ?> p && match.test(p)) {
                return p;
            }
        }

        return null;
    }

    private static String eventText(MatchEvent e) {
        if (e.type() == null) {
            return "";
        }

        String score = e.score() == null ? "" : " (" + e.score() + ")";

        return switch (e.type()) {
            case EventTypes.GOAL -> "gol" + score;
            case EventTypes.PENALTY_GOAL -> "penaltı golü" + score;
            case EventTypes.OWN_GOAL -> "kendi kalesine gol" + score;
            case EventTypes.MISSED_PENALTY -> "kaçan penaltı";
            case EventTypes.YELLOW_CARD -> "sarı kart";
            case EventTypes.SECOND_YELLOW -> "ikinci sarıdan kırmızı kart";
            case EventTypes.RED_CARD -> "kırmızı kart";
            case EventTypes.SUBSTITUTION -> "oyuncu değişikliği (" + orUnknown(e.related()) + " => " + orUnknown(e.player()) + ")";
            case EventTypes.VAR -> "VAR kararı" + (e.detail() == null ? "" : " (" + e.detail() + ")");
            default -> e.type();
        };
    }

    private static void statLine(StringBuilder sb, String label, Integer home, Integer away) {
        if (home != null || away != null) {
            line(sb, "- " + label + ": " + (home == null ? "?" : home) + " / " + (away == null ? "?" : away));
        }
    }

    private static String minute(MatchEvent e) {
        return e.extra() == null ? String.valueOf(e.minute()) : e.minute() + "+" + e.extra();
    }

    private static String number(Object value) {
        return value instanceof Number n ? String.valueOf(n.intValue()) : "?";
    }

    private static String orUnknown(String value) {
        return value == null ? "?" : value;
    }

    private static int orZero(Integer value) {
        return value == null ? 0 : value;
    }

    // V1'deki AppendLine gibi satır sonu "\n" (sunucu Linux).
    private static void line(StringBuilder sb, String text) {
        sb.append(text).append('\n');
    }
}