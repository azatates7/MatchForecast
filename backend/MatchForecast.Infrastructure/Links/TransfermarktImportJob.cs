using System.Globalization;
using System.Text;
using Hangfire;
using MatchForecast.Infrastructure.Options;
using MatchForecast.Common.Extensions;
using MatchForecast.Data.Configuration;
using MatchForecast.Data.Entity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatchForecast.Infrastructure.Links;

/*
 * reep CSV'lerinden (TransfermarktOptions) API-Football => Transfermarkt eşleştirmesini transfermarkt_links tablosuna aktarır.
 * - teams.csv: Transfermarkt numarası olan tüm kulüpler; API-Football numarası yoksa 0 ile (adla bulunabilsin diye).
 *   people.csv: yalnızca type = "player" ve iki numarası da olanlar. Aynı API-Football numarası birden fazla geçerse ilki.
 * - Dosyalar akış olarak okunur (people.csv yüz binlerce satır); bellekte yalnızca eşleşen satırlar tutulur.
 * - Hiç satır okunamazsa (adres değişti, indirme bozuk) mevcut tablo silinmez. Okunursa tek işlemde (transaction) tablo boşaltılıp yeniden doldurulur; içe aktarma sürerken bağlantılar aramaya düşer, hata olursa eski veri kalır.
 */
