package com.matchforecast.backendv2.forecasts.engine;

import java.io.IOException;
import java.io.InputStream;
import java.io.UncheckedIOException;
import java.math.RoundingMode;
import java.nio.charset.StandardCharsets;
import java.text.DecimalFormat;
import java.text.DecimalFormatSymbols;
import java.time.Duration;
import java.time.LocalDate;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.time.temporal.ChronoUnit;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.Objects;

import com.matchforecast.backendv2.matches.MatchData.TeamLineup;
import com.matchforecast.backendv2.matches.MatchData.TeamNextMatch;
import com.matchforecast.backendv2.matches.MatchData.TeamRecentMatch;
import com.matchforecast.backendv2.matches.MatchSummary;

/**
 * Tahmin isteğinin metinleri; v1'deki ForecastPrompt ile aynı biçim. Model bahis seçeneği seçmez, yalnızca metriklerin beklenen değerlerini verir.
 * Sistem metni v1'den birebir kopyalanmış kaynak dosyasındadır (prompts/forecast-system.txt); v1'de değişirse oraya da yansıtılmalı.
 * Eksik oyuncular, hakem ve muhtemel 11'ler eksik oyuncu raporundan (AbsenceReport) gelir. V2 henüz hava durumu, hakemin API-Football sicili ve rotasyon bilgisi üretmiyor; bu satırlar v1'in "bilgi yok" durumundaki gibi atlanır, sistem metnindeki kurallar da model bu satırları görmediğinde varsayım yapmamasını söyler.
 */
public final class ForecastPrompt {

    /**
     * Sistem metni.
     */
    public static final String SYSTEM = load("/prompts/forecast-system.txt");

    private static final Locale TR = Locale.forLanguageTag("tr-TR");
    private static final ZoneId ISTANBUL = ZoneId.of("Europe/Istanbul");
    private static final DateTimeFormatter KICKOFF = DateTimeFormatter.ofPattern("dd MMMM yyyy HH:mm", TR);

    private ForecastPrompt() {
    }

    /**
     * Tahmin isteğinin kullanıcı mesajı.
     *
     * @param match Maç (başlama zamanı İstanbul saatinde)
     * @param forms İki takımın form satırları (TeamForms)
     * @param officialLineups Resmi ilk 11'ler; yoksa boş
     * @return Kullanıcı mesajı
     */
    public static String buildUser(MatchSummary match, List<TeamForm> forms, List<TeamLineup> officialLineups) {
        return buildUser(match, forms, officialLineups, null);
    }

    /**
     * Tahmin isteğinin kullanıcı mesajı, eksik oyuncu raporuyla.
     *
     * @param match Maç (başlama zamanı İstanbul saatinde)
     * @param forms İki takımın form satırları (TeamForms)
     * @param officialLineups Resmi ilk 11'ler; yoksa boş (raporun muhtemel 11'leri yazılır)
     * @param absences Eksik oyuncu raporu; null ise "bilgi alınamadı"
     * @return Kullanıcı mesajı
     */
    public static String buildUser(MatchSummary match, List<TeamForm> forms, List<TeamLineup> officialLineups, AbsenceReport absences) {
        StringBuilder sb = new StringBuilder();
        line(sb, "Maç: " + match.homeTeam() + " (ev) - " + match.awayTeam() + " (deplasman)");
        line(sb, "Lig: " + match.league() + " (" + match.country() + ")");
        line(sb, "Başlama: " + match.kickoff().format(KICKOFF));
        if (match.venueName() != null) {
            line(sb, "Stat: " + match.venueName() + (match.venueCity() != null ? " (" + match.venueCity() + ")" : ""));
        }

        line(sb, "");
        appendForm(sb, match, forms);
        appendRest(sb, match, forms);
        appendNextMatch(sb, match, forms);
        appendStage(sb, match, forms);
        appendReferee(sb, absences == null ? null : absences.referee());
        appendAbsences(sb, match, absences);
        appendLineups(sb, match, officialLineups != null && !officialLineups.isEmpty() ? officialLineups
            : absences == null ? null : absences.lineups());
        line(sb, "");
        line(sb, "Bu maç için metriklerin beklenen değerlerini JSON olarak döndür.");

        return sb.toString();
    }

