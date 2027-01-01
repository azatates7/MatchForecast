package com.matchforecast.backendv2.models.common.forecast;

import java.util.List;

/**
 * Tahminin yanındaki ek bilgiler (ForecastResult.insights); v1'deki MatchInsights. Verisi olmayan bölüm boş liste ya da null'dır, ekranda gösterilmez.
 *
 * @param scorers Gol atma ihtimali en yüksek 4 oyuncu, iki takım birlikte (ScorerChances)
 * @param impacts Her takımdan bir oyuncu: oynarsa / oynamazsa olasılıklar (PlayerImpacts)
 * @param aiScores Yapay zekaların skor tahminleri (asıl tahminden ve haberlerden); skoru bulunamayan model listede olmaz
 * @param rotation Ulusal kupada takımların yedek kadro ihtimali (CupRotations); lig maçında boş
 * @param stakes Maçın takımlar için önemi (SeasonStakes); lig maçı değilse boş
 * @param setPieces Takımların duran top verisi (SetPieces)
 * @param range 1 / X / 2 olasılıklarının belirsizlik aralığı (ForecastRanges)
 */
public record MatchInsights(List<ScorerChance> scorers, List<PlayerImpact> impacts, List<AiScore> aiScores, List<CupRotation> rotation,
                            List<TeamStakes> stakes, List<SetPieceStrength> setPieces, ForecastRange range) {

    // Düzeyler (v1'deki InsightLevels).
    public static final String LOW = "Low";
    public static final String MEDIUM = "Medium";
    public static final String HIGH = "High";

    /**
     * @param scores Yapay zekaların skorları
     * @return Skorları değişmiş ek bilgiler
     */
    public MatchInsights withAiScores(List<AiScore> scores) {
        return new MatchInsights(scorers, impacts, scores, rotation, stakes, setPieces, range);
    }

    /**
     * Oyuncunun bu maçta gol atma ihtimali.
     *
     * @param team Takımı
     * @param playerId API-Football oyuncu numarası
     * @param player Oyuncunun adı
     * @param goals Bu sezonki golü
     * @param appearances Bu sezon oynadığı maç
     * @param probability En az bir gol atma ihtimali (yüzde)
     * @param doubtful Oynaması şüpheliyse true
     */
    public record ScorerChance(String team, int playerId, String player, int goals, int appearances, int probability, boolean doubtful) {
    }

    /**
     * Bir oyuncunun oynaması ve oynamaması durumunda maçın olasılıkları.
     *
     * @param team Takımı
     * @param playerId API-Football oyuncu numarası
     * @param player Oyuncunun adı
     * @param contributionShare Takımın gol ve asistlerindeki payı (yüzde)
     * @param doubtful Oynaması şüpheliyse true
     * @param with Oynarsa olasılıklar
     * @param without Oynamazsa olasılıklar
     */
    public record PlayerImpact(String team, int playerId, String player, int contributionShare, boolean doubtful, OutcomePercents with,
                               OutcomePercents without) {
    }

    /**
     * 1 / X / 2 yüzdeleri; toplamı 100.
     *
     * @param home Ev sahibi
     * @param draw Beraberlik
     * @param away Deplasman
     */
    public record OutcomePercents(int home, int draw, int away) {
    }

    /**
     * Bir yapay zekanın skor tahmini (90 dakika).
     *
     * @param provider "GPT", "Gemini", "Claude", "Grok" ya da "Kumru"
     * @param home Ev sahibinin golü
     * @param away Deplasman takımının golü
     * @param source Skoru yayımlayan haber sitesi; skor modelin kendisinden geldiyse null
     * @param url Haberin adresi; skor modelin kendisinden geldiyse null
     */
    public record AiScore(String provider, int home, int away, String source, String url) {

        public static final String GPT = "GPT";
        public static final String GEMINI = "Gemini";
        public static final String CLAUDE = "Claude";
        public static final String GROK = "Grok";
        public static final String KUMRU = "Kumru";

        /**
         * Modelin kendisinden alınan skor.
         */
        public AiScore(String provider, int home, int away) {
            this(provider, home, away, null, null);
        }
    }

    /**
     * Kupa maçında takımın yedek kadroyla çıkma ihtimali.
     *
     * @param team Takım
     * @param level Düzey
     * @param reasons Nedenler (CupRotations sabitleri)
     * @param rested Resmi 11 açıklandıysa dinlendirilen düzenli oyuncu sayısı; yoksa null
     */
    public record CupRotation(String team, String level, List<String> reasons, Integer rested) {
    }

    /**
     * Maçın takım için önemi, puan durumundan.
     *
     * @param team Takım
     * @param kind Durum (SeasonStakes sabitleri)
     * @param level Düzey
     * @param rank Ligdeki sırası
     * @param matchesLeft Bu maç dahil kalan maçı
     * @param leaderGap Liderin kaç puan gerisinde; liderse eksi (en yakın rakibine farkı). Eski kayıtta null
     * @param topZone Hedef bölge: "Europe" ya da "Promotion"; ligde yoksa null
     * @param inTop Takım o bölgede mi; bölge yoksa ve eski kayıtta null
     * @param topGap Bölgedeyse dışındaki en yakın takıma, değilse bölgeye puan farkı (0 ya da pozitif); bölge yoksa null
     * @param dropGap Düşme hattına puan farkı: üstündeyse pozitif, içindeyse negatif; bölge yoksa null
     */
    public record TeamStakes(String team, String kind, String level, int rank, int matchesLeft, Integer leaderGap, String topZone, Boolean inTop,
                             Integer topGap, Integer dropGap) {
    }

    /**
     * Takımın duran top verisi.
     *
     * @param team Takım
     * @param cornersFor Son maçlarında maç başına kullandığı korner; bilinmiyorsa null
     * @param cornersAgainst Son maçlarında maç başına rakibine verdiği korner; bilinmiyorsa null
     * @param matches Korner ortalamasının dayandığı maç sayısı
     * @param penaltyGoals Bu sezon penaltıdan attığı gol; bilinmiyorsa null
     * @param level Düzey, korner ortalamasına göre; korner bilinmiyorsa null
     * @param penaltiesMissed Bu sezon kaçırdığı penaltı; bilinmiyorsa ve eski kayıtta null
     * @param goalTypes Lig gollerinin türü; yalnızca Süper Lig ve 1. Lig takımlarında, bilinmiyorsa null
     */
    public record SetPieceStrength(String team, Double cornersFor, Double cornersAgainst, int matches, Integer penaltyGoals, String level,
                                   Integer penaltiesMissed, GoalTypes goalTypes) {
    }

    /**
     * Takımın bu sezon ligde attığı gollerin türü (TFF maç sayfaları); rakibin kendi kalesine attıkları sayılmaz.
     *
     * @param matches Sayfası okunan lig maçı
     * @param foot Ayakla (penaltı hariç)
     * @param header Kafayla
     * @param penalty Penaltıdan
     */
    public record GoalTypes(int matches, int foot, int header, int penalty) {
    }

    /**
     * Olasılıkların belirsizlik aralığı (yaklaşık %80).
     *
     * @param low Alt sınırlar; toplamı 100 değildir
     * @param high Üst sınırlar
     * @param level Belirsizliğin büyüklüğü
     * @param reasons Aralığı genişleten nedenler (ForecastRanges sabitleri)
     */
    public record ForecastRange(OutcomePercents low, OutcomePercents high, String level, List<String> reasons) {
    }
}
