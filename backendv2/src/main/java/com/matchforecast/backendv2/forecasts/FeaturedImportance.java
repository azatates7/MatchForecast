package com.matchforecast.backendv2.forecasts;

import com.matchforecast.backendv2.jobs.PopularLeagues;

/**
 * Ana sayfadaki "Günün öne çıkan maçları" için sıralama puanı (büyük olan önce); v1'deki FeaturedImportance. Ek API / AI çağrısı yapmaz.
 * - Küresel ilgi (eksik oyuncu raporundaki globalInterest, 0-100): tahmin araştırmasında maça verilen puan. Puanı olan maç 100 + ilgi alır; puanı olmayan maçların önünde durur.
 * - Puan yoksa yalnızca lig: PopularLeagues sırasına göre 30 - 2 × sıra (Süper Lig 30, ...); popüler olmayan lig 0.
 * Örnek: Tottenham – Arsenal (ilgi 85) 185, araştırılmamış bir Premier League maçı 20.
 */
public final class FeaturedImportance {

    public static final int RESEARCHED_BASE = 100;

    private FeaturedImportance() {
    }

    /**
     * @param country Ülke
     * @param league Lig
     * @param globalInterest Küresel ilgi puanı; yoksa null
     * @return Büyüklük puanı
     */
    public static int score(String country, String league, Integer globalInterest) {
        if (globalInterest != null) {
            return RESEARCHED_BASE + Math.max(0, Math.min(100, globalInterest));
        }

        Integer rank = PopularLeagues.rank(country, league);

        return rank == null ? 0 : Math.max(0, 30 - 2 * rank);
    }
}