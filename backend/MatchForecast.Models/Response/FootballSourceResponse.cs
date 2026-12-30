namespace MatchForecast.Models.Response;

/// <summary>
/// Futbol veri kaynağı seçimi ve durumu (yönetim paneli).
/// </summary>
/// <param name="Matches">Maç, skor, istatistik ve puan durumunun kaynağı: "ApiFootball" ya da "Bzzoiro".</param>
/// <param name="Players">Kadro, ilk 11, oyuncu puanı, eksik ve maç olaylarının kaynağı.</param>
/// <param name="Odds">Bahis oranlarının kaynağı.</param>
/// <param name="HasBzzoiroKey">Bzzoiro anahtarı kayıtlı mı ? Anahtarın kendisi hiçbir zaman dönmez.</param>
/// <param name="LinkedFixtures">Numarası eşlenmiş maç sayısı.</param>
/// <param name="LinkedTeams">Numarası eşlenmiş takım sayısı.</param>
/// <param name="QuotaLimit">Bzzoiro günlük istek hakkı; bilinmiyorsa null.</param>
/// <param name="QuotaRemaining">Bugün kalan Bzzoiro isteği; bilinmiyorsa null.</param>
public sealed record FootballSourceResponse(string Matches, string Players, string Odds, bool HasBzzoiroKey, int LinkedFixtures, int LinkedTeams,
    int? QuotaLimit, int? QuotaRemaining);