    /*
     * Yalnızca bulunan alanlar yazılır; hiç form verisi yoksa bölüm eklenmez. Ör:
     * "- Galatasaray: son 5 maç (en yeni önce) G G B M G; ligde 2. sıra; iç sahada maç başına 2,3 gol attı, 0,8 yedi (8 maç)."
     */
    private static void appendForm(StringBuilder sb, MatchSummary match, List<TeamForm> forms) {
        List<String> lines = new ArrayList<>();
        for (TeamForm form : forms) {
            String venue = form.team().equals(match.homeTeam()) ? "iç sahada" : "deplasmanda";
            List<String> parts = new ArrayList<>();
            if (form.recent() != null && !form.recent().isEmpty()) {
                parts.add("son " + form.recent().size() + " maç (en yeni önce) "
                    + String.join(", ", form.recent().stream().map(m -> recentLine(m, match.league())).toList()));
            } else if (form.last5() != null) {
                List<String> letters = form.last5().chars().mapToObj(c -> String.valueOf(letter((char) c))).toList();
                parts.add("son " + form.last5().length() + " maç (en yeni önce) " + String.join(" ", letters));
            }

            if (form.leaguePosition() != null) {
                parts.add("ligde " + form.leaguePosition() + ". sıra");
            }

            if (form.venueGoalsFor() != null || form.venueGoalsAgainst() != null) {
                List<String> goals = new ArrayList<>();
                if (form.venueGoalsFor() != null) {
                    goals.add(number(form.venueGoalsFor()) + " gol attı");
                }

                if (form.venueGoalsAgainst() != null) {
                    goals.add(number(form.venueGoalsAgainst()) + " yedi");
                }

                parts.add(venue + " maç başına " + String.join(", ", goals) + (form.venueMatches() != null ? " (" + form.venueMatches() + " maç)" : ""));
            }

            // Kadro değeri yalnızca UEFA maçında: lig içinde sıra ve form daha belirleyici.
            if (form.squadValueEur() != null && isUefaCompetition(match)) {
                parts.add("kadro piyasa değeri " + format("0.#", form.squadValueEur() / 1_000_000d) + " milyon €");
            }

            // Yalnızca dinlenme bilgisi olan takım form satırına girmez.
            if (!parts.isEmpty()) {
                lines.add("- " + form.team() + ": " + String.join("; ", parts) + ".");
            }
        }

        if (lines.isEmpty()) {
            return;
        }

        line(sb, "Form (bu sezon, API-Football):");
        lines.forEach(l -> line(sb, l));
        line(sb, "");
    }

    // Son maçlar listesindeki bir maç, takımın gözünden: "G 3-1 Samsunspor (iç saha)"; turnuva bu maçınkinden farklıysa eklenir.
    private static String recentLine(TeamRecentMatch m, String league) {
        List<String> details = new ArrayList<>();
        if (m.isHome() != null) {
            details.add(m.isHome() ? "iç saha" : "deplasman");
        }

        if (m.competition() != null && !m.competition().isEmpty() && !m.competition().equalsIgnoreCase(league)) {
            details.add(m.competition());
        }

        String text = letter(m.result().charAt(0)) + " " + m.goalsFor() + "-" + m.goalsAgainst() + " " + m.opponent();

        return details.isEmpty() ? text : text + " (" + String.join(", ", details) + ")";
    }

