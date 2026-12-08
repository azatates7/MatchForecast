namespace MatchForecast.Data.Entity;

/*
 * Kullanıcının favori maçı (maç listesindeki yıldız). Favori maçlar için push bildirimi gider (FavoriteNotificationWorker):
 * resmi 11'ler açıklanınca bir kez, maç başlayınca bir kez. Bildirim gönderilmeden önce ilgili alan doldurulur
 * (aynı bildirim iki kez gitmesin; gönderim başarısız olursa tekrar denenmez).
 * - Kickoff (İstanbul saati), HomeTeam, AwayTeam: eklenirken API-Football'dan; bildirim taraması ve metni bunlarla yapılır.
 *   Maç saati değişirse tarama sırasında güncellenir.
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
    public DateTime CreatedAt { get; set; }

    public User User { get; set; } = null!;
}