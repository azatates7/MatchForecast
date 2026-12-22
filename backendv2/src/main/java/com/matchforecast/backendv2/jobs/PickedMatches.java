package com.matchforecast.backendv2.jobs;

import java.time.LocalDate;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.function.Function;
import java.util.stream.Collectors;

import com.matchforecast.backendv2.matches.GuestLeague;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.models.common.match.MatchSummary;

/**
 * "Günün popüler maçları": gece analizinin o gün seçtiği maçlar, bugünkü kurallarla süzülmüş; v1'deki MatchesController.PickedAsync.
 * - Kayıtlı seçim bugünkü kurallarla süzülür (isEligible): listeden çıkarılan lig ya da popüler takımın maçı düşer. Günün listesinde olmayan (bitip listeden çıkmış) maç bilinmediği için kalır (misafirde düşer).
 * - Gece yarısını geçip süren dünkü uygun maçlar başa eklenir.
 * - Günün kontenjansız maçları (Süper Lig, Türkiye Kupası, popüler takımlar) seçimde olmasa da sona eklenir.
 * - popularTeamFixtures: popüler takımın oynadığı maçlar (öne çıkan kartlarda öncelikli).
 */
public final class PickedMatches {

    private PickedMatches() {
    }

    /**
     * @param ids Maç numaraları
     * @param popularTeamFixtures Popüler takımın oynadığı maçlar
     */
    public record Picked(List<Integer> ids, Set<Integer> popularTeamFixtures) {
    }

    /**
     * @param saved Gece işinin kayıtlı seçimi
     * @param matches Günün listesi (üyede dünden süren maçlar dahil)
     * @param day Gün (İstanbul)
     * @param popularTeams Popüler takımlar
     * @param guest Misafir mi
     * @param guestLeague Misafirin ligi (üyede kullanılmaz)
     * @return Seçim
     */
    public static Picked pick(List<Integer> saved, List<MatchSummary> matches, LocalDate day, Set<Integer> popularTeams, boolean guest,
                              GuestLeague guestLeague) {
        Map<Integer, MatchSummary> byId = matches.stream().collect(Collectors.toMap(MatchSummary::id, Function.identity(), (a, b) -> a));
        LinkedHashSet<Integer> eligible = new LinkedHashSet<>();
        for (Integer id : saved) {
            MatchSummary match = byId.get(id);
            boolean keep = match == null
                ? !guest
                : DailyForecastTargets.isEligible(match, popularTeams) && (!guest || guestLeague.contains(match));
            if (keep) {
                eligible.add(id);
            }
        }

        // Gece yarısını geçip süren dünkü uygun maçlar başa (misafirin listesinde dünkü maç yok).
        List<Integer> carried = matches.stream()
            .filter(match -> localDate(match).isBefore(day) && DailyForecastTargets.isEligible(match, popularTeams) && !eligible.contains(match.id()))
            .map(MatchSummary::id)
            .toList();
        List<Integer> ordered = new ArrayList<>(carried);
        ordered.addAll(eligible);

        // Kontenjansız maçlar seçimde olmasa da eklenir: başlamış / bitmiş ya da tahmini üretilememiş bu maçlar listeden düşmesin.
        matches.stream()
            .filter(match -> localDate(match).equals(day) && DailyForecastTargets.isDomestic(match, popularTeams))
            .sorted(Comparator.comparing(MatchSummary::kickoff))
            .filter(match -> (!guest || guestLeague.contains(match)) && !ordered.contains(match.id()))
            .forEach(match -> ordered.add(match.id()));

        Set<Integer> popular = ordered.stream()
            .filter(id -> byId.containsKey(id) && DailyForecastTargets.hasPopularTeam(byId.get(id), popularTeams))
            .collect(Collectors.toSet());

        return new Picked(List.copyOf(ordered), popular);
    }

    private static LocalDate localDate(MatchSummary match) {
        return match.kickoff().atZoneSameInstant(MatchProvider.ISTANBUL).toLocalDate();
    }
}