    /*
     * Dinlenme süresi, bu maçın günü ile takımın son resmi maçının günü arasındaki fark (kodda hesaplanır). Ör:
     * "Dinlenme (son resmi maçtan bu maça): Galatasaray 3 gün (önceki maç: UEFA Avrupa Ligi); Fenerbahce 7 gün."
     */
    private static void appendRest(StringBuilder sb, MatchSummary match, List<TeamForm> forms) {
        LocalDate matchDay = matchDay(match);
        List<String> parts = new ArrayList<>();
        for (TeamForm form : forms) {
            if (form.lastMatchDate() == null || !form.lastMatchDate().isBefore(matchDay)) {
                continue;
            }

            long days = ChronoUnit.DAYS.between(form.lastMatchDate(), matchDay);
            String competition = form.lastMatchCompetition();
            parts.add(competition == null || competition.isBlank()
                ? form.team() + " " + days + " gün"
                : form.team() + " " + days + " gün (önceki maç: " + competition.strip() + ")");
        }

        if (parts.isEmpty()) {
            return;
        }

        line(sb, "Dinlenme (son resmi maçtan bu maça): " + String.join("; ", parts) + ".");
        line(sb, "");
    }

    /*
     * Sonraki maç (maçın önceliği). Ör: "Sonraki maç (bu maçtan sonra): Sunderland 3 gün sonra Premier League, rakip Newcastle (deplasman)."
     * V1'deki rotasyon satırı oyuncu sezon istatistiği gerektirdiği için henüz yazılmıyor.
     */
    private static void appendNextMatch(StringBuilder sb, MatchSummary match, List<TeamForm> forms) {
        LocalDate matchDay = matchDay(match);
        List<String> next = new ArrayList<>();
        for (TeamForm form : forms) {
            TeamNextMatch n = form.nextMatch();
            if (n == null) {
                continue;
            }

            long days = ChronoUnit.DAYS.between(matchDay, n.kickoff().atZoneSameInstant(ISTANBUL).toLocalDate());
            String against = n.opponent() == null ? ""
                : ", rakip " + n.opponent() + (n.isHome() == null ? "" : n.isHome() ? " (iç saha)" : " (deplasman)");
            next.add(form.team() + " " + days + " gün sonra " + n.competition().strip() + against);
        }

        if (next.isEmpty()) {
            return;
        }

        line(sb, "Sonraki maç (bu maçtan sonra): " + String.join("; ", next) + ".");
        line(sb, "");
    }

    /*
     * Turnuva aşaması, eleme turunda ilk maç ve puan durumundaki hedefler (motivasyon). Ör:
     * "Önceki karşılaşma (aynı turnuva, ilk maç, 7 gün önce): Beşiktaş 2-1 Bayer Leverkusen."
     * "- Galatasaray: 15 maçta 38 puan; lider; küme düşme bölgesinin 21 puan üstünde; tablodaki bölge: Promotion - Champions League."
     */
    private static void appendStage(StringBuilder sb, MatchSummary match, List<TeamForm> forms) {
        List<String> lines = new ArrayList<>();
        if (match.round() != null && !match.round().isEmpty()) {
            lines.add("Turnuva aşaması: " + match.round() + ".");
        }

        TeamRecentMatch leg = forms.stream()
            .filter(f -> f.team().equals(match.homeTeam()))
            .findFirst()
            .map(TeamForm::previousMeeting)
            .orElse(null);
        if (leg != null && leg.goalsFor() != null && leg.goalsAgainst() != null) {
            long days = Duration.between(leg.kickoff(), match.kickoff()).toDays();
            String played = Boolean.FALSE.equals(leg.isHome())
                ? match.awayTeam() + " " + leg.goalsAgainst() + "-" + leg.goalsFor() + " " + match.homeTeam()
                : match.homeTeam() + " " + leg.goalsFor() + "-" + leg.goalsAgainst() + " " + match.awayTeam();
            lines.add("Önceki karşılaşma (aynı turnuva, ilk maç, " + days + " gün önce): " + played + ".");
        }

        List<String> goals = forms.stream().filter(f -> f.points() != null).map(f -> {
            List<String> parts = new ArrayList<>();
            parts.add(f.played() + " maçta " + f.points() + " puan");
            if (f.pointsToLeader() != null) {
                parts.add(f.pointsToLeader() == 0 ? "lider" : "lidere " + f.pointsToLeader() + " puan geride");
            }

            if (f.relegationMargin() != null) {
                parts.add(f.relegationMargin() >= 0
                    ? "küme düşme bölgesinin " + f.relegationMargin() + " puan üstünde"
                    : "küme düşme bölgesinde, güvenli sıranın " + (-f.relegationMargin()) + " puan gerisinde");
            }

            if (f.zone() != null) {
                parts.add("tablodaki bölge: " + f.zone());
            }

            return "- " + f.team() + ": " + String.join("; ", parts) + ".";
        }).toList();

        if (lines.isEmpty() && goals.isEmpty()) {
            return;
        }

        lines.forEach(l -> line(sb, l));
        if (!goals.isEmpty()) {
            line(sb, "Puan durumu ve hedefler (API-Football):");
            goals.forEach(l -> line(sb, l));
        }

        line(sb, "");
    }

