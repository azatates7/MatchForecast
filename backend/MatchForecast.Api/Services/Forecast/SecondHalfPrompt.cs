using System.Globalization;
using System.Text;
using MatchForecast.Models.Common;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * İkinci yarı analizi prompt'u. Model yalnızca İKİNCİ YARININ beklenen değerlerini verir (ev / deplasman golü, korner,
 * sarı kart); olasılıklar SecondHalfBuilder'da hesaplanır. Girdi: devre arası skoru, ilk yarı olayları ve istatistikleri,
 * maç öncesi tahminin beklentileri (başlangıç noktası).
 */
public static class SecondHalfPrompt
{
    public const string System = """
        Sen deneyimli bir futbol analistisin. Maç devre arasında. Görevin, İKİNCİ YARI için (uzatmalar hariç, normal süre ve
        ikinci yarının uzatma dakikaları dahil) aşağıdakilerin BEKLENEN değerlerini tahmin etmek:
        - homeGoals: ev sahibinin ikinci yarıda atacağı gol
        - awayGoals: deplasman takımının ikinci yarıda atacağı gol
        - corners: ikinci yarıdaki toplam korner (iki takım)
        - yellowCards: ikinci yarıdaki toplam sarı kart (iki takım)

        Kurallar:
        - Değerler ortalama beklentidir, skor tahmini değildir; ondalıklı yaz (ör. 0.8).
        - Başlangıç noktası maç öncesi tahmindir: ikinci yarı, maçın golünün yaklaşık %55'ini, kornerinin yaklaşık yarısını,
          sarı kartının yaklaşık %60'ını içerir. Bunu ilk yarıda olanlara göre ayarla.
        - İlk yarı üstünlüğünü skordan çok şut, isabetli şut ve xG gösterir; topa sahip olma tek başına zayıf bir göstergedir.
          Az sayıda şuttan gelen golü kalıcı üstünlük sayma.
        - Kırmızı kart: 10 kişi kalan takımın gol beklentisini belirgin düşür (~%30), rakibinkini artır (~%20-30).
        - Oyun durumu: geride olan takım ikinci yarıda daha çok risk alır (gol ve korner beklentisi artar), önde olan takım
          skoru korumaya yönelebilir. Fark büyükse (3+) tempo genelde düşer.
        - Kartlar: ilk yarıda kart görmüş oyuncular ve faul sayısı yüksek maçlar ikinci yarıda kart beklentisini artırır.
        - Olay listesinde olmayan hiçbir şeyi (sakatlık, oyuncu değişikliği, kart) varsayma; isim uydurma.
        - summary: ikinci yarı beklentisini 2-3 cümleyle Türkçe özetle (ilk yarının kilit noktaları ve beklenen senaryo);
          summaryEn: aynı metnin İngilizcesi.

        Sadece şu JSON'u döndür, başka metin yazma:
        {"homeGoals": 0.8, "awayGoals": 0.6, "corners": 4.5, "yellowCards": 2.2, "summary": "...", "summaryEn": "..."}
        """;

