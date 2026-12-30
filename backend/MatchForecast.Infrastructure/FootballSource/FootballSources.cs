using MatchForecast.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.FootballSource;

public enum FootballSourceName
{
    ApiFootball,
    Bzzoiro
}

/*
 * Birlikte değişmesi gereken veriler.
 * - Matches: fikstür, skor, istatistik, puan durumu, form, geçmiş maçlar.
 * - Players: kadro, ilk 11, oyuncu puanı, eksikler, maç olayları, teknik direktör. Oyuncu numaraları iki kaynakta farklı olduğu için hepsi aynı yerden gelir.
 * - Odds: bahis oranları.
 */
public enum FootballDataGroup
{
    Matches,
    Players,
    Odds
}

public sealed record FootballSourceSelection(FootballSourceName Matches, FootballSourceName Players, FootballSourceName Odds)
{
    public static readonly FootballSourceSelection AllApiFootball = new(FootballSourceName.ApiFootball, FootballSourceName.ApiFootball, FootballSourceName.ApiFootball);

    public bool UsesBzzoiro => Matches == FootballSourceName.Bzzoiro || Players == FootballSourceName.Bzzoiro || Odds == FootballSourceName.Bzzoiro;

    public FootballSourceName Of(FootballDataGroup group) => group switch
    {
        FootballDataGroup.Players => Players,
        FootballDataGroup.Odds => Odds,
        _ => Matches
    };
}

/*
 * Seçili futbol veri kaynağı: açılışta ayarlardan (OddsProvider:Sources) okunur, yönetim panelinden değiştirilince hemen geçerli olur.
 * Bzzoiro anahtarı yoksa seçim ne olursa olsun API-Football kullanılır.
 */
public sealed class FootballSources
{
    private volatile State _state;

    private sealed record State(FootballSourceSelection Selection, string BzzoiroKey);

    public FootballSources(IOptions<OddsProviderOptions> options)
    {
        var o = options.Value;
        _state = new State(new FootballSourceSelection(Parse(o.Sources.Matches), Parse(o.Sources.Players), Parse(o.Sources.Odds)), o.Bzzoiro.ApiKey.Trim());
    }

    public FootballSourceSelection Selection => _state.Selection;

    public string BzzoiroKey => _state.BzzoiroKey;

    public bool HasBzzoiroKey => _state.BzzoiroKey.Length > 0;

    /// <summary>
    /// Veri grubunun şu anki kaynağı.
    /// </summary>
    /// <param name="group">Veri grubu.</param>
    /// <returns>Seçili kaynak; Bzzoiro anahtarı yoksa API-Football.</returns>
    public FootballSourceName Of(FootballDataGroup group)
    {
        var state = _state;

        return state.BzzoiroKey.Length == 0 ? FootballSourceName.ApiFootball : state.Selection.Of(group);
    }

    public void Set(FootballSourceSelection selection, string bzzoiroKey) => _state = new State(selection, bzzoiroKey.Trim());

    // Tanınmayan ya da boş değer API-Football sayılır.
    public static FootballSourceName Parse(string? value) =>
        string.Equals(value?.Trim(), nameof(FootballSourceName.Bzzoiro), StringComparison.OrdinalIgnoreCase) ? FootballSourceName.Bzzoiro : FootballSourceName.ApiFootball;
}
