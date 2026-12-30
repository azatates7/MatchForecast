using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// Futbol veri kaynağı değişikliği.
/// </summary>
/// <param name="Matches">Maç verilerinin kaynağı: "ApiFootball" ya da "Bzzoiro".</param>
/// <param name="Players">Oyuncu verilerinin kaynağı.</param>
/// <param name="Odds">Oranların kaynağı.</param>
/// <param name="BzzoiroKey">Yeni Bzzoiro anahtarı; boşsa kayıtlı anahtar kalır.</param>
public sealed record UpdateFootballSourceRequest(
    [Required, RegularExpression("ApiFootball|Bzzoiro")] string Matches,
    [Required, RegularExpression("ApiFootball|Bzzoiro")] string Players,
    [Required, RegularExpression("ApiFootball|Bzzoiro")] string Odds,
    [StringLength(200)] string? BzzoiroKey = null);
