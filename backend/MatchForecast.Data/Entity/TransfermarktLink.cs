namespace MatchForecast.Data.Entity;

/*
 * API-Football numarasından Transfermarkt numarasına eşleştirme (oyuncu ve kulüp profili bağlantıları için).
 * Kaynak: reep football entity register (Wikidata'dan derlenmiş, CC0); TransfermarktImportJob ile içe aktarılır.
 * Kind: TransfermarktLinkKinds.Team | Player. (Kind, ApiFootballId) tekildir. Name: bağlantı adresindeki okunur kısım için.
 */
public sealed class TransfermarktLink
{
    public long Id { get; set; }
    public string Kind { get; set; } = TransfermarktLinkKinds.Player;
    public int ApiFootballId { get; set; }
    public int TransfermarktId { get; set; }
    public string Name { get; set; } = "";
    public DateTime ImportedAt { get; set; }
}

public static class TransfermarktLinkKinds
{
    public const string Team = "team";
    public const string Player = "player";
}