package com.matchforecast.backendv2.models.common.account;

/**
 * V1'deki NotificationSettings: true = bildirim açık.
 *
 * @param lineups Kadrolar açıklanınca
 * @param kickoff Maç başlayınca
 */
public record NotificationSettings(boolean lineups, boolean kickoff) {
}
