package com.matchforecast.backendv2.forecasts.engine;

import java.time.OffsetDateTime;
import java.util.List;

import com.matchforecast.backendv2.forecasts.engine.ForecastModels.Text;
import com.matchforecast.backendv2.matches.MatchData.TeamLineup;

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
 */
public record AbsenceReport(String state, List<TeamAbsence> players, List<AbsenceSource> sources, OffsetDateTime checkedAt,
                            RefereeInfo referee, List<TeamForm> form, List<TeamLineup> lineups, String broadcast, Integer globalInterest) {

    public static final String PENDING = "Pending";
    public static final String PRELIMINARY = "Preliminary";
    public static final String READY = "Ready";
    public static final String UNAVAILABLE = "Unavailable";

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
            broadcast, globalInterest);
    }

    /**
     * Oyuncu listesi değiştirilmiş kopya (resmi kadroyla uzlaştırılmış eksikler).
     *
     * @param newPlayers Eksik ve şüpheli oyuncular
     * @return Kopya
     */
    public AbsenceReport withPlayers(List<TeamAbsence> newPlayers) {
        return new AbsenceReport(state, newPlayers, sources, checkedAt, referee, form, lineups, broadcast, globalInterest);
    }

    /**
     * Yayıncısı değiştirilmiş kopya.
     *
     * @param channel Türkiye'deki yayıncı
     * @return Kopya
     */
    public AbsenceReport withBroadcast(String channel) {
        return new AbsenceReport(state, players, sources, checkedAt, referee, form, lineups, channel, globalInterest);
    }

    /**
     * Eksik ya da şüpheli oyuncu.
     *
     * @param team Takımın fikstürdeki adı
     * @param player Oyuncu
     * @param status Suspended, NotInSquad, Injured, Doubtful
     * @param reason Neden
     * @param playerId API-Football oyuncu numarası
     * @param position Goalkeeper, Defender, Midfielder, Attacker
     * @param number Forma numarası
     * @param photo Fotoğraf adresi
     * @param contributionShare Takımın bu sezonki gol + asistlerindeki payı (0-1); bilinmiyorsa null
     * @param minutesShare Takımda en çok oynayan oyuncuya göre süre payı (0-1); bilinmiyorsa null
     */
    public record TeamAbsence(String team, String player, String status, Text reason, Integer playerId, String position, Integer number,
                              String photo, Double contributionShare, Double minutesShare) {

        public static final String SUSPENDED = "Suspended";
        public static final String NOT_IN_SQUAD = "NotInSquad";
        public static final String INJURED = "Injured";
        public static final String DOUBTFUL = "Doubtful";

        /**
         * Payları bilinmeyen oyuncu.
         */
        public TeamAbsence(String team, String player, String status, Text reason, Integer playerId, String position, Integer number, String photo) {
            this(team, player, status, reason, playerId, position, number, photo, null, null);
        }

        /**
         * @param contribution Gol + asist payı
         * @param minutes Süre payı
         * @return Payları yazılmış kopya
         */
        public TeamAbsence withShares(Double contribution, Double minutes) {
            return new TeamAbsence(team, player, status, reason, playerId, position, number, photo, contribution, minutes);
        }

        /**
         * @param newStatus Durum
         * @param newReason Neden
         * @return Durumu ve nedeni değiştirilmiş kopya
         */
        public TeamAbsence with(String newStatus, Text newReason) {
            return new TeamAbsence(team, player, newStatus, newReason, playerId, position, number, photo, contributionShare, minutesShare);
        }
    }

    /**
     * @param title Sitenin adı
     * @param url Adres
     */
    public record AbsenceSource(String title, String url) {
    }

    /**
     * Maçın hakemi ve kart eğilimi; ad dışındaki alanlar bulunamadıysa null.
     *
     * @param name Ad
     * @param matches Ortalamaların dayandığı maç sayısı
     * @param yellowPerMatch Maç başına sarı kart
     * @param redPerMatch Maç başına kırmızı kart
     * @param penaltiesPerMatch Maç başına penaltı
     * @param foulsPerMatch Maç başına faul
     * @param style Tarzı
     * @param strictness Strict, Balanced, Lenient
     * @param var VAR hakemi
     * @param avar AVAR hakemi
     * @param photo Fotoğraf
     * @param photoSource Fotoğraf atıf sayfası
     * @param country Ülke
     */
    public record RefereeInfo(String name, Integer matches, Double yellowPerMatch, Double redPerMatch, Double penaltiesPerMatch,
                              Double foulsPerMatch, Text style, String strictness, String var, String avar, String photo, String photoSource,
                              String country) {
    }
}