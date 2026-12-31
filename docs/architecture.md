# Mimari

Katmanlar, klasör yapısı, kimlik doğrulama ve uç noktalar. Genel bakış için [README](../README.md).

## Proje yapısı

```
MatchForecast/
├── azure-pipelines.yml              CI/CD: main'e push => test => VPS'te deploy (self-hosted agent)
├── docker-compose.yml               yerel: redis + api + web
├── docker-compose.prod.yml          canlı: aynı servisler + cloudflared, açık port yok; web = frontend-angular
├── MatchForecast.slnx               çözüm: Api, Infrastructure, Common, Models, Data, Logger, Tests
├── README.md
├── backend/
│   ├── Dockerfile                   (curl kurulu: compose healthcheck için)
│   ├── MatchForecast.Api/
│   │   ├── Controllers/             Auth, Me, FavoriteLeagues, Password, Matches, Cache, Users, Roles, Groups,
│   │   │                            Permissions, AppSettings, AiUsage, Accuracy, KafkaDlq, Jobs
│   │   ├── Options/                 Absences, Accuracy, Auth, DailyForecast, Forecast, HealthMonitor, Jwt,
│   │   │                            RateLimit
│   │   ├── Services/
│   │   │   ├── AI/                  PoissonMath, CountModels (Dixon-Coles, NB); istemciler Infrastructure'da
│   │   │   ├── Absences/            GeminiAbsenceResearcher (eksik, hakem + VAR, form, dinlenme), SourceLinkChecker
│   │   │   ├── Accuracy/            ResultSettlementWorker, ApiFootballResultProvider, AccuracyReportBuilder
│   │   │   ├── AppSetting/          DatabaseSettings (veritabanı yapılandırma kaynağı)
│   │   │   ├── Forecast/            ForecastService, ForecastStore, ForecastPrompt, ForecastCatalog, ProjectionBuilder,
│   │   │   │                        PredictionSelector, MarketBlender, ForecastDailyLimit, DailyForecastJob,
│   │   │   │                        AiUsageStore
│   │   │   ├── Guest/               GuestAccess, GuestUserBootstrapper, MatchDateAccess
│   │   │   ├── Health/              Database/Redis/Kafka health check'leri, HealthResponseWriter, HealthMonitorService
│   │   │   ├── Kafka/               ForecastPersistenceConsumer, KafkaDlqService (yayıncı Infrastructure'da)
│   │   │   └── Security/            AuthService, JwtTokenService, GoogleIdTokenValidator, PasswordGenerator,
│   │   │                            AdminUserBootstrapper, TokenCleanUpWorker, PermissionPolicyProvider,
│   │   │                            PermissionResolver, AdminGuard
│   │   ├── DependencyInjection.cs   AddApi(): güvenlik, web (OpenAPI, sağlık, dil, CORS), tahmin, Hangfire, arka plan servisleri
│   │   ├── Program.cs               katman kayıtları, açılış işleri ve middleware sırası
│   │   └── appsettings.json
│   ├── MatchForecast.Infrastructure/ dış servis istemcileri (Api buna bağlı, tersi yok)
│   │   ├── DependencyInjection.cs   AddInfrastructure(): istemci, ayar doğrulaması ve TimeProvider kayıtları
│   │   ├── Http/                    HttpResilience (dış çağrılar için retry, devre kesici, zaman aşımı)
│   │   ├── AI/                      IForecastAiClient, AiCompletion, AiUpstreamError; Claude/, Gemini/, Groq/, Ollama/
│   │   ├── Email/                   IEmailSender, SMTP, EmailErrorNotifier, StartupNotificationService
│   │   ├── Links/                   TransfermarktLinks, TransfermarktImportJob
│   │   ├── Redis/                   RedisCacheService, InMemoryRedisCacheService (testler)
│   │   ├── Weather/                 IWeatherProvider, OpenMeteoWeatherProvider
│   │   ├── ApiFootball/             IOddsProvider, ApiFootballOddsProvider, ApiFootballQuota, MarketOdds, PopularLeagues,
│   │   │                            CountryCodes (hakem ülkesi => bayrak kodu)
│   │   ├── Kafka/                   KafkaClientFactory, KafkaForecastPublisher (DB fallback: anahtarlı IForecastStore)
│   │   ├── Persistence/             IForecastStore, ForecastRequestInfo, ForecastView (uygulaması Api'de ForecastStore)
│   │   ├── Referees/                WikidataRefereePhotoProvider (hakem fotoğrafı, Wikimedia Commons)
│   │   ├── FootballSource/          kaynak seçimi, Bzzoiro istemcisi ve çevirisi, numara eşleme
│   │   └── Options/                 Ai, Kafka, OddsProvider, Redis, Smtp, Transfermarkt, Weather
│   ├── MatchForecast.Common/        projeler arası ortak yardımcılar: IstanbulTime (Today, LocalDate),
│   │                                TimeProviderExtensions (GetIstanbulNow, GetIstanbulToday)
│   ├── MatchForecast.Models/        Common/ (Lang, StatMetric, MatchStatus, ...), Request/, Response/ (record DTO'lar)
│   ├── MatchForecast.Data/          Configuration/AppDbContext, Entity/, Migrations/, Seed/ (RoleSeed, PermissionSeed),
│   │                                DependencyInjection.cs (AddData: AppDbContext + app_settings şifreleyicisi)
│   ├── MatchForecast.Logger/        NLog, Middleware/ (Logging, Exception), Notifications/IErrorNotifier
│   └── MatchForecast.Tests/         xUnit birim + WebApplicationFactory entegrasyon testleri (TestAuth)
├── frontend/                        React 19 + Vite
│   └── src/
│       ├── App.tsx, main.tsx, api.ts, types.ts, styles.css
│       ├── AdminView.ts, MatchRoute.ts, Absences.ts, Market.ts
│       ├── i18n/                    i18n.ts, messages.ts, useI18n.ts
│       └── components/              ForecastPanel, MatchList, MatchStatus, StatsTable, LeagueFilter, AdminPanel, ...
│           └── admin/               Users, Roles, Groups, Permissions, Usage, Accuracy, Kafka, Jobs sekmeleri + diyaloglar
└── frontend-angular/                Angular 22 (zoneless, signals)
    └── src/
        ├── index.html, main.ts, styles.css
        └── app/
            ├── app.ts, app.html, app.config.ts
            ├── core/                api.ts, types.ts, admin-view.ts, match-route.ts, absences.ts, market.ts,
            │                        match-status.ts, google.ts, i18n/ (i18n.ts, i18n.service.ts, messages.ts)
            └── components/          forecast-panel, match-list, stats-table, league-filter, auth-panel (.ts + .html),
                                     admin-panel, admin-*-tab, admin-*-dialog (.ts + .html), admin-action.ts
```

