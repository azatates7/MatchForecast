namespace MatchForecast.Api.Services.Forecast;

/*
 * Büyük rekabetler (API-Football takım numaralarıyla). Bu maçlarda sarı kart beklentisi Forecast:DerbyCardFactor kadar artar.
 * - Ölçüm (beş lig, 2025-26 ve 2026-27, 67 maç): sarı kart beklenenin yaklaşık 1,33 katı; örnek az olduğu için katsayı 1,25'e çekildi. Gol beklentisi değişmiyor.
 * - Yalnızca aynı şehirden olmak yetmez: aynı şehrin takımlarında (116 maç) fark ölçüm hatasının içinde kaldı.
 */
public static class Derbies
{
    private static readonly HashSet<(int, int)> Pairs = new[]
    {
        // Türkiye: Galatasaray 645, Fenerbahçe 611, Beşiktaş 549, Trabzonspor 998
        (645, 611), (645, 549), (611, 549), (998, 645), (998, 611), (998, 549),
        // İngiltere: Man. United 33, Liverpool 40, Arsenal 42, Everton 45, Tottenham 47, Chelsea 49, Man. City 50, Leeds 63, Newcastle 34, Sunderland 746
        (33, 40), (33, 50), (33, 63), (40, 45), (42, 47), (42, 49), (47, 49), (34, 746),
        // İspanya: Barcelona 529, Atletico 530, Athletic Club 531, Sevilla 536, Espanyol 540, Real Madrid 541, Real Betis 543, Real Sociedad 548
        (529, 541), (530, 541), (529, 540), (536, 543), (531, 548),
        // İtalya: Lazio 487, Milan 489, Juventus 496, Roma 497, Fiorentina 502, Inter 505
        (489, 505), (487, 497), (496, 505), (496, 502),
        // Almanya: Bayern 157, Dortmund 165, Schalke 174, Hamburg 175, St. Pauli 186
        (157, 165), (165, 174), (175, 186),
        // Fransa: Lille 79, Lyon 80, Marseille 81, Paris SG 85, Lens 116, Saint-Etienne 1063
        (81, 85), (80, 1063), (79, 116),
        // Hollanda: Ajax 194, PSV 197, Feyenoord 209; Portekiz: Benfica 211, Porto 212, Sporting 228
        (194, 209), (194, 197), (197, 209), (211, 212), (211, 228), (212, 228),
        // Belçika: Anderlecht 554, Club Brugge 569, Standard 733; İskoçya: Celtic 247, Rangers 257, Hibernian 249, Hearts 254
        (554, 569), (554, 733), (247, 257), (249, 254),
        // Yunanistan: Olympiakos 553, AEK 575, Panathinaikos 617, PAOK 619
        (553, 617), (553, 575), (575, 617), (553, 619)
    }.SelectMany(p => new[] { p, (p.Item2, p.Item1) }).ToHashSet();

    /// <summary>
    /// İki takımın maçı büyük rekabet mi ?
    /// </summary>
    /// <param name="homeTeamId">Ev sahibinin takım numarası.</param>
    /// <param name="awayTeamId">Deplasman takımının takım numarası.</param>
    /// <returns>Listedeyse true.</returns>
    public static bool IsDerby(int? homeTeamId, int? awayTeamId) =>
        homeTeamId is { } home && awayTeamId is { } away && Pairs.Contains((home, away));
}
