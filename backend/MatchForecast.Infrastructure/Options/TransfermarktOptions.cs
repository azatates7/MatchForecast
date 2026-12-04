namespace MatchForecast.Infrastructure.Options;

/*
 * Transfermarkt bağlantıları (oyuncu fotoğrafı / kulüp logosu tıklanınca profil sayfası).
 * Eşleştirme kaynağı reep football entity register (CC0, Wikidata'dan derlenmiş): teams.csv ve people.csv'de
 * key_api_football ve key_transfermarkt sütunları. v0 dosyaları Haziran 2026'dan beri güncellenmiyor; sonradan çıkan
 * oyuncular için bağlantı Transfermarkt aramasına düşer. Kaynak değişirse yalnızca adresler güncellenir.
 * ImportOnStartup: tablo boşsa uygulama açılışında içe aktarma kuyruğa alınır (Hangfire açıkken).
 */
public sealed class TransfermarktOptions
{
    public const string Section = "Transfermarkt";

    public string TeamsCsvUrl { get; set; } = "https://raw.githubusercontent.com/withqwerty/reep/main/data/teams.csv";
    public string PeopleCsvUrl { get; set; } = "https://raw.githubusercontent.com/withqwerty/reep/main/data/people.csv";
    public bool ImportOnStartup { get; set; } = true;
}