    /*
     * Yalnızca hakemin istatistiği veya tarzı bulunduysa yazılır; yalnızca ad biliniyorsa yazılmaz (model adı görünce kendi bilgisiyle varsayım yapmasın). Ör:
     * "Hakem: Halil Umut Meler — maç başına 4,8 sarı, 0,2 kırmızı, 0,3 penaltı (12 maç). Tarz: Sert müdahaleye hızlı kart gösterir."
     */
    private static void appendReferee(StringBuilder sb, AbsenceReport.RefereeInfo r) {
        String style = r == null || r.style() == null ? null : r.style().tr();
        boolean hasStyle = style != null && !style.isBlank();
        if (r == null || (r.yellowPerMatch() == null && r.redPerMatch() == null && r.penaltiesPerMatch() == null && r.foulsPerMatch() == null
            && !hasStyle)) {
            return;
        }

        List<String> stats = new ArrayList<>();
        if (r.yellowPerMatch() != null) {
            stats.add(number(r.yellowPerMatch()) + " sarı");
        }

        if (r.redPerMatch() != null) {
            stats.add(number(r.redPerMatch()) + " kırmızı");
        }

        if (r.penaltiesPerMatch() != null) {
            stats.add(number(r.penaltiesPerMatch()) + " penaltı");
        }

        if (r.foulsPerMatch() != null) {
            stats.add(number(r.foulsPerMatch()) + " faul");
        }

        StringBuilder text = new StringBuilder("Hakem: " + r.name());
        if (!stats.isEmpty()) {
            text.append(" — maç başına ").append(String.join(", ", stats)).append(r.matches() != null ? " (" + r.matches() + " maç)" : "");
        }

        text.append('.');
        if (hasStyle) {
            text.append(" Tarz: ").append(stripTrailingDots(style.strip())).append('.');
        }

        line(sb, text.toString());
        line(sb, "");
    }

    // Durum satırı ve takım başına eksikler: "- Galatasaray: M. Icardi (forvet, sakat, Diz sakatlığı); ..."
    private static void appendAbsences(StringBuilder sb, MatchSummary match, AbsenceReport absences) {
        String state = absences == null ? null : absences.state();
        if (AbsenceReport.PENDING.equals(state)) {
            line(sb, "Eksik oyuncular: henüz netleşmedi (maç günü açıklanır).");

            return;
        } else if (AbsenceReport.READY.equals(state)) {
            line(sb, "Eksik oyuncular (maç günü resmi açıklamalar):");
        } else if (AbsenceReport.PRELIMINARY.equals(state)) {
            line(sb, "Eksik oyuncular (ön bilgi: şu ana kadar açıklananlar; maç günü kesinleşir):");
        } else {
            line(sb, "Eksik oyuncular: bilgi alınamadı.");

            return;
        }

        List<AbsenceReport.TeamAbsence> all = absences.players() == null ? List.of() : absences.players();
        for (String team : List.of(match.homeTeam(), match.awayTeam())) {
            List<String> players = all.stream().filter(p -> team.equals(p.team())).map(ForecastPrompt::describe).toList();
            line(sb, "- " + team + ": " + (players.isEmpty() ? "açıklanan eksik yok" : String.join("; ", players)));
        }
    }

