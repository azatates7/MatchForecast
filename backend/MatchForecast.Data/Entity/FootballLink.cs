namespace MatchForecast.Data.Entity;

/*
 * İki futbol veri kaynağının (API-Football, Bzzoiro) aynı maç, takım ve lig için verdiği numaraların eşlemesi.
 * Uygulamanın kalanı tek numara görür (CanonicalId); kaynak değişince kayıtlı tahmin, favori ve sonuçlar geçerli kalır.
 * - CanonicalId: API-Football'da da bulunan kayıtta onun numarası; yalnızca Bzzoiro'da görülende FootballIds.Offset + Bzzoiro numarası. Maçta ilk yazılan değer değişmez.
 * - ApiFootballId: API-Football karşılığı; bulunamadıysa null (sonradan dolabilir).
 * - Name / AwayName: takım ve ligde ad, maçta ev sahibi ve deplasman takımı (ters eşleme için).
 * Zamanlar diğer tablolar gibi DB'de UTC, entity'de İstanbul saatidir.
 */
public sealed class FootballLink
{
    public FootballLinkKind Kind { get; set; }
    public int BzzoiroId { get; set; }
    public int? ApiFootballId { get; set; }
    public int CanonicalId { get; set; }
    public string Name { get; set; } = "";
    public string? AwayName { get; set; }
    public string? Country { get; set; }
    public DateTime? Kickoff { get; set; }
    public DateTime CreatedAt { get; set; }
}

public enum FootballLinkKind
{
    League = 1,
    Team = 2,
    Fixture = 3
}
