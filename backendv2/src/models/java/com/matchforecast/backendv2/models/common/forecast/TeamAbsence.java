package com.matchforecast.backendv2.models.common.forecast;

import com.matchforecast.backendv2.models.common.LocalizedText;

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
public record TeamAbsence(String team, String player, String status, LocalizedText reason, Integer playerId, String position, Integer number,
                          String photo, Double contributionShare, Double minutesShare) {

    public static final String SUSPENDED = "Suspended";
    public static final String NOT_IN_SQUAD = "NotInSquad";
    public static final String INJURED = "Injured";
    public static final String DOUBTFUL = "Doubtful";

    /**
     * Payları bilinmeyen oyuncu.
     */
    public TeamAbsence(String team, String player, String status, LocalizedText reason, Integer playerId, String position, Integer number, String photo) {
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
    public TeamAbsence with(String newStatus, LocalizedText newReason) {
        return new TeamAbsence(team, player, newStatus, newReason, playerId, position, number, photo, contributionShare, minutesShare);
    }
}
