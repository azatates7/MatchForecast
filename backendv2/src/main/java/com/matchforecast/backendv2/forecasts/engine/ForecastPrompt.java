package com.matchforecast.backendv2.forecasts.engine;

import java.io.IOException;
import java.io.InputStream;
import java.io.UncheckedIOException;
import java.math.BigDecimal;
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

import com.matchforecast.backendv2.matches.RecentForms;
import com.matchforecast.backendv2.models.common.forecast.AbsenceReport;
import com.matchforecast.backendv2.models.common.forecast.RefereeInfo;
import com.matchforecast.backendv2.models.common.forecast.TeamAbsence;
import com.matchforecast.backendv2.models.common.forecast.TeamForm;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import com.matchforecast.backendv2.models.common.match.MatchWeather;
import com.matchforecast.backendv2.models.common.match.RefereeCategoryStats;
import com.matchforecast.backendv2.models.common.match.RefereeRecord;
import com.matchforecast.backendv2.models.common.match.TeamLineup;
import com.matchforecast.backendv2.models.common.match.TeamNextMatch;
import com.matchforecast.backendv2.models.common.match.TeamRecentMatch;
import com.matchforecast.backendv2.referees.RefereeRecords;

/**
 * Tahmin isteğinin metinleri; v1'deki ForecastPrompt ile aynı biçim. Model bahis seçeneği seçmez, yalnızca metriklerin beklenen değerlerini verir.
 * Sistem metni v1'den birebir kopyalanmış kaynak dosyasındadır (prompts/forecast-system.txt); v1'de değişirse oraya da yansıtılmalı.
 * Eksik oyuncular, hakem ve muhtemel 11'ler eksik oyuncu raporundan (AbsenceReport) gelir. Bulunamayan bilginin satırı yazılmaz; sistem metnindeki kurallar model bu satırları görmediğinde varsayım yapmamasını söyler.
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

    // Az maçlık türde oran yanıltıcı olabilir; modele not edilir.
    private static final int REFEREE_SMALL_SAMPLE = 3;

    /**
     * Koddan hesaplanan ek bilgiler; bulunamayan alan null'dır ve satırı yazılmaz.
     *
     * @param weather Başlama saatindeki hava
     * @param refereeRecord Hakemin bu sezonki maç türüne göre özeti
     * @param goalBaseline Veriden hesaplanan beklenti
     * @param maxDeviation Modelin gol beklentisinin bu değerden en fazla sapma oranı (0,2 = %20)
     * @param statsDeviation İlk yarı golü, korner ve sarı kart için en fazla sapma oranı
     * @param notes Küçük etkiler (MatchNotes); boşsa yazılmaz
     */
    public record Context(MatchWeather weather, RefereeRecord refereeRecord, GoalBaseline goalBaseline, double maxDeviation, double statsDeviation,
                          List<String> notes) {

        public static final Context EMPTY = new Context(null, null, null, 0, 0, List.of());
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
        return buildUser(match, forms, officialLineups, null, Context.EMPTY);
    }

    /**
     * Tahmin isteğinin kullanıcı mesajı, eksik oyuncu raporuyla.
     *
     * @param match Maç (başlama zamanı İstanbul saatinde)
     * @param forms İki takımın form satırları (TeamForms)
     * @param officialLineups Resmi ilk 11'ler; yoksa boş (raporun muhtemel 11'leri yazılır)
     * @param absences Eksik oyuncu raporu; null ise "bilgi alınamadı"
     * @param context Hava, hakem özeti ve gol beklentisi
     * @return Kullanıcı mesajı
     */
    public static String buildUser(MatchSummary match, List<TeamForm> forms, List<TeamLineup> officialLineups, AbsenceReport absences,
                                   Context context) {
        StringBuilder sb = new StringBuilder();
        line(sb, "Maç: " + match.homeTeam() + " (ev) - " + match.awayTeam() + " (deplasman)");
        line(sb, "Lig: " + match.league() + " (" + match.country() + ")");
        line(sb, "Başlama: " + match.kickoff().format(KICKOFF));
        if (match.venueName() != null) {
            line(sb, "Stat: " + match.venueName() + (match.venueCity() != null ? " (" + match.venueCity() + ")" : ""));
        }

        appendWeather(sb, context.weather());
        appendOwnLeagues(sb, match, forms);
        line(sb, "");
        appendForm(sb, match, forms);
        appendGoalBaseline(sb, match, context.goalBaseline(), context.maxDeviation(), context.statsDeviation());
        appendRest(sb, match, forms);
        appendPriority(sb, match, forms);
        appendStage(sb, match, forms);
        appendReferee(sb, absences == null ? null : absences.referee());
        appendRefereeRecord(sb, context.refereeRecord());
        appendAbsences(sb, match, absences);
        appendLineups(sb, match, officialLineups != null && !officialLineups.isEmpty() ? officialLineups
            : absences == null ? null : absences.lineups());
        if (!context.notes().isEmpty()) {
            line(sb, "Ek bilgiler:");
            context.notes().forEach(note -> line(sb, "- " + note));
        }

        line(sb, "");
        line(sb, "Bu maç için metriklerin beklenen değerlerini JSON olarak döndür.");

        return sb.toString();
    }

    /*
     * Ör: "Hava (başlama saatinde): 6 °C, yağış 5,2 mm/sa, rüzgâr 28 km/sa (hamle 45); zorlu koşul: yoğun yağmur." Zorlu koşul yoksa satır "zorlu koşul yok" ile biter; model bu durumda havayı etkisiz sayar.
     */
    private static void appendWeather(StringBuilder sb, MatchWeather weather) {
        if (weather == null) {
            return;
        }

        List<String> names = weather.conditions().stream().map(condition -> switch (condition) {
            case MatchWeather.HEAVY_RAIN -> "yoğun yağmur";
            case MatchWeather.SNOW -> "kar";
            case MatchWeather.STORM -> "fırtına";
            case MatchWeather.WIND -> "sert rüzgâr";
            case MatchWeather.HEAT -> "aşırı sıcak";
            case MatchWeather.COLD -> "aşırı soğuk";
            default -> condition;
        }).toList();
        line(sb, "Hava (başlama saatinde): " + format("0.#", weather.temperature()) + " °C, yağış " + format("0.#", weather.precipitation())
            + " mm/sa, rüzgâr " + format("0", weather.windSpeed()) + " km/sa"
            + (weather.windGusts() != null ? " (hamle " + format("0", weather.windGusts()) + ")" : "")
            + (names.isEmpty() ? "; zorlu koşul yok." : "; zorlu koşul: " + String.join(", ", names) + "."));
    }

    /*
     * Ör: "Veriye dayalı gol beklentisi (son iki sezonun maçları, son maçlar ağır, xG dahil, rakip gücü dahil; lig ortalaması ev 1,52, deplasman 1,18 gol, 424 maç): Galatasaray 1,85, Kasımpaşa 0,92. En fazla %20 sapabilir."
     * "Veriye dayalı diğer beklentiler (iki takımın toplamı): ilk yarı golü 1,25, korner 9,8, sarı kart 4,6. En fazla %25 sapabilir."
     */
    private static void appendGoalBaseline(StringBuilder sb, MatchSummary match, GoalBaseline baseline, double maxDeviation, double statsDeviation) {
        if (baseline == null) {
            return;
        }

        String source = switch (baseline.source()) {
            case GoalBaseline.SEASON -> "son iki sezonun maçları, son maçlar ağır" + (baseline.usesXg() ? ", xG dahil" : "") + ", rakip gücü dahil";
            case GoalBaseline.CUP -> "takımların kendi ligindeki gücü (Elo) ve lig farkı";
            default -> "bu sezonun iç saha / deplasman ortalamaları";
        };
        String league = GoalBaseline.CUP.equals(baseline.source()) ? "" : "; lig ortalaması ev " + format("0.00", baseline.leagueHome())
            + ", deplasman " + format("0.00", baseline.leagueAway()) + " gol, " + baseline.leagueMatches() + " maç";
        String elo = baseline.homeElo() == null || baseline.awayElo() == null ? "" : " Güç puanı (Elo): " + match.homeTeam() + " " + baseline.homeElo()
            + ", " + match.awayTeam() + " " + baseline.awayElo() + ".";
        List<String> applied = new ArrayList<>(baseline.absencesApplied() ? List.of("eksiklerin ve ilk 11'in payı dahil") : List.of());
        applied.addAll(baseline.adjustments());
        line(sb, "Veriye dayalı gol beklentisi (" + source + league + "): " + match.homeTeam() + " " + format("0.00", baseline.home()) + ", "
            + match.awayTeam() + " " + format("0.00", baseline.away()) + (applied.isEmpty() ? "" : " (" + String.join("; ", applied) + ")")
            + ". En fazla %" + percent(maxDeviation) + " sapabilir." + elo);

        List<String> others = new ArrayList<>();
        if (baseline.firstHalf() != null) {
            others.add("ilk yarı golü " + format("0.00", baseline.firstHalf()));
        }

        if (baseline.corners() != null) {
            others.add("korner " + format("0.0", baseline.corners()));
        }

        if (baseline.yellowCards() != null) {
            others.add("sarı kart " + format("0.0", baseline.yellowCards()));
        }

        if (!others.isEmpty()) {
            line(sb, "Veriye dayalı diğer beklentiler (iki takımın toplamı): " + String.join(", ", others) + ". En fazla %" + percent(statsDeviation)
                + " sapabilir.");
        }
    }

    private static long percent(double ratio) {
        return (long) Math.rint(Math.max(0, Math.min(1, ratio)) * 100);
    }

    /*
     * Kupa ve Avrupa maçında takımların bu sezonki ligi, son lig maçlarından. Modelin eski bilgisiyle lige yeni çıkan takımı alt ligde sanmasını önler.
     * Lig maçında ya da takımın bu sezon lig maçı bilinmiyorsa yazılmaz. Ör:
     * "Takımların kendi ligi (bu sezon): Göztepe Süper Lig; Çorum FK Süper Lig. Aynı ligdeler."
     */
    private static void appendOwnLeagues(StringBuilder sb, MatchSummary match, List<TeamForm> forms) {
        List<String> names = new ArrayList<>();
        List<Integer> leagues = new ArrayList<>();
        for (TeamForm form : forms) {
            TeamRecentMatch last = form.recent() == null ? null : RecentForms.lastLeagueMatch(form.recent(), match.kickoff());
            if (last != null && last.season().equals(match.season()) && last.competition() != null && !last.competition().isEmpty()) {
                names.add(form.team() + " " + last.competition());
                leagues.add(last.leagueId());
            }
        }
        if (names.isEmpty() || leagues.contains(match.leagueId())) {
            return;
        }

        boolean same = leagues.size() == 2 && leagues.get(0).equals(leagues.get(1));
        line(sb, "Takımların kendi ligi (bu sezon): " + String.join("; ", names) + "." + (same ? " Aynı ligdeler." : ""));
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

            if (form.xgFor() != null && form.xgAgainst() != null && form.xgMatches() != null) {
                parts.add("son " + form.xgMatches() + " maçta maç başına xG " + number(form.xgFor()) + " üretti, " + number(form.xgAgainst()) + " verdi");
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
     * Sonraki maç (maçın önceliği) ve rotasyon (resmi 11'de olmayan düzenli oyuncular), kodda hesaplanır; bilgisi olmayan takım yazılmaz. Ör:
     * "Sonraki maç (bu maçtan sonra): Sunderland 3 gün sonra Premier League, rakip Newcastle (deplasman)."
     * "Rotasyon (resmi 11'de olmayan düzenli ilk 11 oyuncuları; sakat ya da cezalı değil): Sunderland 6 oyuncu (Roefs, Xhaka, ...); AC Milan yok."
     */
    private static void appendPriority(StringBuilder sb, MatchSummary match, List<TeamForm> forms) {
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

        List<String> rotation = new ArrayList<>();
        for (TeamForm form : forms) {
            List<String> rested = form.restedRegulars();
            if (rested != null) {
                rotation.add(form.team() + (rested.isEmpty() ? " yok" : " " + rested.size() + " oyuncu (" + String.join(", ", rested) + ")"));
            }
        }

        if (!next.isEmpty()) {
            line(sb, "Sonraki maç (bu maçtan sonra): " + String.join("; ", next) + ".");
        }

        if (!rotation.isEmpty()) {
            line(sb, "Rotasyon (resmi 11'de olmayan düzenli ilk 11 oyuncuları; sakat ya da cezalı değil): " + String.join("; ", rotation) + ".");
        }

        if (!next.isEmpty() || !rotation.isEmpty()) {
            line(sb, "");
        }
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
    private static void appendReferee(StringBuilder sb, RefereeInfo r) {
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

    /*
     * Hakemin bu sezonki maçları (API-Football) ve bu maçın türündeki tutumu. Ör:
     * "Hakemin bu sezonki maçları (Süper Lig): 11 maç; maç başına 2,7 gol, 4,2 sarı, 0,18 kırmızı, 0,36 penaltı."
     * "Bu maç güçlü – zayıf takım maçı. Hakemin bu türdeki 5 maçında üst takım (daha güçlü ya da puan durumunda yukarıdaki): 4 galibiyet, 1 beraberlik, 0 mağlubiyet; ..."
     */
    private static void appendRefereeRecord(StringBuilder sb, RefereeRecord record) {
        RefereeCategoryStats all = record == null ? null : category(record, RefereeRecords.ALL);
        if (all == null) {
            return;
        }

        List<String> perMatch = new ArrayList<>();
        if (all.goalsPerMatch() != null) {
            perMatch.add(numberOrUnknown(all.goalsPerMatch()) + " gol");
        }

        if (all.yellowPerMatch() != null) {
            perMatch.add(numberOrUnknown(all.yellowPerMatch()) + " sarı, " + numberOrUnknown(all.redPerMatch()) + " kırmızı, "
                + numberOrUnknown(all.penaltiesPerMatch()) + " penaltı");
        }

        line(sb, "Hakemin bu sezonki maçları (" + record.league() + "): " + all.matches() + " maç"
            + (perMatch.isEmpty() ? "." : "; maç başına " + String.join(", ", perMatch) + "."));

        String label = categoryLabel(record.matchCategory());
        RefereeCategoryStats same = label == null ? null : category(record, record.matchCategory());
        if (same != null) {
            StringBuilder text = new StringBuilder("Bu maç " + label + ". Hakemin bu türdeki " + same.matches()
                + " maçında üst takım (daha güçlü ya da puan durumunda yukarıdaki): " + same.strongerWins() + " galibiyet, " + same.strongerDraws()
                + " beraberlik, " + same.strongerLosses() + " mağlubiyet");
            if (same.strongerYellowPerMatch() != null) {
                text.append("; maç başı sarı kart üst takım ").append(numberOrUnknown(same.strongerYellowPerMatch())).append(" – alt takım ")
                    .append(numberOrUnknown(same.weakerYellowPerMatch()));
            }

            if (same.strongerPenalties() != null) {
                text.append("; penaltı üst takım ").append(same.strongerPenalties()).append(" – alt takım ")
                    .append(same.weakerPenalties() == null ? "" : same.weakerPenalties());
            }

            text.append(same.matches() < REFEREE_SMALL_SAMPLE ? " (az örnek, ağırlığı düşük tut)." : ".");
            line(sb, text.toString());
        }

        line(sb, "");
    }

    private static RefereeCategoryStats category(RefereeRecord record, String category) {
        return record.categories().stream().filter(c -> c.category().equals(category)).findFirst().orElse(null);
    }

    private static String categoryLabel(String category) {
        if (category == null) {
            return null;
        }

        return switch (category) {
            case RefereeRecords.BIG_MATCH -> "büyük maç (iki güçlü takım)";
            case RefereeRecords.STRONG_VS_AVERAGE -> "güçlü – orta takım maçı";
            case RefereeRecords.STRONG_VS_WEAK -> "güçlü – zayıf takım maçı";
            case RefereeRecords.AVERAGE_VS_AVERAGE -> "iki orta takımın maçı";
            case RefereeRecords.AVERAGE_VS_WEAK -> "orta – zayıf takım maçı";
            case RefereeRecords.WEAK_VS_WEAK -> "iki zayıf takımın maçı";
            default -> null;
        };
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

        List<TeamAbsence> all = absences.players() == null ? List.of() : absences.players();
        for (String team : List.of(match.homeTeam(), match.awayTeam())) {
            List<String> players = all.stream().filter(p -> team.equals(p.team())).map(ForecastPrompt::describe).toList();
            line(sb, "- " + team + ": " + (players.isEmpty() ? "açıklanan eksik yok" : String.join("; ", players)));
        }
    }

    // "M. Icardi (forvet, sakat, Diz sakatlığı)"; mevki kadrodan eşleştiyse yazılır.
    private static String describe(TeamAbsence p) {
        String status;
        if (TeamAbsence.SUSPENDED.equals(p.status())) {
            status = "cezalı";
        } else if (TeamAbsence.NOT_IN_SQUAD.equals(p.status())) {
            status = "kadroda yok";
        } else if (TeamAbsence.INJURED.equals(p.status())) {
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
        List<String> shares = new ArrayList<>();
        if (p.contributionShare() != null) {
            shares.add("gol ve asist payı %" + percent(p.contributionShare()));
        }

        if (p.minutesShare() != null) {
            shares.add("süre payı %" + percent(p.minutesShare()));
        }

        String reason = p.reason() == null || p.reason().tr() == null || p.reason().tr().isBlank() ? "" : ", " + p.reason().tr();

        return p.player() + " (" + position + status + reason + (shares.isEmpty() ? "" : "; " + String.join(", ", shares)) + ")";
    }

    private static String stripTrailingDots(String text) {
        int end = text.length();
        while (end > 0 && text.charAt(end - 1) == '.') {
            end--;
        }

        return text.substring(0, end);
    }

    // İlk 11: "- Galatasaray (resmi, 4-2-3-1): Muslera, ..."; hiç 11 yoksa satır eklenmez, yalnızca bir takımınki varsa o yazılır.
    // Resmi kadroda yedekler biliniyorsa takımın altına "  Yedekler: ..." satırı eklenir (maç kadrosu = ilk 11 + yedekler).
    private static void appendLineups(StringBuilder sb, MatchSummary match, List<TeamLineup> lineups) {
        if (lineups == null || lineups.isEmpty()) {
            return;
        }

        List<String> lines = new ArrayList<>();
        for (String team : List.of(match.homeTeam(), match.awayTeam())) {
            lineups.stream().filter(l -> l.team().equals(team)).findFirst().ifPresent(l -> lines.add(
                "- " + l.team() + " (" + (TeamLineup.OFFICIAL.equals(l.kind()) ? "resmi" : "muhtemel")
                    + (l.formation() != null ? ", " + l.formation() : "") + "): "
                    + String.join(", ", l.players().stream().map(p -> p.name()).toList())
                    + (TeamLineup.OFFICIAL.equals(l.kind()) && l.substitutes() != null && !l.substitutes().isEmpty()
                        ? "\n  Yedekler: " + String.join(", ", l.substitutes().stream().map(p -> p.name()).toList()) : "")));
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

    private static String numberOrUnknown(Double value) {
        return value == null ? "?" : number(value);
    }

    // .NET biçimlendirmesi sayının ondalık yazımından hareket eder ve yarımda sıfırdan uzağa yuvarlar.
    private static String format(String pattern, double value) {
        DecimalFormat format = new DecimalFormat(pattern, DecimalFormatSymbols.getInstance(TR));
        format.setRoundingMode(RoundingMode.HALF_UP);

        return format.format(BigDecimal.valueOf(value));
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