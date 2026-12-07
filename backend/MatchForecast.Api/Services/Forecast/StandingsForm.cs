using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Forecast;

/*
 * Form satırının sıra ve saha alanları API-Football puan durumundan (maçın liginin / grubunun tablosu, önbellek 15 dk):
 * - LeaguePosition: tablodaki sıra.
 * - VenueMatches / VenueGoalsFor / VenueGoalsAgainst: ev sahibi için iç saha, deplasman takımı için deplasman maçları;
 *   maç başına ortalama (2 ondalık). O sahada henüz maçı yoksa ortalama null.
 * Takım tabloda id ile, yoksa adla bulunur. Tablo yoksa (kupa, veri yok) ya da takım tabloda değilse form değişmez.
 */
public static class StandingsForm
{
    public static TeamForm? Apply(TeamForm? current, string team, int? teamId, LeagueStandings? standings, bool home)
    {
        var row = standings?.Rows.FirstOrDefault(r => teamId is not null && r.TeamId == teamId)
                  ?? standings?.Rows.FirstOrDefault(r => string.Equals(r.Team, team, StringComparison.OrdinalIgnoreCase));
        if (row is null)
            return current;

        var venue = home ? row.Home : row.Away;
        double? Avg(int goals) => venue is { Played: > 0 } v ? Math.Round((double)goals / v.Played, 2) : null;
        var form = current ?? new TeamForm(team, null, null, null, null, null);
        return form with
        {
            LeaguePosition = row.Rank,
            VenueMatches = venue?.Played,
            VenueGoalsFor = venue is null ? null : Avg(venue.GoalsFor),
            VenueGoalsAgainst = venue is null ? null : Avg(venue.GoalsAgainst),
        };
    }
}