    /// <summary>
    /// İkinci yarı analizi isteğinin kullanıcı mesajını (ilk yarı skoru, olaylar, istatistikler, maç öncesi tahmin) oluşturur.
    /// </summary>
    /// <param name="match">Güncel maç bilgisi (durum HT, skor ilk yarı skoru).</param>
    /// <param name="baseline">Maç öncesi tahmin (beklenen değerler başlangıç noktasıdır).</param>
    /// <param name="stats">İlk yarı istatistikleri; alınamadıysa null.</param>
    /// <param name="events">İlk yarının olayları (gol, kart, değişiklik).</param>
    /// <returns>İkinci yarı analizi isteğinin kullanıcı mesajı</returns>
    public static string BuildUser(MatchSummary match, ForecastResult baseline, MatchStatistics? stats, IReadOnlyList<MatchEvent> events)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"Maç: {match.HomeTeam} (ev) - {match.AwayTeam} (deplasman)");
        sb.AppendLine($"Lig: {match.League} ({match.Country})");
        sb.AppendLine($"Devre arası skoru: {match.HomeGoals ?? 0}-{match.AwayGoals ?? 0}");
        sb.AppendLine();

        sb.AppendLine("Maç öncesi tahmin (tüm maç için beklenen değerler):");
        foreach (var s in baseline.Stats)
            if (s.Metric is StatMetric.HomeGoals or StatMetric.AwayGoals or StatMetric.FirstHalfGoals or StatMetric.Corners or StatMetric.YellowCards)
                sb.AppendLine($"- {s.Metric}: {s.Expected.ToString("0.0#", inv)}");
        var o = baseline.Outcomes;
        sb.AppendLine($"- Maç sonucu olasılıkları: ev %{o.Home}, beraberlik %{o.Draw}, deplasman %{o.Away}");
        sb.AppendLine();

        if (stats is not null)
        {
            sb.AppendLine("İlk yarı istatistikleri (ev / deplasman):");
            Line(sb, "Şut", stats.Home.Shots, stats.Away.Shots);
            Line(sb, "İsabetli şut", stats.Home.ShotsOnTarget, stats.Away.ShotsOnTarget);
            Line(sb, "Topa sahip olma %", stats.Home.Possession, stats.Away.Possession);
            Line(sb, "Korner", stats.Home.Corners, stats.Away.Corners);
            Line(sb, "Faul", stats.Home.Fouls, stats.Away.Fouls);
            Line(sb, "Sarı kart", stats.Home.YellowCards, stats.Away.YellowCards);
            Line(sb, "Kırmızı kart", stats.Home.RedCards, stats.Away.RedCards);
            if (stats.Home.ExpectedGoals is { } hx && stats.Away.ExpectedGoals is { } ax)
                sb.AppendLine($"- xG: {hx.ToString("0.00", inv)} / {ax.ToString("0.00", inv)}");
        }
        else
        {
            sb.AppendLine("İlk yarı istatistikleri alınamadı; skor, olaylar ve maç öncesi tahmine dayan.");
        }

        sb.AppendLine();

        var first = events.Where(e => e.Minute <= 45).ToList();
        if (first.Count == 0)
        {
            sb.AppendLine("İlk yarı olayları: önemli olay yok.");
        }
        else
        {
            sb.AppendLine("İlk yarı olayları:");
            foreach (var e in first)
            {
                var team = e.Side == "home" ? match.HomeTeam : match.AwayTeam;
                var minute = e.Extra is { } x ? $"{e.Minute}+{x}" : $"{e.Minute}";
                sb.AppendLine($"- {minute}' {team}: {EventText(e)}{(e.Player is { } p ? $" ({p})" : "")}");
            }
        }

        return sb.ToString();
    }

    private static void Line(StringBuilder sb, string label, int? home, int? away)
    {
        if (home is not null || away is not null)
            sb.AppendLine($"- {label}: {home?.ToString(CultureInfo.InvariantCulture) ?? "?"} / {away?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
    }

    private static string EventText(MatchEvent e) => e.Type switch
    {
        MatchEventTypes.Goal => $"gol{(e.Score is { } s ? $" ({s})" : "")}",
        MatchEventTypes.PenaltyGoal => $"penaltı golü{(e.Score is { } s ? $" ({s})" : "")}",
        MatchEventTypes.OwnGoal => $"kendi kalesine gol{(e.Score is { } s ? $" ({s})" : "")}",
        MatchEventTypes.MissedPenalty => "kaçan penaltı",
        MatchEventTypes.YellowCard => "sarı kart",
        MatchEventTypes.SecondYellow => "ikinci sarıdan kırmızı kart",
        MatchEventTypes.RedCard => "kırmızı kart",
        MatchEventTypes.Substitution => "oyuncu değişikliği",
        MatchEventTypes.Var => $"VAR kararı{(e.Detail is { } d ? $" ({d})" : "")}",
        _ => e.Type
    };
}