package com.matchforecast.backendv2.ask;

import java.util.List;

/**
 * Sorunun cevabı ve dayandığı kayıtlar; v1'deki AskResponse ile aynı gövde.
 *
 * @param answer Cevap, istek dilinde düz metin
 * @param sources Cevabın dayandığı maçlar; kayıt bulunamadıysa boş
 */
public record AskResponse(String answer, List<AskSource> sources) {

    /**
     * Cevapta kullanılan maç kaydı.
     *
     * @param kind "cache": hazır tahmin, "database": kayıtlı tahmin, "similar": takımların geçmiş maçı, "fixture": yalnızca maç bilgisi (tahmini yok)
     * @param fixtureId Maç numarası
     * @param match "Ev sahibi – Deplasman"
     */
    public record AskSource(String kind, int fixtureId, String match) {

        public static final String CACHE = "cache";
        public static final String DATABASE = "database";
        public static final String SIMILAR = "similar";
        public static final String FIXTURE = "fixture";
    }
}
