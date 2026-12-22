# Kod standartları

Yeni yazılan ve değiştirilen koda uygulanır. Dokunulmayan eski kod yalnızca bu kurallar için yeniden biçimlendirilmez.
Biçim kuralları kökteki `.editorconfig` dosyasındadır; IDE'ler (Visual Studio, Rider, VS Code + EditorConfig eklentisi) okur.

## Denetim betiği

Yazım kurallarının hepsi tek betiktedir: `scripts/code-style.py` (Java, .NET, React, Angular, Python; belgeler ve yapılandırma da taranır).
`check.sh` her çalıştığında çağırır.

| Kural (`--rule`) | Zorunlu | Yalnızca uyarı |
|---|---|---|
| `questions` | hepsi | |
| `layout` | Java, .NET, Python | React, Angular |
| `comments` | .NET, React, Angular, Python | Java |
| `arrow` | | hepsi |
| `naming` | | hepsi |

- Uyarı olan kurallarda eski kod henüz çevrilmemiştir; betik sayısını yazar ama hata vermez.
- `--apply` tek başına yalnızca zorunlu kuralları düzeltir. Uyarı olan bir kuralı uygulamak için adı yazılmalıdır: `--rule arrow --apply`.
- `--all --apply` zorunlu ve uyarı olan bütün kuralları tek komutla düzeltir; önce `--all --diff` ile bakılır, sonra derleyip testler çalıştırılır.
- `--lang java|net|react|angular|python|other` ve yol vererek daraltılır; `--diff` dosyaya dokunmadan gösterir, `--list` uyarı olan dosyaları listeler.
- Bir dilin eski kodu çevrilince betikteki `ENFORCED` tablosuna eklenir.

## Yorumlar ve dokümantasyon

**Soru işareti:** arayüz metinlerinde ve yorumlarda soru işaretinden önce boşluk bırakılır ("Juventus neden favori ?",
"Devam edilsin mi ?"); TR ve EN metinlerde, kodda, .md / .json / .properties dosyalarında aynı. Kodun kendisi (`?.`, `??`,
`a ? b : c`, `string?`) bu kurala girmez. Denetim: `code-style.py --rule questions`.

**Ok işareti:** ok karakteri (U+2192) kullanılmaz, `=>` yazılır ("tabii spor" => "Tabii Spor"); yorum, belge, log ve arayüz
metinlerinde aynı. C# XML yorumunda (`///`) ve HTML metninde `=&gt;`, React JSX metninde `{'=>'}` yazılır. Kural yeni ve değiştirilen
satırlara uygulanır; eski satırlar topluca çevrilmedi. Denetim: `code-style.py --rule arrow` (yalnızca uyarır), önizleme: `--diff`,
düzeltme: `--rule arrow --apply` (istenirse yalnızca verilen yollar).

**`<summary>`**
- Bir cümle hiçbir zaman iki satıra bölünmez; her tamamlanmış cümle kendi `///` satırındadır.
- `<summary>` ve `</summary>` etiketleri her zaman kendi satırındadır; tek cümlelik açıklama da üç satır yazılır
  (`/// <summary>`, `/// Cümle.`, `/// </summary>`). `/// <summary>Cümle.</summary>` biçimi kullanılmaz.
- `<param>` / `<returns>` yazılmaya devam edilir, kaldırılmaz: metotlarda her parametre ve dönüş değeri için; primary
  constructor parametresinden oluşan alanda (ör. `_clock`) da yapıcı parametresi `<param>`, sınıf `<returns>` ile yazılır.
- Her `///` bloğu `<summary>` ile başlar; yalnızca `<param>` içeren blok yazılmaz (IDE ipucunda tipin ne olduğu görünmez).
  Bir parametre belgelendiyse hepsi belgelenir (eksik olan CS1573 uyarısı verir).
- Tek cümlelik `<param>` / `<returns>` tek satırdır. Birden fazla cümleyse `<summary>` gibi yazılır: etiketler kendi
  satırında, her cümle ayrı `///` satırında.
