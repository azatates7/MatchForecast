package com.matchforecast.backendv2.models.common.account;

/**
 * V1'deki NotificationSettings: true = bildirim açık.
 * Kaydetme isteğinde lineups ve kickoff dışındakiler boş (null) olabilir: açık kalmış eski sekme yalnızca ikisini gönderir. Boş olan değişmez.
 *
 * @param lineups Kadrolar açıklanınca
 * @param kickoff Maç başlayınca
 * @param goals Gol olunca
 * @param redCards Kırmızı kartta
 * @param halfTime Devre arasında
 * @param fullTime Maç bitince
 */
public record NotificationSettings(boolean lineups, boolean kickoff, Boolean goals, Boolean redCards, Boolean halfTime, Boolean fullTime) {

    /** Hiç değiştirilmemiş tercihler: devre arası dışında hepsi açık. */
    public static final NotificationSettings DEFAULT = new NotificationSettings(true, true, true, true, false, true);

    /**
     * @param current Kayıtlı tercihler
     * @return Bu istekteki tercihler; boş olanların yerine kayıtlı değer
     */
    public NotificationSettings orElse(NotificationSettings current) {
        return new NotificationSettings(lineups, kickoff, goals == null ? current.goals : goals, redCards == null ? current.redCards : redCards,
            halfTime == null ? current.halfTime : halfTime, fullTime == null ? current.fullTime : fullTime);
    }
}
