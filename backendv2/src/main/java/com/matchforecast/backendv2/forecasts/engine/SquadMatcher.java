package com.matchforecast.backendv2.forecasts.engine;

import java.text.Normalizer;
import java.util.Arrays;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.AbsenceReport.TeamAbsence;
import com.matchforecast.backendv2.matches.MatchData.LineupPlayer;

/**
 * Oyuncuyu adıyla maç kadrosundaki oyuncuya bağlar; v1'deki SquadMatcher'ın ada göre eşleştirmesi.
 * 1. Aksan ve büyük / küçük harf yok sayılır; tam ad eşitse o oyuncu.
 * 2. Değilse soyadı (son parça) aynı olanlar; birden fazlaysa adın baş harfi de tutmalı ("Mauro Icardi" ~ "M. Icardi").
 * 3. Tek adla anılan oyuncu ("Gabriel Sara" => kadroda "Sara"): adın bir parçası kadrodaki tek parçalı ada (en az 4 harf) eşitse.
 * Tek aday kalmazsa eşleştirme yapılmaz.
 */
public final class SquadMatcher {

    private static final int MIN_SINGLE_NAME_LENGTH = 4;

    private SquadMatcher() {
    }

    /**
     * @param player Aranan oyuncunun adı
     * @param squad Kadro
     * @return Eşleşen oyuncu; yoksa ya da belirsizse null
     */
    public static LineupPlayer find(String player, List<LineupPlayer> squad) {
        String[] name = tokens(player);
        if (squad.isEmpty() || name.length == 0) {
            return null;
        }

        List<LineupPlayer> exact = squad.stream().filter(p -> Arrays.equals(tokens(p.name()), name)).toList();
        if (exact.size() == 1) {
            return exact.get(0);
        }

        String surname = name[name.length - 1];
        List<LineupPlayer> candidates = squad.stream().filter(p -> {
            String[] other = tokens(p.name());

            return other.length > 0 && other[other.length - 1].equals(surname);
        }).toList();
        if (candidates.size() > 1) {
            candidates = candidates.stream().filter(p -> tokens(p.name())[0].charAt(0) == name[0].charAt(0)).toList();
        }

        if (candidates.size() == 1) {
            return candidates.get(0);
        }

        List<LineupPlayer> single = squad.stream().filter(p -> {
            String[] other = tokens(p.name());

            return other.length == 1 && other[0].length() >= MIN_SINGLE_NAME_LENGTH && Arrays.asList(name).contains(other[0]);
        }).toList();

        return single.size() == 1 ? single.get(0) : null;
    }

    /**
     * @param player Aranan oyuncunun adı
     * @param playerId Modelin ya da API'nin verdiği oyuncu numarası; null olabilir
     * @param squad Kadro
     * @return Numara kadrodaysa o oyuncu, değilse ada göre eşleşen; yoksa null
     */
    public static LineupPlayer find(String player, Integer playerId, List<LineupPlayer> squad) {
        if (playerId != null) {
            LineupPlayer byId = squad.stream().filter(p -> playerId.equals(p.playerId())).findFirst().orElse(null);
            if (byId != null) {
                return byId;
            }
        }

        return find(player, squad);
    }

    /**
     * @param first Ad
     * @param second Başka kaynaktaki ad
     * @return İki ad aynı oyuncuyu gösteriyorsa true ("D. Saba" ~ "Dia Saba")
     */
    public static boolean sameName(String first, String second) {
        return find(first, List.of(new LineupPlayer(second, null, null, null, null))) != null;
    }

    /**
     * Kadrodaki oyuncuyla eşleşirse numara, mevki, forma numarası ve fotoğrafı ekler.
     *
     * @param absence Eksik oyuncu
     * @param playerId Bilinen oyuncu numarası; null olabilir
     * @param squad Kadro
     * @return Tamamlanmış kopya; eşleşme yoksa kendisi
     */
    public static TeamAbsence enrich(TeamAbsence absence, Integer playerId, List<LineupPlayer> squad) {
        LineupPlayer match = find(absence.player(), playerId, squad);

        return match == null ? absence : new TeamAbsence(absence.team(), absence.player(), absence.status(), absence.reason(), match.playerId(),
            match.position(), match.number(), match.photo(), absence.contributionShare(), absence.minutesShare());
    }

    // "M. İcardi" => ["m", "icardi"]; nokta, tire ve kesme işareti ayırıcıdır.
    private static String[] tokens(String text) {
        if (text == null) {
            return new String[0];
        }

        String plain = withoutAccents(text.replace('ı', 'i').replace('İ', 'I'));

        return Arrays.stream(plain.split("[ .\\-']+")).filter(token -> !token.isEmpty()).toArray(String[]::new);
    }

    /**
     * @param text Metin
     * @return Aksanları atılmış, küçük harfli metin
     */
    public static String withoutAccents(String text) {
        String decomposed = Normalizer.normalize(text, Normalizer.Form.NFD).replaceAll("\\p{Mn}+", "");
        StringBuilder lower = new StringBuilder(decomposed.length());
        for (char c : decomposed.toCharArray()) {
            lower.append(Character.toLowerCase(c));
        }

        return lower.toString();
    }
}