- Ek açıklama `<remarks>` içine yazılır; aynı bilgi bir de `/* */` yorumunda tekrarlanmaz.
- `<` ve `>` XML'de etiket sayılır; metinde `&lt;` / `&gt;` yazılır (ör. `IOptions&lt;T&gt;`), yoksa CS1570 uyarısı çıkar.
- `///` yalnızca tanımların (sınıf, metot, alan, özellik) üstüne yazılır; metot gövdesinde `//` kullanılır.
- Public / internal üyelerde zorunlu; private üyelerde davranış koddan anlaşılmıyorsa (fail-open kararı, maliyet koruması, sınır değerleri) yazılır.

```csharp
/// <summary>
/// Kanal adı tek biçimde: kelime başları büyük ("tabii spor" => "Tabii Spor"); bilinen kısaltmalar (TRT, TNT…) korunur.
/// Invariant: Türkçe kuralla "TIVIBU" => "tıvıbu" olmasın.
/// </summary>
/// <param name="name">Kanal adı</param>
/// <returns>Biçimlenmiş kanal adı</returns>
public static string BroadcasterName(string name) => ...
```

**Yorum satırları (`///`, `/* * */`, art arda `//`; backend ve frontend):** cümlenin devamı aynı satırda kalır, küçük harfle
alt satıra geçmez. Satır uzunluğu için cümle bölünmez; madde (`- `) ve yeni cümle yeni satırda başlayabilir.

```csharp
// Yanlış
/*
 * - Hesap ayrıntılı raporla aynıdır (AccuracyReportBuilder); sonuç 1 saat önbellekte tutulur (her sayfa açılışında 30
 *   günlük tahminler okunmasın). Redis yoksa her istekte hesaplanır.
 */

// Doğru
/*
 * - Hesap ayrıntılı raporla aynıdır (AccuracyReportBuilder); sonuç 1 saat önbellekte tutulur (her sayfa açılışında 30 günlük tahminler okunmasın). Redis yoksa her istekte hesaplanır.
 */
```

Denetim: `code-style.py --rule comments`. `<summary>` / `<remarks>` etiketlerini
kendi satırına ayırır, devam satırlarını üst satıra ekler; yalnızca yorum satırlarına dokunur. Kapsam: backend `.cs`, backendv2 `.java`,
frontend ve frontend-angular `src` altındaki `.ts`, `.tsx`, `.css`. Üst satır nokta, soru, ünlem ya da iki noktayla bitiyorsa
ya da alt satır madde, etiket, kod (`x = 1;`, `foo(bar)`, `return x;`) veya hizalanmış tablo satırıysa birleştirmez. Üst satır
virgül ya da noktalı virgülle bitip alt satır küçük harfle başlıyorsa aynı cümledir, birleştirilir:

```csharp
// Yanlış
 * - İlk bakış (30 dk'dan fazla kala): FirstCheckKey alınabildiyse resmi 11'e bakılır;
 *   alınamadıysa (zaten bakıldı) API'ye sorulmadan atlanır.
// Doğru
 * - İlk bakış (30 dk'dan fazla kala): FirstCheckKey alınabildiyse resmi 11'e bakılır; alınamadıysa (zaten bakıldı) API'ye sorulmadan atlanır.
``` Tırnakla başlayan
satır, üst satır cümlenin ortasında bittiyse devam sayılır ("... yalnızca formu taşıyan" + `"bilgi alınamadı" raporu ...`).

**İlk harf büyük:** yorumun ilk karakteri harfse büyük harftir (Türkçe kuralıyla `i` => `İ`, `ı` => `I`); tam satır yorumlarda,
`/* */` bloklarında, madde başından (`- `) sonra ve satır sonundaki yorumlarda (`return null; // Bilinmeyen harf`) aynı.
Backend, frontend ve `scripts` / `.githooks` (`#` yorumları) için geçerlidir. Yorum bir kod adıyla başlıyorsa olduğu gibi kalır
(`// cancellationToken iletilir`, `// onSwipe true dönerse`, `// null: bilinmiyor`); `code-style.py` ilk kelime aynı dosyanın
kodunda geçiyorsa, büyük harf / rakam / işaret içeriyorsa ya da sık kod kelimesiyse (`npm`, `dotnet`, `img`…) dokunmaz.

