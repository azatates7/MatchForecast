package com.matchforecast.backendv2.models.request;

/**
 * "Bana Sor" isteği; v1'deki AskRequest ile aynı gövde ve aynı sınırlar.
 *
 * @param question Soru (2-300 karakter)
 * @param fixtureId Ekranda açık olan (ya da sohbette son konuşulan) maç; soruda takım adı geçmiyorsa bu maç kastedilir
 * @param team Açık maçın seçilen takımı: "home" ya da "away"; soru o takım için cevaplanır
 */
public record AskRequest(String question, Integer fixtureId, String team) {

    public static final String HOME = "home";
    public static final String AWAY = "away";

    private static final int MIN_LENGTH = 2;
    private static final int MAX_LENGTH = 300;

    /**
     * @return Soru boş değil ve uzunluğu sınırlar içindeyse true
     */
    public boolean hasValidQuestion() {
        return question != null && !question.isBlank() && question.length() >= MIN_LENGTH && question.length() <= MAX_LENGTH;
    }

    /**
     * @return Takım seçilmediyse ya da "home" / "away" ise true
     */
    public boolean hasValidTeam() {
        return team == null || team.isEmpty() || HOME.equals(team) || AWAY.equals(team);
    }
}