**Servis kayıtları (katman bazlı):** her proje kendi `DependencyInjection.cs` dosyasında kayıt yapar; `Program.cs`
bunları sırayla çağırır: `DatabaseSettings.LoadAsync` (ayarlar DB'den) => `AddData` => `AddInfrastructure` => `AddApi`
(iş mantığı, işler, kimlik doğrulama; rate limit `RateLimitingRegistration`'da). Yeni bir dış servis istemcisi
Infrastructure'a eklenir. `Program.cs`'te yalnızca açılış işleri (admin / misafir oluşturma, iş zamanlaması) ve middleware
sırası kalır.

**Dış çağrı dayanıklılığı** (`Infrastructure/Http/HttpResilience.cs`, Microsoft.Extensions.Http.Resilience):
- `AddExternalApiResilience`: API-Football (deneme 30 sn, 1 tekrar — tekrar kotadan yer), Open-Meteo (10 sn, 2 tekrar),
  Wikidata (8 sn, 1 tekrar). Yalnızca GET gibi güvenli metodlar tekrarlanır; 408, 429, 5xx, zaman aşımı ve bağlantı hataları.
- AI istemcilerine (Gemini / Claude / Groq tahmini, Gemini + Google arama ile eksik oyuncu araştırması) bilerek retry
  eklenmez: hata maille bildirilir, genel bir kesintide tekrar yalnızca maliyet doğurur. Tek deneme, 90 sn zaman aşımı.
- Eklenmeyen diğerleri: Ollama (yerel), SourceLinkChecker (SSRF korumalı kaynak denetimi), Web Push (POST, çift bildirim riski),
  Transfermarkt içe aktarma (15 dk'lık tek indirme).
- Devre kesici: 5+ istekte %50 hata => 30 sn açık; bu sürede çağrı beklemeden `BrokenCircuitException` alır.
- Zaman aşımı `TimeoutRejectedException` fırlatır (OperationCanceledException değil); fail-open catch'ler bunu yakalar.
- Olaylar Grafana'da `resilience_polly_strategy_events_total` metriğiyle görünür.

**Saat:** saat tek yerden alınır: `TimeProvider` (DI'da `TimeProvider.System`). Servisler `DateTime.Now` yerine
`clock.GetLocalNow()` / `clock.GetUtcNow()`, gün hesabında `clock.GetIstanbulToday()` kullanır; testlerde sabit saatli bir
`TimeProvider` verilebilir. Bilerek sistem saatinde kalanlar: Kafka DLQ okuma zaman aşımları, hata / açılış maillerindeki
zaman damgası, istek kaydı (ApiFootballRequestLog), kota handler'ı, bellek içi Redis ve hata middleware'i (tanılama).

**Adlandırma:** React bileşenleri PascalCase (`components/admin/` altında), Angular bileşenleri `components/` altında
düz ve kebab-case (`admin-` önekiyle). Kod yorumları **Türkçe**dir; yenileri de öyle yazılmalı.

**Birbirinin kopyası olan dosyalar** (biri değişince diğeri de güncellenmeli):
| React (`frontend/src`) | Angular (`frontend-angular/src/app`) | Fark |
|---|---|---|
| `styles.css` | `../styles.css` (`src/styles.css`) | birebir aynı |
| `types.ts`, `api.ts`, `Absences.ts`, `Market.ts` | `core/types.ts`, `core/api.ts`, `core/absences.ts`, `core/market.ts` | birebir aynı |
| `AdminView.ts` | `core/admin-view.ts` | yalnızca baştaki not |
| `i18n/messages.ts` | `core/i18n/messages.ts` | yalnızca dosya başı |
| `MatchRoute.ts` | `core/match-route.ts` | Angular'da noktalı virgül |
| `Visibility.ts` | `core/visibility.ts` | birebir aynı (sekme gizliyken duran `visibleInterval`) |
| `components/MatchStatus.tsx` | `core/match-status.ts` | yalnızca import satırları |

## Kimlik doğrulama, roller ve yetkiler

- **Giriş:** kullanıcı adı + şifre (PBKDF2), kayıt (`User` rolüyle doğrudan giriş), Google ID token, şifresiz misafir.
  Misafir yalnızca bugünün, bağlandığı ülkenin ligindeki maçları görür (`GuestLeague`: Almanya => Bundesliga, Türkiye => Süper Lig ...);
  ülkenin birinci ligi popüler değilse Premier League, ülke bilinmiyorsa Süper Lig. Ülke `CF-IPCountry` başlığından okunur
  (`RateLimiting:TrustCloudflareHeader` açıkken).
  Şifre sıfırlama bağlantısı e-postayla gelir; başarılı sıfırlama tüm oturumları kapatır.
- **Token'lar:** HS256 access token (`Jwt:ExpiryMinutes`), 64 byte refresh token (SHA-256 ile saklanır, her yenilemede
  değişir; iptal edilmiş bir token tekrar kullanılırsa kullanıcının tüm token'ları iptal edilir). Frontend'ler access
  token'ı bellekte, refresh token'ı `localStorage`'da (`matchforecast.refreshToken`) tutar.
- **Roller:** `Admin`, `User`, `Guest` sistem rolleridir; panelden yeni roller eklenebilir. Kullanıcı rolleri doğrudan
  veya **gruplar** üzerinden alır.
- **Yetkiler:** veritabanındaki satırlardır (`area.action`). Etkin yetkiler = doğrudan ve gruptan gelen tüm rollerin
  yetkileri; **`Admin` tüm yetkilere sahiptir.** JWT'ye `perm` claim'i olarak yazılır; değişiklikler **token yenilenince**
  yansır. Asıl kontrol API'dedir (`[RequirePermission(...)]`, `PermissionPolicy.HasPermission`).
- **Giriş kilitleme:** kullanıcı adı bazında art arda `Auth:MaxFailedLoginAttempts` (5) hatalı şifre veya doğrulama kodu =>
  `Auth:LockoutMinutes` (15) dk kilit (423; doğru şifre de kabul edilmez). Başarılı girişte sayaç sıfırlanır. Admin
  kilidi erken açabilir: `DELETE /api/users/{id}/lockout`.
- **İki adımlı doğrulama (TOTP):** yönetim paneli => Güvenlik sekmesinden kurulur (QR + authenticator kodu, 8 kurtarma
  kodu bir kez gösterilir). Açıksa şifre/Google adımı token yerine `{ twoFactorRequired, twoFactorToken }` döner;
  kod `POST /api/auth/2fa` ile gönderilir. Secret AES-GCM ile şifreli (`AppSettings:EncryptionKey`), kurtarma kodlarının
  yalnızca hash'i tutulur, aynı kod iki kez kabul edilmez. Telefonunu kaybeden kullanıcı için `DELETE /api/users/{id}/2fa`.
- **Kilitlenme koruması:** kimse kendi hesabını pasife alamaz, silemez veya kendi Admin'liğini kaldıramaz; son aktif
  Admin korunur (`AdminGuard`).

**Sistem yetkileri:**

| Anahtar | Panel sekmesi | Verdiği erişim |
|---|---|---|
| `users.view` / `users.manage` | Kullanıcılar | görüntüleme / düzenleme |
| `roles.manage` | Roller | rol CRUD, rol ↔ yetki |
| `groups.manage` | Gruplar | grup CRUD, grup rolleri/üyeleri |
| `permissions.manage` | Yetkiler | yetki CRUD (yalnızca özel yetkiler silinir) |
| `ai-usage.view` | AI kullanımı | AI çağrı/maliyet raporu, API-Football kotası |
| `accuracy.view` | Tahmin isabeti | isabet raporu |
| `kafka.manage` | Kafka DLQ | DLQ listeleme, yeniden işleme, silme |
| `jobs.manage` | Zamanlanmış işler | gece analizinin durumu ve elle çalıştırma |
| `cache.clear` | — | "Önbelleği Sil" düğmesi |
| `forecast.refresh` | — | tahmin uçlarında `refresh=true` |
| `forecast.unlimited` | — | günlük maç limitinden muaf; toplu popüler tahmin ucu |
| `forecast.market` | — | tahmin ekranında piyasa karşılaştırması |
| `matches.any-date` | — | bugün/yarın dışındaki tarihler |
| `app-settings.manage` | — | `/api/app-settings` (yalnızca API) |

Seed yalnızca eksik yetkileri ekler. Varsayılan olarak `User` ve `Guest`'in hiçbir yetkisi yoktur.

**Kodda yeni yetki eklemek:** `PermissionKeys`'e sabit, `PermissionSeed.CreatePermissions`'a satır ekleyin ve endpoint'e
`[RequirePermission(PermissionKeys.X)]` koyun. Migration gerekmez; seed bir sonraki açılışta ekler. Panelde sekmesi
olacaksa iki frontend'de `types.ts` (`PERMISSIONS`) ve `AdminView.ts` (`ADMIN_TABS`) güncellenir.

## Endpointler

`[AllowAnonymous]` olmayan her endpoint `Authorization: Bearer {accessToken}` ister.

| Yöntem | Yol | Açıklama |
|---|---|---|
| GET | `/api/auth/config` | Giriş ekranı ayarları — anonim |
| POST | `/api/auth/token`, `/refresh`, `/google`, `/guest` | Giriş ve token — anonim |
| POST | `/api/auth/register`, `/register/verify` | Kayıt: önce e-postaya 6 haneli kod (202, `Auth:RegistrationCodeMinutes` = 3 dk), kod doğrulanınca hesap açılır ve token döner — anonim |
| POST | `/api/auth/2fa` | Giriş ikinci adımı (twoFactorToken + kod) — anonim |
| POST | `/api/auth/forgot-password`, `/reset-password` | Şifre sıfırlama — anonim |
| POST | `/api/auth/revoke` | Çıkış |
| GET | `/api/me` | Kullanıcı adı, roller, etkin yetkiler |
| GET, PUT, DELETE | `/api/me/favorite-leagues[?league=]` | Favori ligler — misafir hariç |
| GET, POST | `/api/me/2fa` (+ `/setup`, `/enable`, `/disable`, `/recovery-codes`) | Kendi iki adımlı doğrulaması — misafir hariç |
| GET | `/api/matches?date=` | O günün maçları (bugün/yarın; `matches.any-date` ile her gün) |
| GET | `/api/matches/analyzed?date=` | Tahmini önbellekte hazır maç id'leri (✓) |
| GET | `/api/matches/popular?date=&count=` | Popüler liglerden maçlar |
| GET | `/api/matches/popular/forecasts?date=&count=` | Toplu tahmin — `forecast.unlimited` |
| GET | `/api/matches/{id}` | Tek maçın güncel durumu (skor, dakika, İY, stat); canlıda 1 dk önbellek |
| POST | `/api/matches/{id}/second-half` | İkinci yarı analizi (yalnızca devre arasında, maç başına bir kez; üretilmişse aynısı) |
| POST | `/api/ask` | Yapay zekaya soru: kayıtlı analizlerden cevap, yeni tahmin üretmez (`{ question, fixtureId? }`) |
| GET | `/api/matches/{id}/forecast` | Maçın tahmini (günlük limit; `refresh=true` yalnızca `forecast.refresh`) |
| DELETE | `/api/cache` | Redis önbelleğini temizler — `cache.clear` |
| GET, PUT | `/api/football-source` | Futbol veri kaynağı seçimi (API-Football / Bzzoiro) — `app-settings.manage` |
| GET, POST | `/api/football-source/gap` | Bzzoiro'da olmayan seçili takım maçları: durum / şimdi kontrol et — `app-settings.manage` |
| GET | `/api/ai-usage` | AI kullanım raporu + API-Football kotası — `ai-usage.view` |
| GET | `/api/accuracy` | İsabet raporu — `accuracy.view` |
| GET, POST, DELETE | `/api/admin/kafka/dlq[...]` | DLQ listele, yeniden işle, sil — `kafka.manage` |
| GET | `/api/admin/jobs/daily-forecasts` | Gece analizi durumu — `jobs.manage` |
| GET, POST, DELETE | `/api/admin/jobs/popular-teams[/{teamId}]` | Gece analizine her zaman alınan takımlar — `jobs.manage` |
| GET, PUT, DELETE | `/api/admin/match-info[/{fixtureId}]` | Maç bilgilerini elle düzeltme (yayıncı kanalı) — `matches.manage` |
| POST | `/api/admin/jobs/daily-forecasts/run` | Gece analizini hemen çalıştır (✓'i kaldırır, tahminleri yeniden üretir) — `jobs.manage` |
| PUT | `/api/admin/jobs/daily-forecasts/schedule` | Her gün çalışma saatleri `{ "times": ["00:15", "12:15"] }` (1-6) — `jobs.manage` |
| * | `/api/users`, `/api/roles`, `/api/groups`, `/api/permissions` | Yönetim uçları |
| * | `/api/app-settings[/{id}]` | Veritabanındaki ayarlar — `app-settings.manage` |
| GET | `/healthz`, `/healthz/ready` | Sağlık kontrolleri — anonim |

OpenAPI (yalnızca Development): doküman `/openapi/v1.json`, arayüz Scalar `/scalar`. Korunan uçlar için Scalar'daki
"Authentication" alanına `GET /api/auth/token`'dan alınan token ("Bearer " yazmadan) girilir.

**Rate limiting** (sayaçlar Redis'te, sabit pencere — `RedisFixedWindowRateLimiter`; API'nin tüm örneklerinde ortak.
Redis'e ulaşılamazsa kesinti boyunca örnek başına bellek içi sayaç kullanılır. Önbellek temizleme sayaçları silmez.
Aşılırsa `429`):
- Giriş/kayıt/şifre uçları: **IP başına** dakikada 10.
- AI tahmin uçları: **kullanıcı başına** 10 dakikada 30 (ayrıca günlük maç limiti).
- Yapay zeka sohbeti: **kullanıcı başına** (misafirde IP) 10 dakikada 15; tüm site için günde `Ask:DailyCallLimit` (300) AI çağrısı.
- Önbellek temizleme: **tüm istemciler için** 60 dakikada 2.

## Ana sayfa paneli (maç seçilmemişken)

Sağ panel boş kalmaz (`HomePanel.tsx` / `home-panel.ts`, seçim mantığı ortak `Home.ts` / `core/home.ts`):
- **Günün en güçlü 3 tahmini:** başlamamış maçlar içinde olasılığı en yüksek öne çıkan tahminler (`Home.ts strongestPicks`); özet kaydındaki `TopPick`
  alanından gelir, maç başına bir tahmin. Geniş ekranda yan yana, dar ekranda yana kaydırılır; uygun maç yoksa gösterilmez.
- **Nasıl çalışır:** 3 adım; yalnızca öne çıkan maç yokken gösterilir (mobilde gizli).
- **Günün öne çıkan maçları:** popüler maçlardan tahmini hazır ve analizi açık olan en fazla 6 maç; sıra maçın **küresel
  ilgisine** göre (`FeaturedImportance`): tahmin araştırması (aynı Gemini çağrısı, ek maliyet yok) maça 0-100
  `globalInterest` verir (derbi, final, zirve yarışı, kulüplerin küresel taraftar kitlesi; büyük kulübün zayıf rakiple
  maçı orta puan). Puanı olmayan maç (araştırma kapalı / başarısız) puanlıların arkasında, lige göre; eşitse başlama
  saati. Canlı maçta skor + dakika, başlamamışta saat; ikisinde de varsa Türkiye yayıncısı (`BroadcastPages`: A Spor ve beIN SPORTS sayfaları, yoksa araştırma). 1/X/2 olasılık çubuğu, tıklanınca analiz açılır. `GET /api/matches/featured?date=` önbellekten /
  kayıttan okur, AI çağırmaz, günlük analiz hakkından düşmez. Popüler takımlar listesindeki bir takımın maçı (`popular`) büyüklükten önce seçilir, 6 kartın içinde olur; kartlar saat sırasıyla.
  Maç başına küçük özet Redis'te tutulur (`featured:v1:{id}`,
  12 saat; tahmin yeniden kaydedilince silinir); tam tahmin yalnızca özeti olmayan maç için okunur.
- **Maç öncesi kayıt korunur:** maç başladıktan sonra üretilen tahmin ekranda (önbellekten) gösterilir ama `forecasts` tablosundaki maç öncesi tahminin üzerine yazılmaz; isabet hesabı
  varsa maç öncesi tahmini sayar. Maç öncesi tahmini olmayan maç, sonradan üretilen tahminiyle hesaba ve "Son değerlendirilen maçlar"a girer; yalnızca olasılık düzeltmesi (kalibrasyon) onu kullanmaz. Kural iki backend'de aynıdır (`ForecastStore.cs`, `ForecastPersistence.java`).
- **İsabet kartı** ("Son değerlendirilen maçlar"ın altında; geniş ekranda sağ sütun): son 30 günün seçilmiş tahmin isabeti ve en çok tahmin yapılan 4 market. `GET /api/accuracy/summary`
  (giriş yapmış herkes; 1 saat önbellek). 30'dan az sonuçlanan tahmin varsa kart gösterilmez. Sağ sütunda "Son değerlendirilen maçlar"
  5'erli (misafirde 10'arlı) sayfalarla durur.

## Maç adresi

- Maç adresi `/match/<maç numarası>`; `MatchRoute.ts` / `match-route.ts` okur ve yazar (`currentRoute`, `navigate`). Router kütüphanesi yoktur. Yönetim ve hesap `#admin`, `#account` olarak kalır.
- Eski `#match/<numara>` bağlantıları (önceki bildirimler, paylaşılmış mesajlar) aynı maçın yeni adresine çevrilir.
- nginx `/match/<numara>` için tarayıcıya ve arama motorlarına uygulamayı, bilinen önizleme botlarına (WhatsApp, Telegram, X ...) `ShareController`'ın Open Graph sayfasını (`preview=true`) verir.
  Paylaş düğmesi `/m/<numara>` adresini kullanır; o adres bütün botlarda önizleme verir.
- Sayfa giriş ister: adres değişikliği tek başına Google'da maç sayfası çıkarmaz.

## Maç listesi ve telefon alt menüsü

- Hazır tahmini olan satırda en olası sonuç ("MS 1 %57"; iki sonuç eşitse yazılmaz) ve ikinci satırda en güçlü tahmin. Üç olasılık öne çıkan maç kartında ve maç sayfasındadır. Canlı maç varken üst bardaki "Canlı" düğmesi listeyi canlı maçlarla sınırlar.
- Telefonda (≤ 760 px) altta sabit menü (`TabBar.tsx` / `tab-bar.ts`): Ana sayfa, Maçlar, Bana Sor, Favoriler, Hesabım (misafirde hesap menüsü açılır).

## Haftalık fikstür (`FixtureCalendarWorker`)

Popüler liglerin (`PopularLeagues`) ve popüler takımların önümüzdeki maçları bir JSON dosyasında tutulur (`FixtureCalendar:Path`);
"Bana Sor" buradan okur.
- Haftada bir gece (03:00-06:00) yenilenir; dosya yoksa uygulama açıldıktan 2 dakika sonra oluşturulur. AI kullanılmaz.
- Gün başına bir API-Football isteği: 37 gün için haftada 36 istek. Günlük kotada `MinRemainingQuota` (100) istek kalınca durur.
- Alınamayan günün maçları önceki dosyadan korunur, güncelleme ertesi gece yeniden denenir. Hiç gün alınamazsa dosya değişmez.
- Bugün ve yarın her zaman güncel maç listesinden okunur; ertelenen maç eski saatiyle görünmez.
- Elle yenilemek: `dotnet run --project backend/MatchForecast.Api -- --update-fixtures` (uygulama başlamaz, veritabanına yazılmaz).

## Bana Sor (`AskService`)

Soruyu projenin kendi kayıtlarıyla cevaplar (RAG). Vektör veritabanı yoktur: kayıtlar yapılandırılmıştır (maç, takım, tarih)
ve gün içinde değişir; ada ve tarihe göre arama kesin sonuç verir.
1. **Maçı bul** (AI'sız, `TeamMentions`): "bu maç" ekrandaki maçtır; takım adı dünün, bugünün ve yarının maçlarında, orada
   yoksa haftalık fikstür dosyasında (yarından sonraki maçlar), orada da yoksa son 120 günün kayıtlarında aranır. "Ne zaman",
   "sonraki maçı" sorusuna sıradaki maç, "fikstürü" sorusuna sıradaki en çok 5 maç verilir.
   Altyapı, ikinci takım ve kadın takımları ("Fenerbahçe U19", "Barcelona B", "Arsenal W") yalnızca soruda yazılırsa aranır. "bugün" gibi genel soruda günün analizi hazır maçları (en çok 15) alınır.
2. **Tahmini oku:** önce Redis (`forecast:v6:{id}`), yoksa `forecasts` tablosu.
3. **Tahmin yoksa** maçın tarihi ve saati söylenir, analizin maç günü hazır olacağı belirtilir; sohbet kimse için analiz başlatmaz. Soru
   geçmişle ilgiliyse ya da takımın yakın maçı yoksa son 6 maçı (tahmin + sonuç) eklenir.
4. **Kayıt yoksa** AI çağrılmaz, hazır cevap döner. Yalnızca selam, hâl hatır ya da teşekkür olan mesaja da (`SmallTalk`) AI'sız cevap verilir.
5. **Cevabı yaz** (`AskPrompt`): model yalnızca bulunan kayıtları görür. Cevap `ask:v1:{prompt özeti}` ile
   `Ask:CacheMinutes` (30) saklanır; tahmin, kadro ya da skor değişince anahtar da değişir.

Maç açıkken pencerenin üstünde maçın adı yalnızca okunur; soruda başka bir takım adı geçiyorsa o takımın maçına bakılır. Sıradaki maç bugün ya da yarın
değilse cevap, araya başka bir maç eklenebileceğini de söyler. İstekteki `team` (`home` / `away`) alanını arayüz artık göndermez; eski sürümü açık sayfalar için
durur. "Yeni sohbet" konuşmayı temizler; konuşma sunucuda saklanmaz.

Erişim tahmin ekranıyla aynıdır: misafir yalnızca bugünün izinli maçları; önbellekte olmayan açık maç günlük haktan düşer.
Piyasa karşılaştırması ve ikinci yarı analizi yetkiye bağlı olduğu için modele verilmez. Çağrılar `ai_usages`'a `Ask` olarak
yazılır ve `Ai:DailyCallLimit`'e sayılmaz. `Ask:Enabled=false` sohbeti kapatır (503). Düşünme seviyesi yalnızca sohbet için `Ask:ThinkingLevel` (varsayılan `minimal`); tahminler
`Ai:Gemini:ThinkingLevel` kullanır.

## Çoklu dil (TR / EN / DE)

- Site adı: TR **"Maç Analiz"**, EN **"Match Forecast"**, DE **"Spielanalyse"**. Öncelik `?lang=` > `localStorage` (kullanıcının seçimi) > bağlanılan
  ülke (Türkiye => Türkçe, Almanya => Almanca, diğer => İngilizce; `GuestAccess.DefaultLang`, `GET /api/auth/config` `defaultLang`)
  > tarayıcı dili (ülke bilinmiyorsa).
- Arayüz metinleri `messages.ts`'tedir (iki frontend'de aynı); anahtar önce `tr`'ye eklenir, `en` eksikse derleme hata verir.
- Backend mesajları `Lang.T("Türkçe", "English", "Deutsch")` (Almancası verilmeyen metin İngilizce döner); tahminler iki dilli üretilir.