```csharp
// Yanlış
return null; // bilinmeyen harf, sonuçlara güvenilmez
// Doğru
return null; // Bilinmeyen harf, sonuçlara güvenilmez
```

**Sınıf açıklaması:** sınıfın ne olduğu tek satır `<summary>`, madde madde tasarım kararları `<remarks>` içinde.

```csharp
/// <summary>
/// Maç günü Gemini'nin Google aramasıyla iki takımın eksik oyuncularını, hakemini ve formunu çıkarır.
/// </summary>
/// <remarks>
/// - Maç gününe Absences:PreliminaryDaysAhead günden fazla varsa arama yapılmaz ("Pending").
/// - Fail-open: kapalı, anahtar yok, kota veya geçersiz cevap => "Unavailable"; tahmin akışı durmaz.
/// </remarks>
public sealed class GeminiAbsenceResearcher(...)
```

**Dil:** yorumlar Türkçe; log mesajları ve exception metinleri İngilizce; kullanıcıya dönen metinler iki dilli
(`Lang.T(tr, en)`, frontend'de `messages.ts`).

## Biçim (C#)

- Dosya kapsamlı namespace: `namespace MatchForecast.Api.Services.Forecast;`
- `using`: `System` önce, alfabetik; gereksiz `using` bırakılmaz.
- Süslü parantez yeni satırda (Allman); tek satırlık `if` gövdesinde süslü parantez zorunlu değil.
- **if / else / return yazımı** (`code-style.py --rule layout`; .NET, Java ve Python'da zorunlu, TypeScript'te uyarı):
  - `if`, `else if` ve `else` gövdesi kendi satırındadır: `if (x) return;` yazılmaz.
  - `if` / `else` zinciri bittikten sonra aynı girintide başka bir deyim geliyorsa araya bir boş satır konur.
  - `return`'den önce aynı girintide başka bir deyim varsa araya bir boş satır konur (bloğun ilk satırıysa, öncesinde yorum
    ya da `case` etiketi varsa ve tek satırlık `if` / `else` gövdesiyse konmaz).

  ```csharp
  if (updated is null)
      return;

  if (RecentForm.NextMatch(next, match) is { } nextMatch)
      updated = updated with { NextMatch = nextMatch };

  if (i >= 0)
      form[i] = updated;
  else
      form.Insert(0, updated);

  return form;
  ```
- Satır sonunda boşluk yok, dosya sonunda yeni satır var, girinti 4 boşluk (frontend ve yapılandırma 2).
- Adlandırma: private alan `_camelCase`, sabit ve `static readonly` `PascalCase`, async metot `...Async`
  (controller eylemleri ve testler hariç).
- **Kısaltılmış ad yok:** değişken ve parametre adları tam yazılır. `CancellationToken` her yerde `cancellationToken`
  (`ct`, `token`, `cancel` değil; yalnızca `BackgroundService.ExecuteAsync`'in `stoppingToken`'ı ve kullanılmayan `_`
  kalır), `CancellationTokenSource` `cancellationTokenSource` (`cts` değil), saat dilimi `timeZone` (`tz` değil). XML
  belgesindeki `<param name="...">` / `<paramref name="..." />` de aynı adla yazılır. Denetim:
  `code-style.py --rule naming` (yalnızca uyarır), .NET kodunu düzeltmek: `--rule naming --apply`; diğer dillerdeki tanımlar ve yorum içinde kalan
  kısaltmalar ("tz'ye göre") elle düzeltilsin diye listelenir.

  ```csharp
  // Yanlış
  public async Task<Report> LoadAsync(int fixtureId, CancellationToken ct)
  {
      var tz = Uri.EscapeDataString(options.Value.Timezone);
  // Doğru
  public async Task<Report> LoadAsync(int fixtureId, CancellationToken cancellationToken)
  {
      var timeZone = Uri.EscapeDataString(options.Value.Timezone);
  ```

## Backend

