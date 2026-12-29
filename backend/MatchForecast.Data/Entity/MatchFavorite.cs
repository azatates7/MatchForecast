namespace MatchForecast.Data.Entity;

/*
 * Kullanıcının favori maçı (maç listesindeki yıldız). Favori maçlar için push bildirimi gider (FavoriteNotificationWorker): kadrolar, başlama, gol, kırmızı kart, devre arası ve maç sonu. Bildirim gönderilmeden önce ilgili alan doldurulur (aynı bildirim iki kez gitmesin; gönderim başarısız olursa tekrar denenmez).
 * - Kickoff (İstanbul saati), HomeTeam, AwayTeam: eklenirken API-Football'dan; bildirim taraması ve metni bunlarla yapılır.
 *   Maç saati değişirse tarama sırasında güncellenir.
 * - LiveHomeGoals / LiveAwayGoals / LiveRedCards: bu favori için en son bildirilen (ya da ilk görülen) skor ve kırmızı kart sayısı. Yeni gol ve kart bunlarla karşılaştırılarak bulunur.
 *   null: henüz bakılmadı; maç sürerken eklenen favoride ilk taramada güncel değer yazılır, eski goller bildirilmez.
 * - HalfTimeNotifiedAt / FullTimeNotifiedAt: devre arası ve maç sonu bildirimi. FullTimeNotifiedAt doluysa maç bir daha taranmaz.
 * - Başlama saatinden 2 gün sonra silinir.
 */
public sealed class MatchFavorite
{
    public int UserId { get; set; }
    public int FixtureId { get; set; }
    public DateTime Kickoff { get; set; }
    public string HomeTeam { get; set; } = string.Empty;
    public string AwayTeam { get; set; } = string.Empty;
    public DateTime? LineupsNotifiedAt { get; set; }
    public DateTime? KickoffNotifiedAt { get; set; }
    public int? LiveHomeGoals { get; set; }
    public int? LiveAwayGoals { get; set; }
    public int? LiveRedCards { get; set; }
    public DateTime? HalfTimeNotifiedAt { get; set; }
    public DateTime? FullTimeNotifiedAt { get; set; }
    public DateTime CreatedAt { get; set; }

    public User User { get; set; } = null!;
}