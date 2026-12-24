package com.matchforecast.backendv2.models.common.forecast;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.models.common.forecast.MatchInsights.AiScore;
import com.matchforecast.backendv2.models.common.match.TeamLineup;

/**
 * Maçın eksik oyuncu raporu; v1'deki AbsenceReport ile aynı alanlar (tahmin JSON'unda "absences").
 * State:
 * - Pending: maç gününe ön bilgi süresinden fazla var; arama yapılmaz.
 * - Preliminary: maç günü değil, şu ana kadar açıklananlar tarandı (ön bilgi).
 * - Ready: maç günü tarandı; players boş olabilir (açıklanan eksik yok).
 * - Unavailable: özellik kapalı ya da araştırma yok / başarısız; model ve ekran varsayım yapmaz.
 *
 * @param state Durum
 * @param players Eksik ve şüpheli oyuncular
 * @param sources Kaynaklar
 * @param checkedAt Tarama zamanı
 * @param referee Hakem; bulunamadıysa null
 * @param form Takım formları (araştırmadan; tahminde API-Football verisiyle birleştirilir)
 * @param lineups Basının muhtemel 11'leri
 * @param broadcast Türkiye'deki yayıncı
 * @param globalInterest Dünya genelindeki ilgi (0-100)
 * @param closedDoors Maç seyircisiz oynanacaksa true (yalnızca açıkça duyurulduysa); aksi halde null
 * @param aiScores Basının yayımladığı, haberinde doğrulanmış yapay zeka skorları; yoksa null
 */
public record AbsenceReport(String state, List<TeamAbsence> players, List<AbsenceSource> sources, OffsetDateTime checkedAt, RefereeInfo referee,
                            List<TeamForm> form, List<TeamLineup> lineups, String broadcast, Integer globalInterest, Boolean closedDoors,
                            List<AiScore> aiScores) {

    public static final String PENDING = "Pending";
    public static final String PRELIMINARY = "Preliminary";
    public static final String READY = "Ready";
    public static final String UNAVAILABLE = "Unavailable";

    /**
     * Seyircisiz maç bilgisi ve yapay zeka skoru olmayan rapor.
     */
    public AbsenceReport(String state, List<TeamAbsence> players, List<AbsenceSource> sources, OffsetDateTime checkedAt, RefereeInfo referee,
                         List<TeamForm> form, List<TeamLineup> lineups, String broadcast, Integer globalInterest) {
        this(state, players, sources, checkedAt, referee, form, lineups, broadcast, globalInterest, null, null);
    }

    /**
     * @return Araştırma yapılamadı
     */
    public static AbsenceReport unavailable() {
        return new AbsenceReport(UNAVAILABLE, List.of(), List.of(), null, null, null, null, null, null);
    }

    /**
     * @return Maç günü henüz yakın değil
     */
    public static AbsenceReport pending() {
        return new AbsenceReport(PENDING, List.of(), List.of(), null, null, null, null, null, null);
    }

    /**
     * Form satırları değiştirilmiş kopya (API-Football verisiyle birleştirilmiş formlar).
     *
     * @param newForm Form satırları; boşsa null yazılır
     * @return Kopya
     */
    public AbsenceReport withForm(List<TeamForm> newForm) {
        return new AbsenceReport(state, players, sources, checkedAt, referee, newForm == null || newForm.isEmpty() ? null : newForm, lineups,
            broadcast, globalInterest, closedDoors, aiScores);
    }

    /**
     * Oyuncu listesi değiştirilmiş kopya (resmi kadroyla uzlaştırılmış eksikler).
     *
     * @param newPlayers Eksik ve şüpheli oyuncular
     * @return Kopya
     */
    public AbsenceReport withPlayers(List<TeamAbsence> newPlayers) {
        return new AbsenceReport(state, newPlayers, sources, checkedAt, referee, form, lineups, broadcast, globalInterest, closedDoors, aiScores);
    }

    /**
     * Yayıncısı değiştirilmiş kopya.
     *
     * @param channel Türkiye'deki yayıncı
     * @return Kopya
     */
    public AbsenceReport withBroadcast(String channel) {
        return new AbsenceReport(state, players, sources, checkedAt, referee, form, lineups, channel, globalInterest, closedDoors, aiScores);
    }

    /**
     * @param newReferee Hakem
     * @return Değiştirilmiş kopya
     */
    public AbsenceReport withReferee(RefereeInfo newReferee) {
        return new AbsenceReport(state, players, sources, checkedAt, newReferee, form, lineups, broadcast, globalInterest, closedDoors, aiScores);
    }

    /**
     * @param newLineups Muhtemel 11'ler
     * @return Değiştirilmiş kopya
     */
    public AbsenceReport withLineups(List<TeamLineup> newLineups) {
        return new AbsenceReport(state, players, sources, checkedAt, referee, form, newLineups, broadcast, globalInterest, closedDoors, aiScores);
    }
}