    // "M. Icardi (forvet, sakat, Diz sakatlığı)"; mevki kadrodan eşleştiyse yazılır.
    private static String describe(AbsenceReport.TeamAbsence p) {
        String status;
        if (AbsenceReport.TeamAbsence.SUSPENDED.equals(p.status())) {
            status = "cezalı";
        } else if (AbsenceReport.TeamAbsence.NOT_IN_SQUAD.equals(p.status())) {
            status = "kadroda yok";
        } else if (AbsenceReport.TeamAbsence.INJURED.equals(p.status())) {
            status = "sakat";
        } else {
            status = "şüpheli";
        }

        String position = p.position() == null ? "" : switch (p.position()) {
            case "Goalkeeper" -> "kaleci, ";
            case "Defender" -> "defans, ";
            case "Midfielder" -> "orta saha, ";
            case "Attacker" -> "forvet, ";
            default -> "";
        };
        String reason = p.reason() == null ? null : p.reason().tr();

        return reason == null || reason.isBlank()
            ? p.player() + " (" + position + status + ")"
            : p.player() + " (" + position + status + ", " + reason + ")";
    }

    private static String stripTrailingDots(String text) {
        int end = text.length();
        while (end > 0 && text.charAt(end - 1) == '.') {
            end--;
        }

        return text.substring(0, end);
    }

    // İlk 11: "- Galatasaray (resmi, 4-2-3-1): Muslera, ..."; hiç 11 yoksa satır eklenmez, yalnızca bir takımınki varsa o yazılır.
    private static void appendLineups(StringBuilder sb, MatchSummary match, List<TeamLineup> lineups) {
        if (lineups == null || lineups.isEmpty()) {
            return;
        }

        List<String> lines = new ArrayList<>();
        for (String team : List.of(match.homeTeam(), match.awayTeam())) {
            lineups.stream().filter(l -> l.team().equals(team)).findFirst().ifPresent(l -> lines.add(
                "- " + l.team() + " (" + (TeamLineup.OFFICIAL.equals(l.kind()) ? "resmi" : "muhtemel")
                    + (l.formation() != null ? ", " + l.formation() : "") + "): "
                    + String.join(", ", l.players().stream().map(p -> p.name()).toList())));
        }

        if (lines.isEmpty()) {
            return;
        }

        line(sb, "İlk 11:");
        lines.forEach(l -> line(sb, l));
    }

    /**
     * Turnuva UEFA turnuvası mı (kadro değeri yalnızca bunlarda isteme girer).
     *
     * @param match Maç
     * @return Lig adında "UEFA" geçiyorsa true
     */
    static boolean isUefaCompetition(MatchSummary match) {
        return match.league() != null && match.league().toUpperCase(Locale.ROOT).contains("UEFA");
    }

    private static char letter(char result) {
        if (result == 'W') {
            return 'G';
        } else if (result == 'D') {
            return 'B';
        }

        return 'M';
    }

    private static LocalDate matchDay(MatchSummary match) {
        return match.kickoff().atZoneSameInstant(ISTANBUL).toLocalDate();
    }

    private static String number(double value) {
        return format("0.0#", value);
    }

    // .NET biçimlendirmesi yarımda sıfırdan uzağa yuvarlar.
    private static String format(String pattern, double value) {
        DecimalFormat format = new DecimalFormat(pattern, DecimalFormatSymbols.getInstance(TR));
        format.setRoundingMode(RoundingMode.HALF_UP);

        return format.format(value);
    }

    // V1 Linux'ta çalıştığı için satır sonu "\n".
    private static void line(StringBuilder sb, String text) {
        sb.append(text).append('\n');
    }

    private static String load(String resource) {
        try (InputStream stream = ForecastPrompt.class.getResourceAsStream(resource)) {
            Objects.requireNonNull(stream, "Resource " + resource + " not found.");

            return new String(stream.readAllBytes(), StandardCharsets.UTF_8);
        } catch (IOException ex) {
            throw new UncheckedIOException(ex);
        }
    }
}