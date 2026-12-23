namespace MatchForecast.Data.Entity;

/*
 * API-Football numarasından Transfermarkt numarasına eşleştirme (oyuncu ve kulüp profili bağlantıları için).
 * Kaynak: reep football entity register (Wikidata'dan derlenmiş, CC0); TransfermarktImportJob ile içe aktarılır.
 * Kind: TransfermarktLinkKinds.Team | Player. Name: bağlantı adresindeki okunur kısım için.
 * ApiFootballId: 0 ise bilinmiyor. reep'te API-Football numarası olmayan kulüpler de içe aktarılır (yalnızca adla bulunabilsinler diye); oyuncularda her satırın numarası vardır.
 * NameKey: adın arama anahtarı (TransfermarktLinks.NameKey: küçük harf, aksansız, "FC"/"SK" gibi kısaltmalar atılmış).
 */
public sealed class TransfermarktLink
{
    public long Id { get; set; }
    public string Kind { get; set; } = TransfermarktLinkKinds.Player;
    public int ApiFootballId { get; set; }
    public int TransfermarktId { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public DateTime ImportedAt { get; set; }
}

public static class TransfermarktLinkKinds
{
    public const string Team = "team";
    public const string Player = "player";

    // Teknik direktör: veritabanında eşleştirmesi yok; lig sayfasından okunan numara (CoachPages) ya da Transfermarkt araması.
    public const string Coach = "coach";
}