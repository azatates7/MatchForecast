namespace MatchForecast.Data.Entity;

/*
 * Maç bilgilerinde elle yapılan düzeltmeler (admin paneli => Maç bilgileri; MatchInfoController). Maç başına bir satır.
 * - FixtureId: API-Football fikstür numarası (anahtar; otomatik üretilmez). Eşleştirme yalnızca bununla yapılır.
 * - MatchLabel / League / Kickoff: panel listesinde maçı tanımak için kayıt anındaki kopya.
 * - Broadcast: yayıncı kanalı; araştırmanın (Gemini) bulduğunun yerine geçer. Boş = düzeltme yok.
 * Yeni düzeltmeler (ör. stadyum, hakem) boş bırakılabilir kolon olarak eklenir; tüm düzeltme alanları boşalınca satır silinir.
 * Zamanlar diğer tablolar gibi DB'de UTC, entity'de İstanbul saatidir (AppDbContext dönüştürücüsü).
 */
public sealed class MatchOverride
{
    public int FixtureId { get; set; }
    public string MatchLabel { get; set; } = "";
    public string? League { get; set; }
    public DateTime? Kickoff { get; set; }
    public string? Broadcast { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}