public sealed class TransfermarktImportJob(
    HttpClient http,
    AppDbContext db,
    IOptions<TransfermarktOptions> options,
    ILogger<TransfermarktImportJob> logger,
    TimeProvider? clock = null)
{
    // Saat tek yerden (DI: TimeProvider.System); testlerde doğrudan oluşturulursa sistem saati.
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private const int BatchSize = 2000;

    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 60 * 60)]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.SpecifyKind(_clock.GetIstanbulNow().DateTime, DateTimeKind.Unspecified);
        var teams = await DownloadAsync(options.Value.TeamsCsvUrl, TransfermarktLinkKinds.Team, now, cancellationToken);
        var players = await DownloadAsync(options.Value.PeopleCsvUrl, TransfermarktLinkKinds.Player, now, cancellationToken);
        if (teams.Count == 0 && players.Count == 0)
        {
            logger.LogError("Transfermarkt import read no rows; existing links are kept. Check Transfermarkt:TeamsCsvUrl / PeopleCsvUrl.");

            return;
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.TransfermarktLinks.ExecuteDeleteAsync(cancellationToken);
        foreach (var batch in teams.Concat(players).Chunk(BatchSize))
        {
            db.TransfermarktLinks.AddRange(batch);
            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }
        await tx.CommitAsync(cancellationToken);
        logger.LogInformation("Transfermarkt import: {Teams} teams ({TeamsWithApiId} with API-Football id), {Players} players.",
            teams.Count, teams.Count(t => t.ApiFootballId > 0), players.Count);
    }

    private async Task<List<TransfermarktLink>> DownloadAsync(string url, string kind, DateTime now, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var links = Parse(reader, kind, now);
            if (links.Count == 0)
                logger.LogWarning("Transfermarkt import: no usable rows in {Url} (missing key_api_football / key_transfermarkt columns?).", url);

            return links;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Transfermarkt import: {Url} could not be read.", url);

            return [];
        }
    }

    /*
     * CSV => eşleştirme satırları. Başlıktaki key_api_football, key_transfermarkt ve name sütunları kullanılır; "type" sütunu varsa (people.csv) Player için yalnızca "player" satırları alınır. Sütun yoksa boş liste.
     * Kulüpte ad İngilizce olabilir ("FC Bayern Munich"), API-Football ise yerel adı verir ("Bayern München"). Bu yüzden aynı satırdaki ad biçimli kimlikler (AliasColumns: "bayern-muenchen", "bayern-munich", "Bayern") ek ad anahtarı olarak ayrı satırlara yazılır (API-Football numarası yalnızca ilk satırda; ek satırlar 0). Bulmada tek satır seçilir.
     */
    public static List<TransfermarktLink> Parse(TextReader reader, string kind, DateTime now)
    {
        using var rows = ReadRecords(reader).GetEnumerator();
        if (!rows.MoveNext())
            return [];

        var header = rows.Current.Select(h => h.Trim().TrimStart('﻿')).ToList();
        int apiCol = header.IndexOf("key_api_football"), tmCol = header.IndexOf("key_transfermarkt"),
            nameCol = header.IndexOf("name"), typeCol = header.IndexOf("type");
        var aliasCols = AliasColumns.Select(c => header.IndexOf(c)).Where(i => i >= 0).ToList();
        if (apiCol < 0 || tmCol < 0)
            return [];

        var seen = new HashSet<int>();
        var result = new List<TransfermarktLink>();
        while (rows.MoveNext())
        {
            var r = rows.Current;
            string Col(int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
            if (kind == TransfermarktLinkKinds.Player && typeCol >= 0 && !Col(typeCol).Equals("player", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!int.TryParse(Col(tmCol), NumberStyles.None, CultureInfo.InvariantCulture, out var tmId) || tmId <= 0)
                continue;

            if (!int.TryParse(Col(apiCol), NumberStyles.None, CultureInfo.InvariantCulture, out var apiId) || apiId <= 0)
                apiId = 0;

            // Oyuncu yalnızca numarasıyla bulunur; numarasız oyuncu işe yaramaz. Kulüp adla da bulunabilir.
            if (apiId == 0 ? kind == TransfermarktLinkKinds.Player : !seen.Add(apiId))
                continue;

            var name = Col(nameCol);
            name = name.Length > 200 ? name[..200] : name;
            if (kind != TransfermarktLinkKinds.Team)
            {
                result.Add(new TransfermarktLink { Kind = kind, ApiFootballId = apiId, TransfermarktId = tmId, Name = name, NameKey = "", ImportedAt = now });
                continue;
            }

            var keys = new List<string> { TransfermarktLinks.NameKey(name) };
            foreach (var alias in aliasCols.Select(Col))
            {
                // Sayısal kimlikler (ör. kicker'da bazen numara) ad değildir; atlanır.
                if (alias.Length == 0 || alias.All(char.IsAsciiDigit))
                    continue;

                var key = TransfermarktLinks.NameKey(alias);
                if (key.Length >= 3 && !keys.Contains(key))
                    keys.Add(key);
            }
            for (var i = 0; i < keys.Count; i++)
                result.Add(new TransfermarktLink
                {
                    Kind = kind, ApiFootballId = i == 0 ? apiId : 0, TransfermarktId = tmId, Name = name, NameKey = keys[i], ImportedAt = now
                });
        }

        return result;
    }

    // reep teams.csv'de ad biçimli kimlik sütunları (kicker / worldfootball slug'ı, Capology slug'ı, Club Elo adı).
    private static readonly string[] AliasColumns = ["key_kicker", "key_worldfootball", "key_capology", "key_clubelo"];

    // RFC 4180 CSV: tırnaklı alanlarda virgül, satır sonu ve "" (kaçışlı tırnak) desteklenir.
    public static IEnumerable<List<string>> ReadRecords(TextReader reader)
    {
        var record = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, any = false;
        int c;
        while ((c = reader.Read()) != -1)
        {
            any = true;
            var ch = (char)c;
            if (quoted)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"') { field.Append('"'); reader.Read(); }
                    else
                        quoted = false;
                }
                else
                    field.Append(ch);

                continue;
            }

            switch (ch)
            {
                case '"': quoted = true; break;
                case ',': record.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n':
                    record.Add(field.ToString()); field.Clear();
                    yield return record;
                    record = []; any = false;
                    break;
                default: field.Append(ch); break;
            }
        }
        if (any)
        {
            record.Add(field.ToString());
            yield return record;
        }
    }
}