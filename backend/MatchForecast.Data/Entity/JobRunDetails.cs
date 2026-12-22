namespace MatchForecast.Data.Entity;

/*
 * Zamanlanmış/elle başlatılan işlerin çalışma kaydı (admin paneli => Zamanlanmış işler => Son çalışmalar).
 * Redis'teki geçmiş yeniden başlatma/Redis sıfırlanmasıyla kayboluyordu; kalıcı kayıt burada tutulur.
 * - Job: JobRunNames.DailyForecasts (gece analizi) veya JobRunNames.PreMatch (maç öncesi tekil yenileme).
 * - TriggeredBy: elle başlatanın kullanıcı adı; zamanlayıcıda null.
 * - Failed: başarısız maçların "Ev – Deplasman" adları (Postgres text[]).
 * - FixtureIds: başarıyla hazırlanan maçların numaraları (Postgres integer[]); gece işinin son çalışmasındakiler maç listesinde "Günün popüler maçları" olarak gösterilir.
 * Zamanlar diğer tablolar gibi DB'de UTC, entity'de İstanbul saatidir (AppDbContext dönüştürücüsü).
 */
public sealed class JobRunDetails
{
    public long Id { get; set; }
    public string Job { get; set; } = JobRunNames.DailyForecasts;
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public bool Force { get; set; }
    public string? TriggeredBy { get; set; }
    public int Total { get; set; }
    public int Generated { get; set; }
    public int AlreadyCached { get; set; }
    public List<string> Failed { get; set; } = [];
    public List<int> FixtureIds { get; set; } = [];
}

public static class JobRunNames
{
    public const string DailyForecasts = "daily-forecasts";
    public const string PreMatch = "pre-match";
}