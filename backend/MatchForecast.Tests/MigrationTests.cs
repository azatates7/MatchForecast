using MatchForecast.Data.Configuration;
using Microsoft.EntityFrameworkCore;

namespace MatchForecast.Tests;

/*
 * Eksik migration kontrolü. Entity / AppDbContext değişip migration oluşturulmazsa açılıştaki MigrateAsync (DatabaseSettings) EF Core 9+ ile hata verir ve API hiç açılmaz; pipeline yine de yeşil görünür.
 * Kontrol mevcut modeli son migration'ın snapshot'ıyla (AppDbContextModelSnapshot) karşılaştırır: veritabanına bağlanmaz, bağlantı dizesi yalnızca Npgsql sağlayıcısının modeli kurması içindir. Uygulamayla aynı ayarlar (AppDbContext.UseDatabase: şema, migration geçmişi tablosu) kullanılır; InMemory sağlayıcı burada işe yaramaz.
 */
public class MigrationTests
{
    [Fact]
    public void Model_HasNoPendingChanges()
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        AppDbContext.UseDatabase(builder, "Host=localhost;Database=migration_check");
        using var db = new AppDbContext(builder.Options);

        Assert.False(db.Database.HasPendingModelChanges(),
            "Modelde migration'ı oluşturulmamış değişiklik var. Oluşturun: " +
            "dotnet ef migrations add <Ad> --project MatchForecast.Data --startup-project MatchForecast.Api");
    }
}