- **Saat:** `DateTime.Now` / `DateTimeOffset.UtcNow` yerine DI'daki `TimeProvider`: `clock.GetLocalNow()`, `clock.GetUtcNow()`,
  gün hesabında `clock.GetIstanbulToday()`. Bilerek sistem saatinde kalanlar `docs/architecture.md` => Saat.
- **İptal:** her async metot `CancellationToken` alır ve alt çağrılara iletir. Yarıda kalmaması gereken kayıt yazımında bilerek
  `CancellationToken.None` kullanılır ve nedeni yorumda yazılır.
- **Fail-open:** dış servis hatası (Gemini, API-Football, Redis, SMTP, push) ana akışı durdurmaz; Warning loglanır, boş /
  "Unavailable" sonuç döner. Desen:
  `catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)`
- **Loglama:** mesaj şablonu + parametre (`"Fixture {FixtureId} ..."`), string interpolation yok. Yeni gizli alan
  (token, sır, anahtar) `LoggingMiddleware.SensitiveFields` listesine eklenir.
- **Ayarlar:** her grup bir `XxxOptions` sınıfı ve `Section` sabiti; kritik olanlarda `ValidateOnStart`. Gizli değerler repoda,
  `appsettings*.json`'da ve repodaki `.env`'de durmaz: app_settings (şifreli) veya sunucudaki `.env`.
- **Katmanlar:** yeni dış servis istemcisi Infrastructure'a ve `AddInfrastructure`'a; iş mantığı Api'de; Data yalnızca EF.
  Kayıtlar her projenin `DependencyInjection.cs` dosyasında (Api: `AddApi`); `Program.cs`'e servis kaydı eklenmez.
- **Dış HttpClient:** veri okuyan yeni istemci `AddExternalApiResilience` ile kaydedilir; `HttpClient.Timeout` elle
  verilmez, süreyi hat yönetir. Kota tutan istemcide hat kota handler'ından önce eklenir. Ücretli / kotalı POST
  çağrılarına (AI, bildirim, ödeme) retry eklenmez; bunlarda yalnızca `HttpClient.Timeout` verilir.
- **Nullable:** tüm projelerde açık; `!` yalnızca gerçekten null olamayan yerde ve kısa gerekçeyle.
- **Yeni dosya:** oluşturmadan önce aynı adda dosya olup olmadığı aranır (`MatchDay.cs` olayı).

## Testler

- Yeni davranış ve düzeltilen hata en az bir testle gelir.
- Ad: `Metot_Durum_Sonuç` (ör. `BroadcasterName_UsesTitleCaseAndKeepsAcronyms`).
- Saate bağlı testte sabit saatli `TimeProvider`; dış servisler fake / mock, testler internete çıkmaz.

## Frontend (React + Angular)

- **Ortak dosyalar:** `scripts/check-shared.sh` listesindeki dosyalar iki projede birebir aynı; değişiklik React'te yapılır,
  Angular'a kopyalanır.
- **i18n:** her yeni metin `messages.ts`'te `tr` ve `en` anahtarıyla; bileşende sabit metin yok.
- **CSP:** satır içi `<script>` ve olay özniteliği yok; stil yalnızca bağlama ile (`style={{}}`, `[style.x]`).
- **Tarayıcı depolaması:** `localStorage` erişimi `try/catch` içinde (gizli mod, kota).
- **Erişilebilirlik:** simge düğmelerde `aria-label`, açılır panellerde `aria-expanded`, dekoratif SVG'de `aria-hidden`.
- **Biçim:** Angular'da `.prettierrc` (100 karakter, tek tırnak). React'te biçim aracı yok; mevcut stil (noktalı virgülsüz,
  tek tırnak) korunur.

## Commit ve iş akışı

- Commit mesajı İngilizce, önekli: `feat:`, `fix:`, `refactor:`, `docs:`, `test:`, `chore:`.
- Push öncesi `scripts/check.sh` (`.githooks/pre-push`); bir kez etkinleştir: `git config core.hooksPath .githooks`.
- Pipeline kırmızıyken yeni iş birleştirilmez.