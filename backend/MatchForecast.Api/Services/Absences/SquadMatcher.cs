using System.Globalization;
using System.Text;
using MatchForecast.Models.Response;

namespace MatchForecast.Api.Services.Absences;

/*
 * Eksik oyuncuyu takım kadrosundaki (API-Football) oyuncuya bağlar; mevki, numara ve fotoğraf buradan gelir.
 * 1. Model kadro listesinden id döndürdüyse ve id o takımın kadrosundaysa doğrudan o oyuncu.
 * 2. Değilse isimle: aksan/büyük-küçük harf yok sayılır. Tam ad eşitse o oyuncu; değilse soyadı (son parça) aynı olan
 *    adaylar alınır, birden fazlaysa adın baş harfi de tutmalı ("Mauro Icardi" ~ "M. Icardi").
 * 3. Tek aday kalmazsa eşleştirme yapılmaz (yanlış oyuncunun fotoğrafını göstermektense hiç göstermemek doğru).
 */
public static class SquadMatcher
{
    public static SquadPlayer? Find(string player, int? playerId, IReadOnlyList<SquadPlayer> squad)
    {
        if (squad.Count == 0)
            return null;

        if (playerId is { } id && squad.FirstOrDefault(p => p.Id == id) is { } byId)
            return byId;

        var name = Tokens(player);
        if (name.Length == 0)
            return null;

        var exact = squad.Where(p => Tokens(p.Name).SequenceEqual(name)).ToList();
        if (exact.Count == 1)
            return exact[0];

        var surname = name[^1];
        var candidates = squad.Where(p => Tokens(p.Name) is { Length: > 0 } t && t[^1] == surname).ToList();
        if (candidates.Count > 1)
            candidates = candidates.Where(p => Tokens(p.Name)[0][0] == name[0][0]).ToList();

        if (candidates.Count == 1)
            return candidates[0];

        // Tek adla anılan oyuncular (ör. "Talisca", "Gabriel Sara" → kadroda "Sara") için: adın herhangi bir parçası
        // kadrodaki tek parçalı ada eşitse ve bu tek aday ise.
        var single = squad.Where(p => Tokens(p.Name) is { Length: 1 } t && name.Contains(t[0]) && t[0].Length >= 4).ToList();

        return single.Count == 1 ? single[0] : null;
    }

    public static TeamAbsence Enrich(TeamAbsence absence, int? playerId, IReadOnlyList<SquadPlayer> squad) =>
        Find(absence.Player, playerId, squad) is { } p
            ? absence with { PlayerId = p.Id, Position = p.Position, Number = p.Number, Photo = p.Photo }
            : absence;

    // "M. İcardi" → ["m", "icardi"]; nokta, tire ve kesme işareti ayırıcıdır.
    private static string[] Tokens(string s) =>
        Normalize(s).Split([' ', '.', '-', '\''], StringSplitOptions.RemoveEmptyEntries);

    private static string Normalize(string s)
    {
        var d = s.Replace('ı', 'i').Replace('İ', 'I').Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));

        return sb.ToString();
    }
}