package com.matchforecast.backendv2.models.response.ask;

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
