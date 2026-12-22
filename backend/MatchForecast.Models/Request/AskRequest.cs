using System.ComponentModel.DataAnnotations;

namespace MatchForecast.Models.Request;

/// <summary>
/// POST /api/ask: yapay zekaya sorulan soru.
/// FixtureId: ekranda açık olan (ya da sohbette son konuşulan) maç; soruda takım adı geçmiyorsa ("bu maç ne olur ?") bu maç kastedilir.
/// </summary>
public sealed record AskRequest(
    [Required, StringLength(300, MinimumLength = 2)] string Question,
    int? FixtureId = null);
