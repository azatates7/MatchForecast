# MatchForecast (Maç Analiz)

Günün futbol maçlarını API-Football'dan çeker. Her maç için yapay zekadan istatistik **beklentilerini** (ev/deplasman
golü, ilk yarı golü, korner, sarı/kırmızı kart, penaltı) ister; bunları sayım modelleriyle (Dixon-Coles düzeltmeli
Poisson, negatif binom) olasılığa çevirir ve gerçekleşme olasılığı en yüksek **10 tahmini** istatistik tablosuyla
birlikte listeler (ör. "İY 0.5 Üst", "MS 1", "2.5 Alt", "KG Var", "2Y 0.5 Üst"). Yapay zeka bahis seçmez; olasılıklar ve
tahmin listesi kodda hesaplanır. Tahminden önce aynı maç için web araması yapılır (eksik oyuncular, hakem, form,
dinlenme). Hiçbir şey girişsiz görünmez (kullanıcı adı/şifre, Google veya şifresiz misafir girişi).

| Katman | Teknoloji |
|---|---|
| Backend | .NET 10 Web API (controller'lar): `backend/MatchForecast.Api`, `.Common`, `.Models`, `.Data`, `.Logger`, `.Tests` |
| Frontend | Angular 22, signals + standalone (`frontend-angular`, **canlıda bu**) veya React 19 + Vite (`frontend`); arayüz birebir aynı |
| Veritabanı | Supabase (PostgreSQL), EF Core + Npgsql, tablolar `matchforecast` şemasında |
| Önbellek | Redis (`StackExchange.Redis`); kapalıyken API çalışmaya devam eder, yalnızca önbellek devre dışı kalır |
| Mesajlaşma | Kafka (`Confluent.Kafka`, isteğe bağlı, `Kafka:Enabled`); tahmin kayıtları `forecast.generated` topic'i üzerinden DB'ye yazılır, DLQ yönetim panelinden izlenir |
| Zamanlanmış işler | Hangfire (`Hangfire.AspNetCore` + `Hangfire.PostgreSql`, Supabase `hangfire` şeması; testlerde `Hangfire.InMemory`; 2 worker): gece maç analizi ve maç öncesi tekil yenileme; çalışma geçmişi `job_runs` tablosunda |
| Veri | API-Football (api-sports.io v3, Pro plan): `/fixtures` (maçlar, canlı skor, sonuçlar), `/odds` (piyasa karşılaştırması) |
| Yapay zeka | `Ai:Provider` ile seçilir: Gemini, Claude, Groq veya Ollama (canlıda Groq, `openai/gpt-oss-120b`). Eksik oyuncu / hakem / form araması Gemini + Google Search ile |
| Kimlik / yetki | JWT + dönen refresh token; veritabanındaki roller, gruplar ve yetkiler; yönetim paneli |
| İzleme | `/healthz`, `/healthz/ready`; durum değişince e-posta (`HealthMonitorService`); dışarıdan UptimeRobot |
| Altyapı | Docker (çok aşamalı imajlar), `docker-compose.yml` / `docker-compose.prod.yml` (Cloudflare Tunnel), Azure Pipelines |

---

## ⚠ Durum: doğrulanmayı bekleyen değişiklikler

Son backend değişiklikleri NuGet erişimi olmayan bir ortamda yazıldı; `dotnet build` / `dotnet test` ile yerelde
çalıştırılıp doğrulanmalı. Frontend'ler (React `tsc`, Angular production build) derlendi.

1. `dotnet restore` (yeni paketler: `Hangfire.AspNetCore 1.8.17`, `Hangfire.InMemory 1.0.0`, `QRCoder 1.6.0`), sonra
   `dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj`.
2. **Migration `AddMatchResultYellowCards`** henüz üretilmediyse (`match_results` tablosuna sarı kart kolonları):
   ```bash
   cd backend
   dotnet ef migrations add AddMatchResultYellowCards --project MatchForecast.Data --startup-project MatchForecast.Api
   ```
3. **Migration `AddAccountSecurity`** (giriş kilitleme ve iki adımlı doğrulama kolonları, `users` tablosu):
   ```bash
   dotnet ef migrations add AddAccountSecurity --project MatchForecast.Data --startup-project MatchForecast.Api
   ```
   Beklenen: `failed_login_count` (int, 0), `lockout_end_at`, `two_factor_enabled` (bool, false), `two_factor_secret`
   (200), `two_factor_recovery_codes` (1000), `two_factor_last_used_step` (bigint).
4. **Migration `AddJobRuns`** (iş çalışma geçmişi, `job_runs` tablosu):
   ```bash
   dotnet ef migrations add AddJobRuns --project MatchForecast.Data --startup-project MatchForecast.Api
   ```
   Beklenen: `id` (bigint), `job` (50), `started_at`, `finished_at`, `force`, `triggered_by` (50), `total`, `generated`,
   `already_cached`, `failed` (text[]); indeks (`job`, `started_at`).
5. **Migration `AddTransfermarktLinks`** (Transfermarkt bağlantı eşleştirmesi, `transfermarkt_links` tablosu):
   ```bash
   dotnet ef migrations add AddTransfermarktLinks --project MatchForecast.Data --startup-project MatchForecast.Api
   ```
   Beklenen: `id`, `kind` (10), `api_football_id`, `transfermarkt_id`, `name` (200), `imported_at`; tekil indeks (`kind`, `api_football_id`).
   Ardından **Migration `AddTransfermarktNameKey`**: `name_key` (200) sütunu, (`kind`, `name_key`) indeksi; (`kind`, `api_football_id`)
   indeksi tekil olmaktan çıkar (API-Football numarası bilinmeyen kulüpler 0 ile tutulur).
   ```bash
   dotnet ef migrations add AddTransfermarktNameKey --project MatchForecast.Data --startup-project MatchForecast.Api
   ```
6. **Migration `AddForecastRequests`** (tahmin işlem kaydı, `forecast_requests` tablosu):
   ```bash
   dotnet ef migrations add AddForecastRequests --project MatchForecast.Data --startup-project MatchForecast.Api
   ```
   Beklenen: `unique_number` (bigint, `GENERATED ALWAYS AS IDENTITY`, PK, 1'den başlar), `unique_id` (uuid, tekil indeks),
   `requested_at`, `initiated_by` (100), `fixture_id` (indeks), `match_start_date`, `match_result_score` (10, null olabilir),
   `kind` (20, varsayılan `'Generated'`); `requested_at` indeksi. `AddForecastRequests` daha önce oluşturulup **uygulanmadıysa**
   `dotnet ef migrations remove` ile silinip yeniden oluşturulur; **uygulandıysa** ayrıca `AddForecastRequestKind` eklenir.
7. Doğrulanacak özellikler: günlük maç limiti, piyasa karşılaştırması (yalnızca admin), gece maç analizi ve
   "Zamanlanmış işler" sekmesi, ikinci yarı gol / penaltı istatistikleri, "Günün seçilen maçları" filtresi.

---

## Hızlı başlangıç

```bash
# 0) Redis (yerel)
docker run -d -p 6379:6379 redis:7-alpine

# 1) Backend
cd backend/MatchForecast.Api
dotnet user-secrets set "ConnectionStrings:Supabase" "Host=...;Port=5432;Database=postgres;Username=...;Password=...;SSL Mode=Require"
dotnet user-secrets set "AppSettings:EncryptionKey" "$(openssl rand -base64 32)"   # kaybetmeyin
dotnet user-secrets set "OddsProvider:ApiKey" "<api-sports anahtarı>"
dotnet user-secrets set "Ai:Provider" "Gemini"                                    # Gemini | Claude | Groq | Ollama
dotnet user-secrets set "Ai:Gemini:ApiKey" "<anahtar>"                            # veya Ai:Claude:ApiKey / Ai:Groq:ApiKey / Ai:Ollama:*
dotnet user-secrets set "Jwt:SecretKey" "<en az 32 rastgele karakter>"
dotnet user-secrets set "Smtp:Password" "<Gmail uygulama şifresi>"                 # gerekmiyorsa Smtp:Enabled=false
dotnet user-secrets set "Admin:UserName" "admin"                                  # ilk Admin, bir kez oluşturulur
dotnet user-secrets set "Admin:Email" "<e-posta>"
dotnet user-secrets set "Admin:Password" "<şifre>"
dotnet run                                                                        # http://localhost:5080, Swagger: /swagger

# 2) Frontend (ayrı terminal) — biri yeterli
cd frontend-angular && npm install && npm start                                   # http://localhost:4200
cd frontend && npm install && npm run dev                                         # http://localhost:5173
```

İsteğe bağlı ayarlar:
- `Auth:GoogleClientId` — boşsa Google düğmesi gösterilmez.
- `Auth:PasswordResetUrl` — sıfırlama bağlantısının açılacağı frontend adresi (varsayılan `http://localhost:4200/`).
- `Guest:UserName`, `Guest:Email` (+ isteğe bağlı `Guest:Password`) — paylaşılan misafir hesabı. Yalnızca
  env/user-secrets'tan okunur, `app_settings`'e kopyalanmaz.
- `Absences:Enabled=true` — tahminden önce web araması (eksik oyuncu, hakem, form, dinlenme). Gemini anahtarı gerekir.
- `DailyForecast:Enabled=false` — gece maç analizini (Hangfire) kapatır.

Redis yoksa API çalışır ama hiçbir şey önbelleğe alınmaz ve önbellek temizleme 503 döner.
`ConnectionStrings:Supabase` yoksa API açılır ama giriş/kayıt çalışmaz.

### Ayarlar veritabanında (`app_settings`)

Açılışta migration'lar otomatik uygulanır ve ayarlar `app_settings` tablosundan okunur. İlk çalıştırmada
appsettings.json / user-secrets / ortam değişkenlerindeki değerler tabloya kopyalanır; sonrasında **veritabanındaki
değer geçerlidir** (`.env`'yi değiştirmek tek başına yetmez).
- Ortamda kalması gereken yalnızca iki değer vardır: `ConnectionStrings:Supabase` ve `AppSettings:EncryptionKey`
  (32 byte base64; kaybolursa şifreli satırlar okunamaz).
- API anahtarları, şifreler ve JWT anahtarı AES-256-GCM ile şifreli saklanır, API yanıtlarında maskelenir
  (`GET /api/app-settings/{id}?reveal=true` ile açık hali).
- Değişiklik `/api/app-settings` (`app-settings.manage`) ile yapılır ve **yeniden başlatınca** geçerli olur.
  `DELETE` = varsayılana dön (bir sonraki açılışta dosya/secrets/env'den yeniden kopyalanır).
- Örnek: gece analizinin saatini değiştirmek için `DailyForecast:Cron` satırı güncellenip API yeniden başlatılır.
- Bağlantı dizesi yoksa (CI testleri) bu adım atlanır.

---

## Proje yapısı

```
MatchForecast/
├── azure-pipelines.yml              CI/CD: main'e push → test → VPS'te deploy (self-hosted agent)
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
│   │   ├── Program.cs
│   │   └── appsettings.json
│   ├── MatchForecast.Infrastructure/ dış servis istemcileri (Api buna bağlı, tersi yok)
│   │   ├── AI/                      IForecastAiClient, AiCompletion, AiUpstreamError; Claude/, Gemini/, Groq/, Ollama/
│   │   ├── Email/                   IEmailSender, SMTP, EmailErrorNotifier, StartupNotificationService
│   │   ├── Links/                   TransfermarktLinks, TransfermarktImportJob
│   │   ├── Redis/                   RedisCacheService, InMemoryRedisCacheService (testler)
│   │   ├── Weather/                 IWeatherProvider, OpenMeteoWeatherProvider
│   │   ├── ApiFootball/             IOddsProvider, ApiFootballOddsProvider, ApiFootballQuota, MarketOdds, PopularLeagues,
│   │   │                            CountryCodes (hakem ülkesi → bayrak kodu)
│   │   ├── Kafka/                   KafkaClientFactory, KafkaForecastPublisher (DB fallback: anahtarlı IForecastStore)
│   │   ├── Persistence/             IForecastStore, ForecastRequestInfo, ForecastView (uygulaması Api'de ForecastStore)
│   │   ├── Referees/                WikidataRefereePhotoProvider (hakem fotoğrafı, Wikimedia Commons)
│   │   └── Options/                 Ai, Kafka, OddsProvider, Redis, Smtp, Transfermarkt, Weather
│   ├── MatchForecast.Common/        projeler arası ortak yardımcılar: IstanbulTime (Today, LocalDate)
│   ├── MatchForecast.Models/        Common/ (Lang, StatMetric, MatchStatus, ...), Request/, Response/ (record DTO'lar)
│   ├── MatchForecast.Data/          Configuration/AppDbContext, Entity/, Migrations/, Seed/ (RoleSeed, PermissionSeed)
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
| `components/MatchStatus.tsx` | `core/match-status.ts` | yalnızca import satırları |

---

## Nasıl çalışır

1. **Maçlar:** `ApiFootballOddsProvider` günün maçlarını çeker (canlı maç varsa liste önbelleği 1 dk), bitmiş maçları
   eler. Canlı maçlarda skor ve dakika listede ve tahmin başlığında görünür; frontend listeyi canlı maç varken periyodik
   yeniler. Listede Türkiye Süper Lig grubu her zaman en üstte gösterilir.
2. **Araştırma** (`Absences:Enabled`): `GeminiAbsenceResearcher` tek bir Google aramasıyla eksik oyuncuları, hakemi
   (maç başı kart/penaltı, VAR/AVAR; orta hakemin adı API-Football biliyorsa ondan) ve yedek olarak son 5 maçı ve son resmi
   maç tarihini (dinlenme günü) bulur. Sıra ve iç saha / deplasman gol ortalamaları aramadan istenmez (puan durumundan
   gelir); xG ve PPDA kaldırıldı. VAR/AVAR bu aramada bulunamazsa ayrıca aranmaz; maç öncesi yenileme aramayı
   tekrarlamaz. Maç günü değilse liste "ön bilgi" olarak gösterilir ve maç günü yenilenir
   (`PreliminaryDaysAhead`, `PreliminaryCacheHours`). Ekranda "Maç bağlamı" kartı ve hakem kartı olarak görünür.
   Aramadan önce iki takımın kadrosu API-Football `/players/squads` ile alınır (Redis `squad:v1:{teamId}`, 7 gün; boş kadro
   1 gün) ve prompt'a "id: ad" listesi olarak eklenir. Model eksik oyuncu için `playerId` döndürür; id kadroda yoksa ad ile
   eşlenir (`SquadMatcher`: soyadı + baş harf, tek aday şartı). Eşleşen oyuncu mevki, forma numarası ve fotoğrafla
   gösterilir; eşleşmeyen veya fotoğrafı yüklenemeyen oyuncuda baş harfler görünür. Kadro alınamazsa liste yalnızca adla döner.
   Aynı aramada basının **muhtemel 11**'i istenir (ek arama yok; tam 11
   farklı oyuncu yoksa veya kesin eksik listesindeki oyuncuyu içeriyorsa takım atılır; oyuncular kadroyla eşlenir).
   **Resmi 11** API-Football `/fixtures/lineups` ile maça `Forecast:PreMatchMinutes` (60) kala sorulmaya başlar
   (`lineups:v1:{id}`; açıklanmadıysa 5 dk, açıklandıysa 6 saat önbellek); resmi 11 varsa muhtemelin yerine geçer ve prompt'a girer.
   **Teknik direktör** önce resmi 11'den (`fixtures/lineups` takım başına `coach`: maça özel, hoca değişikliğini hemen
   yansıtır), yoksa API-Football `/coachs?team=` kaydından (kariyerinde bu takım için bitişi boş olan; `coach:v3:{teamId}`,
   1 gün; değişiklikleri geç işleyebilir) alınır (`CoachLineups`). Ekranda takım adının altında; başlık tahminden bağımsız
   `GET /api/matches/{id}/coaches` ile de okur (bitmiş / tahmini olmayan maçlar; maça 90 dk kala resmi 11'e bakılır).
3. **Prompt:** `ForecastPrompt` modelden yalnızca beklenen değerleri (λ) JSON olarak ister: `homeGoals`, `awayGoals`,
   `firstHalfGoals`, `corners`, `yellowCards`, `redCards`, `penalties` (Türkçe ve İngilizce gerekçeler aynı çağrıda).
   Araştırma sonuçları ve kurallar (hakem, form, dinlenme, ön bilgi) prompt'a eklenir.
4. **Olasılıklar:** `ProjectionBuilder` değerleri doğrular/sınırlar (`Forecast:Max*`) ve dağılımları kurar:
   - toplam, ilk yarı ve ikinci yarı gol → Dixon-Coles skor tablosu (`Forecast:DixonColesRho`, varsayılan −0,10);
     **ikinci yarı = toplam − ilk yarı** (modelden ayrıca istenmez)
   - korner / sarı kart → negatif binom (`CornersDispersion`, `YellowCardsDispersion`)
   - ev/deplasman gol, kırmızı kart, penaltı → Poisson
5. **Tahmin listesi:** `PredictionSelector`, `ForecastCatalog`'daki seçeneklerden `MinPickProbability`–`MaxPickProbability`
   bandındakileri tercih ederek, her gruptan en fazla bir tane olmak üzere `PredictionCount` (10) tahmin seçer.
   Korner, kırmızı kart ve penaltı listeye girmez ("Yok/Olmaz" çoğu maçta %70+ çıkar); tabloda ve sonuç bölümünde
   ("Maçta penaltı: Olur / Olmaz") gösterilir.
6. **Piyasa karşılaştırması** (deneme, yalnızca `forecast.market`): tahmin üretilirken `/odds` ile bahis
   şirketlerinin oranları alınır, marj çıkarılıp ortalanır; 1X2, 2,5 üst ve KG için model / piyasa / harman
   (`Forecast:MarketWeight`, 0,5) tablosu gösterilir. Tahmin listesini değiştirmez; sonuç `result_json`'a kaydedilir.
   Oran 1 saat önbellekte tutulur.

**Önbellek (Redis, `MatchForecast:` önekiyle):** `fixtures:{date}`, `fixture:{id}`, `forecast:v6:{id}`, `odds:v1:{id}`,
`absences:v1:{id}` / `absences:v1:pre:{id}`. Tahmin süresi: `Ai:CacheMinutes`, ancak eksik araması varsa onunla
sınırlı (maç günü `Absences:CacheMinutes` = 1440 dk: gece araması bütün günü kapsar, gün içinde tekrarlanmaz; ön bilgide maç gününe kadar). Redis hatası önbellek ıskası sayılır.
Aynı maç için eşzamanlı istekler tek bir AI çağrısını bekler. Listede ✓ işareti tahmini önbellekte hazır olan maçlardır
(`GET /api/matches/analyzed`).

**Tarih ve limit kuralları:**
- Admin dışındaki kullanıcılar yalnızca **bugün ve yarın**ı seçebilir (`matches.any-date` ile her gün).
- **Günlük maç limiti:** kullanıcı başına günde `Forecast:DailyMatchLimit` (5) **farklı** maç. Başlamamış, devre
  arasındaki ya da 60. dakikaya gelmemiş maçın tahmini önbellekteyse hak düşmez; önbellekte yoksa her yeni maç bir hak
  düşürür. Bitmiş, ertelenmiş, durdurulmuş ya da 60. dakikayı geçmiş maç (analiz üretilmez) sayılmaz. Aynı maç tekrar açılabilir,
  başarısız analiz hak düşürmez, gün İstanbul saatine göre gece yarısı sıfırlanır. Admin, misafir ve
  `forecast.unlimited` yetkisi olanlar muaftır (ileride premium üyelik = bu yetkiyi alan bir rol). Limit dolunca 429.
- Misafir: yalnızca **bugünün Türkiye / Süper Lig** maçları.

**Gece maç analizi (Hangfire, `DailyForecastJob`):** her gün `DailyForecast:Cron` (varsayılan `15 0 * * *`, İstanbul
saati) zamanında çalışır.
- Yalnızca o gün (İstanbul saatiyle 00:00 ve sonrası) başlayan, henüz başlamamış maçlar alınır.
- Kapsam: günün **tüm Süper Lig maçları** + popüler liglerden en fazla `PopularCount` (10) maç. Popüler ligler
  `PopularLeagues`'te **ülke + lig adıyla** ve sırayla tanımlıdır (Şampiyonlar Ligi, Premier League, La Liga, Serie A,
  Bundesliga, Avrupa Ligi, Ligue 1, Konferans Ligi, Eredivisie, Primeira Liga, Championship). Böylece ör. Ermenistan
  "Premier League" veya Cezayir "Ligue 1" sayılmaz. O gün yeterli popüler maç yoksa liste kısa kalır.
- API planlı saatte kapalıysa (deploy, yeniden başlatma) kaçan çalışmayı PostgreSQL depolamalı Hangfire açılışta bir kez
  tetikler. Bellek içi depolamada (connection string yok / testler) telafi `DailyForecastCatchUpService` ile yapılır: açılıştan 1 dk sonra bugünün geçmiş son planlı saatinden sonra başlamış çalışma yoksa
  (`job_runs` ve Hangfire'ın son tetiklemesi) iş bir kez kuyruğa eklenir. Gece yarısından sonra ilk saate kadar telafi yapılmaz.
- Zamanlanmış çalışma önbellekte hazır maçları atlar. Yönetim panelindeki **"Şimdi çalıştır"** önce bu maçların
  önbellekteki tahminlerini siler (✓ hemen kalkar), sonra sırayla **yeniden üretir** (✓ maç maç geri gelir).
  **"Eksikleri tamamla"** (`POST .../daily-forecasts/run?force=false`) zamanlanmış çalışma gibidir: hedefleri bugünkü lig /
  popüler takım listesine göre yeniden seçer ("Günün popüler maçları" güncellenir), yalnızca tahmini olmayanları üretir.
  Gün içindeki yeniden çalışmada önceki seçimdeki (başlamış / bitmiş) maçlar listede korunur.
- **Çalışma saatleri** yönetim panelinden saat + dakika seçilerek eklenir/kaldırılır; günde 1-6 kez çalışabilir. Her saat
  ayrı bir Hangfire job'ı olur (`daily-forecasts-0015`), cron'a backend çevirir (`DailyForecastSchedule`). Değişiklik
  hemen geçerli olur ve `app_settings`'teki `DailyForecast:Times`'a ("00:15,12:15") yazılır; yeniden başlatınca da
  korunur. `Times` boşsa eski `DailyForecast:Cron` kullanılır. Panel kimin ne zaman değiştirdiğini ve her çalışmayı
  kimin başlattığını gösterir.
- Depolama PostgreSQL'dir (Supabase, `hangfire` şeması; tablolar açılışta Hangfire.PostgreSql tarafından oluşturulur,
  EF migration'ı yoktur). API birden fazla örnekle çalışsa da her planlı çalışma bir kez yapılır; deploy'da kuyruk ve
  geçmiş kaybolmaz. Hangfire dashboard açılmaz; durum yönetim panelindeki sekmededir.
- Not: maç günü tahminlerin önbellek süresi 4 saat olduğu için 00:15'te üretilenler sabaha düşer. Gün boyu ✓ kalsın
  isteniyorsa ör. `"15 0,10,14,18 * * *"` kullanılabilir (her çalışma yalnızca süresi dolanları yeniden üretir).

**Ön ısıtma yok:** Girişte tahmin üretilmez; günün Süper Lig ve Türkiye Kupası maçlarını gece işi doldurur
(önceki `ForecastPrewarmWorker` / `Forecast:PrewarmOnLogin` kaldırıldı; eski kayıtlarda `prewarm` başlatanı görülebilir).

**Tahminlerin kaydı:** Üretilen her tahmin `forecasts` tablosuna da yazılır (maç başına tek satır, `result_json` jsonb).
Okuma Redis'ten yapılır; tablo isabet takibi ve analiz içindir.

**Canlı maç olayları:** `GET /api/matches/{id}/events` canlı veya bitmiş maçın olaylarını döner (API-Football
`/fixtures/events`): gol (o anki skor, asist), kendi kalesine gol, penaltı golü / kaçan penaltı, sarı / kırmızı / ikinci sarı (gerekçesiyle),
oyuncu değişikliği (giren/çıkan), VAR kararı. Başlamamış maçta API çağrılmaz. Önbellek `events:v1:{id}`: canlıda 60 sn,
bitmişte 12 saat; ekran canlıda dakikada bir sorar (maç başına dakikada en fazla 1 API isteği).
- Oyuncu değişikliğinde giren/çıkan ayrımı sahadaki oyunculardan yapılır (resmi ilk 11 ile başlar, her değişiklikte güncellenir);
  kadro yoksa API'nin `player` alanı çıkan sayılır. Kendi kalesine golün hangi takıma yazıldığı maçın güncel skoruyla tutan
  yoruma göre seçilir. Penaltı atışları listelenmez.
- İlk yarı skoru `score.halftime`'dan (`MatchSummary.HalftimeHome/Away`); ikinci yarıdan itibaren skorun altında "(İY 3-1)".

**Transfermarkt bağlantıları:** Kulüp logosu ve oyuncu fotoğrafları (eksikler, ilk 11 listesi ve saha görünümü) yeni
sekmede Transfermarkt'ı açar. Bağlantı `GET /api/links/transfermarkt/{team|player}/{apiFootballId}?name=&lang=` ucuna
gider (anonim; yeni sekme token göndermez). Uç `transfermarkt_links` tablosunda eşleşme varsa profile
(`/{ad}/startseite/verein/{id}`, `/{ad}/profil/spieler/{id}`), yoksa Transfermarkt aramasına 302 ile yönlendirir. API-Football
numarası olmayan oyuncuda (kadroyla eşleşmemiş) frontend doğrudan aramaya bağlanır. İngilizce arayüzde transfermarkt.com,
diğerlerinde transfermarkt.com.tr.
- Eşleştirme kaynağı: [reep](https://github.com/withqwerty/reep) (Wikidata'dan derlenmiş, CC0) `data/teams.csv` ve
  `data/people.csv` (`key_api_football` → `key_transfermarkt`; people'da yalnızca `type = player`). v0 dosyaları Haziran 2026'dan
  beri güncellenmiyor: sonradan çıkan oyuncular aramaya düşer. Adresler `Transfermarkt:TeamsCsvUrl` / `PeopleCsvUrl`.
- Kulüplerde reep'te API-Football numarası çoğu zaman boş olduğundan, Transfermarkt numarası olan tüm kulüpler adlarıyla
  içe aktarılır. Numara eşleşmesi yoksa ad anahtarıyla bulunur (`TransfermarktLinks.NameKey`: aksansız, "FC/SK/JK" gibi
  kısaltmalar atılmış): önce tam eşit ad, yoksa o adla başlayanlar ("Coventry" → "Coventry City"); kadın/genç/rezerv takımları
  elenir, birden fazla aday kalırsa Transfermarkt numarası en küçük olan seçilir. Bulunamazsa arama.
- reep'te kulüp adı çoğu zaman İngilizcedir ("FC Bayern Munich"), API-Football yerel adı verir ("Bayern München"). Bu yüzden
  aynı satırdaki ad biçimli kimlikler (`key_kicker`, `key_worldfootball`, `key_capology`, `key_clubelo`) ek ad anahtarı olarak
  ayrı satırlara yazılır; aramada düz anahtar bulunmazsa Almanca yazım denenir ("München" → "muenchen"). Bu değişiklikten
  sonra içe aktarma bir kez elle çalıştırılmalıdır (aşağıdaki uç). reep kulüp listesi eksiktir (ör. FC Barcelona, Olympiakos,
  Legia yok); bunlar aramaya düşer.
- İçe aktarma (`TransfermarktImportJob`, Hangfire): tablo boşsa veya kulüp ad anahtarları yoksa açılışta kendiliğinden kuyruğa alınır
  (`Transfermarkt:ImportOnStartup`); elle `POST /api/admin/links/transfermarkt/import`, durum `GET /api/admin/links/transfermarkt`
  (`jobs.manage`). Hiç satır okunamazsa mevcut tablo korunur; okunursa tek işlemde yenilenir.

**Tahmin işlem kaydı (`forecast_requests`, 30 gün):** `kind` sütunu (`MatchForecast.Common.Enums.ForecastRequestKind`; ayrı
tablo yok, enum adıyla metin olarak tutulur) iki türü ayırır:
- `Generated`: tahmin *üretimi* — kullanıcı isteği (başlatan = kullanıcı adı, girişsizse `guest`), gece işi (`scheduler`, elle
  çalıştırmada `scheduler:kullanıcı`), maç öncesi yenileme (`pre-match`), ön ısıtma (`prewarm`). Toplu işlerde her maç ayrı satır.
- `View`: kullanıcının / misafirin önbellekten aldığı hazır tahmin. İşlerin önbellek okumaları kaydedilmez.
- Saklama: `ForecastRequestRetentionWorker` günde bir `requested_at`'i `ForecastRequests:RetentionDays` (30) günden eski
  satırları siler (Hangfire'dan bağımsız).
- `unique_number`: Postgres identity; 1'den başlar, her satırda artar, paralel yazmada kilitsiz ve tekildir. Hata alıp geri
  alınan yazımın numarası tekrar kullanılmaz (boşluk olabilir, sıra hep artandır). Boşluksuz numara tüm yazımları tek sıraya
  sokmayı gerektirir; bilinçli olarak yapılmadı.
- `unique_id`: üretim anında verilen UUIDv7. Kafka açıkken `forecast.generated` mesajının başlıklarında (`request-id`,
  `initiated-by`, `requested-at`) taşınır; tüketici tahminle aynı `SaveChanges` içinde satırı ekler. At-least-once teslimde
  aynı mesaj tekrar gelirse `unique_id` kontrolü ikinci satırı engeller. Kafka'ya ulaşılamazsa doğrudan DB yolu aynısını yazar.
  Görüntüleme aynı topic'e `event-type: ForecastViewed` ve yalnızca `{ fixtureId, kickoff }` gövdesiyle yazılır (anahtar = maç;
  aynı partition, tüketici, DLQ ve yeniden gönderim); tüketici tahmin kaydına dokunmadan yalnızca işlem satırı ekler.
  Başlıklar DLQ'ya ve yeniden gönderime aynen taşınır; başlıksız eski mesajlarda yalnızca tahmin kaydedilir.
- `match_result_score`: `ResultSettlementWorker` maç sonucu geldiğinde doldurur (`4-1`; iptal/ertelemede durum kodu, ör. `PST`).
  Tahmin maç bittikten sonra üretildiyse skor hemen yazılır.

**Stat ve hava durumu:** Stat API-Football fikstüründen (`fixture.venue`), hava Open-Meteo'dan (stat şehri → koordinat, başlama
saatinin saatlik tahmini; ~15 gün ilerisi). Tahmin üretilirken prompt'a "Stat" ve "Hava" satırları girer; zorlu koşulda
(yağış ≥ 4 mm/sa, kar, fırtına, rüzgâr ≥ 40 km/sa veya hamle ≥ 60, sıcaklık ≥ 32 °C ya da ≤ −5 °C — `Weather:*`) model gol,
ilk yarı golü ve korneri ~%5-10 düşürür, sarı kartı hafifçe artırabilir; zorlu koşul yoksa havayı etkisiz sayar. Hava sonuçla
saklanır (`ForecastResult.Weather`) ve başlığın altında gösterilir; maç öncesi yenilemede güncellenir. Hava alınamazsa tahmin
havasız üretilir. Open-Meteo'nun anahtarsız uç noktaları ticari olmayan kullanım içindir; ticari kullanımda abonelik alıp
`Weather:ApiKey` ve `customer-` önekli adresler yazılmalıdır.

**Bitmiş maç başlığı:** Saat yerine skor, altında `MS` (uzatmada `UZ`, penaltıda `PEN`) ve `(İY x-x)`. Bağlantıyla açılan,
listede olmayan maçta tahmin kaydı maç öncesinden kalmışsa durum okunurken fikstürden (önbellekli) güncellenir.

**Form (son 5 maç):** API-Football'dan (`fixtures?team={id}&last=10`; yalnızca bitmiş resmi maçlar, hazırlık maçları hariç,
uzatma / penaltıda kazanan sayılır), gösterilen maçın başlama saatine göre hesaplanır (`RecentForm`): bitmiş maç açılınca maçın
kendi sonucu da girer, ileri tarihli maçta öncesindeki 5 maç; sonradan oynanan maçlar sayılmaz. Son maç tarihi (dinlenme süresi)
bu maçtan önceki maçtır. Analiz üretilirken prompt'a bu girer ve her okumada yeniden hesaplanır (önbellekteki form ezilir).
Gemini'nin formu yalnızca API verisi yoksa kalır. **Lig sırası ve iç saha / deplasman ortalamaları** API-Football puan
durumundan (`StandingsForm`; satırlardaki `home` / `away` bölümü, `standings:v2`, 15 dk): ev sahibi için iç saha, deplasman
takımı için deplasman maçları; tablo yoksa (kupa) boş. xG ve PPDA kaldırıldı. Takım başına `OddsProvider:CacheMinutes` sürede bir istek.

**Analiz süresi:**
- Düşünme seviyesi: Gemini 3 modelleri varsayılan olarak düşünür (`gemini-3.6-flash`: medium). Tahmin çağrısı
  `Ai:Gemini:ThinkingLevel` (varsayılan `low`) ile, araştırma çağrısı `Absences:ThinkingLevel` (varsayılan `low`; düşünme token'ları
  çıktı fiyatıyla faturalandığı için) ile `generationConfig.thinkingConfig.thinkingLevel` olarak gönderilir; boşsa alan hiç gönderilmez. Değerler
  modele göre değişir (minimal / low / medium / high).
- Paralel veri toplama: analiz üretilirken Gemini araştırması, iki takımın son maçları (form), resmi 11, hava, teknik
  direktörler ve piyasa oranları aynı anda istenir (hepsi fail-open). AI çağrısı yalnızca prompt'a girenleri bekler.
- AI kullanım tablosundaki süreler (amaç: Forecast / Absences) hangi adımın uzun sürdüğünü gösterir.

**Günün popüler maçları:** Maç listesindeki bu filtre yalnızca o günün **son** gece analizi çalışmasının hazırladığı maçları
gösterir (`GET /api/matches/picked?date=`; çalışma kaydındaki `job_runs.fixture_ids`). Kullanıcıların açtığı, önbellekte hazır
diğer maçlar korunur ve ✓ ile işaretlenir ama bu filtreye girmez. Kayıtlı seçim okunurken bugünkü kurallarla süzülür
(`DailyForecastJob.IsEligible`): `PopularLeagues`'ten çıkarılan ligin ya da listeden silinen popüler takımın maçı, iş yeniden
çalışmadan bu filtreden ve öne çıkan maçlardan düşer (eklenen lig / takım ise ancak sonraki çalışmada girer). Gece işi günün tüm Süper Lig ve Türkiye Kupası maçlarını +
popüler liglerden `DailyForecast:PopularCount` (30) maçı alır. **Popüler takımlar** (`popular_teams` tablosu; admin paneli →
Zamanlanmış işler → Popüler takımlar) listesindeki takımların maçları da (hazırlık maçları hariç) lig popüler olmasa da
alınır ve kontenjana sayılmaz. Takım API-Football numarası + adla eklenir; numara admin maç listesinde takım adının yanında
görünür. Migration: `AddPopularTeams` (ilk 15 büyük Avrupa kulübüyle). Ayar `app_settings` tablosunda tutulduğu için mevcut kurulumda
değer elle güncellenmelidir. Migration: `AddJobRunFixtureIds` (`job_runs.fixture_ids integer[]`).

**Analizi kapalı maçlar:** Bitmiş (ya da başlama saatinden 3 saat sonra hâlâ "NS"), ertelenmiş / iptal edilmiş ve ikinci
yarıda 60. dakikayı geçmiş maçlarda (uzatma ve penaltılar dahil) Gemini, Google araması, tahmin önbelleği ve kayıtlı tahmin
kullanılmaz (`ForecastService.ClosedReason`, frontend `analysisClosed`). Ekran analiz istemez ("analiz ediliyor" yazısı çıkmaz),
yalnızca başlık, maç olayları ve altında bir not gösterir. Listede olmayan maçta durum önce `GET /api/matches/{id}` ile öğrenilir.
API doğrudan çağrılırsa 409 döner; önbellekte hazır tahmin olsa da maçın başlamasından 60 dk sonra güncel durum kontrol edilir.
Maç izlenirken 60. dakika geçerse ekrandaki analiz gizlenir.

**İkinci yarı analizi (`ForecastResult.SecondHalf`):** Devre arasında (durum `HT`) maç başına **bir kez** üretilir, sonra
değişmez; tahmin yeniden üretilse de korunur. Gemini ilk yarı verisine (devre arası skoru, olaylar, `fixtures/statistics`
ile şut / isabet / topa sahip olma / korner / kart / xG) ve maç öncesi tahmine bakıp ikinci yarının gol, korner ve sarı kart
beklentisini verir; olasılıklar skor modelinde hesaplanır: 2Y gol var / 1.5 üst, ilk yarı skoru eklenmiş maç sonucu (1/X/2,
muhtemel skorlar, KG), sonraki gol (ev / dep / gol yok), korner ve sarı kart x.5 çizgileri. Ekranda "son güncelleme" zamanı
yazar.
- Üretim: kullanıcı devre arasında `POST /api/matches/{id}/second-half` ile ya da admin panelinden elle başlatılan
  `HalfTimeAnalysisJob` ile (`POST /api/admin/jobs/half-time/run`; o an devre arasındaki, analizi olan maçlar). Zamanlanmış değildir. Eşzamanlı istekler maç kilidiyle tek üretime iner. Maç öncesi
  tahmin yoksa üretilmez (409). İlk yarıda "devre arasında açılır", sonrasında üretilmediyse "yalnızca devre arasında üretilir".
- AI kullanımı `SecondHalf` amacıyla, işlem kaydı `kind = 'SecondHalf'` ile yazılır. Günlük analiz sınırına sayılmaz.
- Erişim: `Forecast:SecondHalfOpenToAll` (varsayılan açık) herkese gösterir; kapatılınca `forecast.second-half` yetkisi
  gerekir (ör. Pro grubu). Ayarlar: `Forecast:SecondHalf`, `Forecast:SecondHalfOpenToAll`.
- Şema değişikliği yoktur (sonuç tahminin JSON'unda; tür ve amaç metin sütunlarında); migration gerekmez.

**Listede olmayan seçili maç:** Liste bitmiş maçları göstermez; izlenen maç bitince listeden düşer. Ekran o zaman (ya da başka
günden bağlantıyla açılan, başlama saati geçmiş maçta) `GET /api/matches/{id}` ile güncel durumu sorar; maç canlıyken
dakikada bir yineler, bitince durur. Seçili maçın bilgisi sırasıyla: güncel liste → tek maç sorgusu → listeden son görülen
kopya → tahmindeki kopya. Tek maç önbelleği (`fixture:{id}`) canlıda ve başlama saati geçmiş "NS"de 1 dk, maç öncesinde
başlama saatine kadar, bitmişte normal süredir (önceden maç öncesi kopya başladıktan sonra da dönebiliyordu).

**Muhtemel skor ve xG:** Skor tablosundan (Dixon-Coles) en olası 3 ilk yarı ve 3 maç sonu skoru `Outcomes.LikelyScores` /
`LikelyFirstHalfScores` olarak döner. Maçın xG'si modelin ev/deplasman gol beklentisidir (ekranda sonuç çubuklarının altında).

**Maç öncesi güncelleme (`PreMatchRefreshJob`):** Hangfire 5 dakikada bir tarar (`DailyForecast:Enabled` ve
`Forecast:PreMatchRefresh` açıkken). Analizi olan maçlar (`forecasts` tablosunda kaydı olan; Redis ✓'ine bakılmaz çünkü maç
günü önbellek birkaç saatte dolar) başlamadan `Forecast:PreMatchMinutes` (60) ile 5 dk arası kala bir kez yenilenir.
- Yalnızca resmi 11 ile: iki takımın resmi 11'i açıklanınca tahmin `refresh=true` ile resmi 11'le üretilir; eksik oyuncu
  önbelleği silinmez, Google araması tekrarlanmaz. Resmi 11'e maç başına en fazla iki kez bakılır: ≈60 dk kala
  ve 30 dk kala (`PreMatchRefreshJob.LastLineupCheckLead`; `jobs:pre-match:first-check:{id}` ve `done:{id}` kilitleri).
  İkincisinde de yoksa (kadro vermeyen lig, hazırlık maçı) maç yenilenmez, mevcut tahmin kalır.
- Aynı saatte başlayan maçlar `Forecast:PreMatchParallelism` (2) kadar paralel işlenir; her maç kendi DI scope'unda.
- Her maç bir kez (`jobs:pre-match:done:{id}`, SET NX, 6 saat); başarısız maç tekrar denenmez. Taramalar üst üste binmez
  (`jobs:pre-match:running` kilidi). İşlenen taramalar `job_runs`'a (`pre-match`) yazılır.
- Ekranda: yenileme zamanı gelmediyse "Maç öncesi otomatik güncelleme: HH:mm" (`ForecastResult.PreMatchRefreshAt`, okunurken
  eklenir); tahmin maçtan en fazla 75 dk önce üretildiyse "Maç öncesi son durumla güncellendi".
- Maliyet: resmi 11'i açıklanan her maç için 1 tahmin çağrısı (eksik oyuncu önbelleği dolmuşsa +1 arama); resmi 11
  olmayan maç için hiçbir çağrı.

**İsabet takibi:** `ResultSettlementWorker` (`Accuracy:IntervalMinutes`) biten maçların sonucunu (skor, ilk yarı,
sarı kart) `match_results`'a yazar; `PredictionSettler` her tahmini değerlendirir (2Y alt/üst dahil). Rapor yönetim
panelindeki "Tahmin isabeti" sekmesindedir. Tahmin üretimini etkilemez.

**Kafka ile kayıt (`Kafka:Enabled=true`):** tahmin `matchforecast.forecast.generated` topic'ine yazılır,
`ForecastPersistenceConsumer` tabloya yazar ve sonra offset'i commit eder (at-least-once, idempotent). Kafka'ya
ulaşılamazsa doğrudan DB'ye yazılır. DB hatası `Kafka:MaxPersistAttempts` kez denenir, olmazsa `...generated.dlq`
topic'ine taşınır; DLQ yönetim panelindeki "Kafka DLQ" sekmesinden görülür, yeniden işlenir veya silinir.

**API-Football kotası:** her yanıttaki `x-ratelimit-requests-*` başlıkları okunur, kalan kota "AI kullanımı" sekmesinde
gösterilir; kalan kota `OddsProvider:QuotaWarnPercent` (%20) altına inince ve kota bitince günde bir e-posta gider.

---

## İzleme ve bildirimler

| Katman | Ne yapar | Bildirim |
|---|---|---|
| `GET /healthz` | Liveness; hiçbir şeyi kontrol etmez. Docker healthcheck bunu kullanır (30 sn) | — |
| `GET /healthz/ready` | Veritabanı, Redis, (açıksa) Kafka. DB yoksa 503, Redis/Kafka yoksa 200 + Degraded | — |
| `HealthMonitorService` | `/healthz/ready` kontrollerini `HealthMonitor:IntervalSeconds` (120) aralıkla çalıştırır | Durum `ConsecutiveChecks` (2) kez üst üste değişince e-posta: "[MatchForecast][env] Sorun: ..." / "Düzeldi: ..." |
| **UptimeRobot** (dış) | `https://matchforecast.online/healthz/ready` adresini 5 dakikada bir kontrol eder | Kesintide "Monitor is DOWN", düzelince süreyle birlikte "Monitor is UP" e-postası (isteğe bağlı mobil uygulama / Telegram) |
| `EmailErrorNotifier` | İşlenmeyen 5xx hataları | Hata e-postası (4xx gönderilmez) |

Dış izleme neden gerekli: sunucu, Docker veya API tamamen durursa uygulamanın kendi `HealthMonitorService`'i de durur
ve e-posta atamaz. UptimeRobot bu durumu dışarıdan yakalar.

**UptimeRobot kurulumu:**
1. uptimerobot.com → **New monitor** → **HTTP(s)**.
2. URL: `https://matchforecast.online/healthz/ready`, aralık **5 dakika**. nginx `/healthz` ile başlayan adresleri
   API'ye yönlendirir (`location /healthz`).
3. **Alert contacts**: e-posta (isteğe bağlı mobil uygulama veya Telegram).

**Test:** sunucuda `cd /opt/matchforecast`, sonra
- `docker compose -f docker-compose.prod.yml stop api` → 5–10 dk içinde DOWN e-postası; `start api` → UP e-postası.
- `stop redis` → `/healthz/ready` Degraded/503; hem UptimeRobot hem `HealthMonitorService` e-postası. `start redis` ile
  düzelir.

---

## Kimlik doğrulama, roller ve yetkiler

- **Giriş:** kullanıcı adı + şifre (PBKDF2), kayıt (`User` rolüyle doğrudan giriş), Google ID token, şifresiz misafir.
  Şifre sıfırlama bağlantısı e-postayla gelir; başarılı sıfırlama tüm oturumları kapatır.
- **Token'lar:** HS256 access token (`Jwt:ExpiryMinutes`), 64 byte refresh token (SHA-256 ile saklanır, her yenilemede
  değişir; iptal edilmiş bir token tekrar kullanılırsa kullanıcının tüm token'ları iptal edilir). Frontend'ler access
  token'ı bellekte, refresh token'ı `localStorage`'da (`matchforecast.refreshToken`) tutar.
- **Roller:** `Admin`, `User`, `Guest` sistem rolleridir; panelden yeni roller eklenebilir. Kullanıcı rolleri doğrudan
  veya **gruplar** üzerinden alır.
- **Yetkiler:** veritabanındaki satırlardır (`area.action`). Etkin yetkiler = doğrudan ve gruptan gelen tüm rollerin
  yetkileri; **`Admin` tüm yetkilere sahiptir.** JWT'ye `perm` claim'i olarak yazılır; değişiklikler **token yenilenince**
  yansır. Asıl kontrol API'dedir (`[RequirePermission(...)]`, `PermissionPolicy.HasPermission`).
- **Giriş kilitleme:** kullanıcı adı bazında art arda `Auth:MaxFailedLoginAttempts` (5) hatalı şifre veya doğrulama kodu →
  `Auth:LockoutMinutes` (15) dk kilit (423; doğru şifre de kabul edilmez). Başarılı girişte sayaç sıfırlanır. Admin
  kilidi erken açabilir: `DELETE /api/users/{id}/lockout`.
- **İki adımlı doğrulama (TOTP):** yönetim paneli → Güvenlik sekmesinden kurulur (QR + authenticator kodu, 8 kurtarma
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

---

## Yönetim paneli

Üst çubuktaki "Yönetim" düğmesi en az bir sekmeyi görebilen kullanıcıya çıkar. Adres tabanlıdır: `#admin` ilk görünen
sekmeyi, `#admin/<sekme>` ilgili sekmeyi açar; tarayıcının geri/ileri düğmeleri çalışır.

| Sekme (`#admin/...`) | İçerik |
|---|---|
| Kullanıcılar (`users`) | arama, oluşturma, roller, gruplar, şifre, silme |
| Roller (`roles`) | rol oluşturma, alana göre gruplanmış yetki listesi |
| Gruplar (`groups`) | roller ve aranabilir üye listesi |
| Yetkiler (`permissions`) | sistem ve özel yetkiler, hangi rollerde olduğu |
| AI kullanımı (`usage`) | günlük AI çağrısı, token, arama, tahmini maliyet; API-Football kotası |
| Tahmin isabeti (`accuracy`) | market bazında isabet, olasılık aralıkları, son maçlar |
| Kafka DLQ (`kafka`) | kaydedilemeyen tahmin mesajları; yeniden işle / sil / tümünü sil |
| Zamanlanmış işler (`jobs`) | gece analizi: çalışma saatleri (saat/dakika seçilir, birden fazla), sonraki çalışma, ilerleme ve başlatan, son 3 çalışma (kalıcı, `job_runs`), **Eksikleri tamamla**, **Şimdi çalıştır**; maç öncesi güncellemenin durumu ve son 5 çalışması |
| Güvenlik (`security`) | kendi hesabının iki adımlı doğrulaması; yetki istemez, paneli açabilen herkese görünür |

---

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
| GET | `/api/matches/{id}/forecast` | Maçın tahmini (günlük limit; `refresh=true` yalnızca `forecast.refresh`) |
| DELETE | `/api/cache` | Redis önbelleğini temizler — `cache.clear` |
| GET | `/api/ai-usage` | AI kullanım raporu + API-Football kotası — `ai-usage.view` |
| GET | `/api/accuracy` | İsabet raporu — `accuracy.view` |
| GET, POST, DELETE | `/api/admin/kafka/dlq[...]` | DLQ listele, yeniden işle, sil — `kafka.manage` |
| GET | `/api/admin/jobs/daily-forecasts` | Gece analizi durumu — `jobs.manage` |
| GET, POST, DELETE | `/api/admin/jobs/popular-teams[/{teamId}]` | Gece analizine her zaman alınan takımlar — `jobs.manage` |
| POST | `/api/admin/jobs/daily-forecasts/run` | Gece analizini hemen çalıştır (✓'i kaldırır, tahminleri yeniden üretir) — `jobs.manage` |
| PUT | `/api/admin/jobs/daily-forecasts/schedule` | Her gün çalışma saatleri `{ "times": ["00:15", "12:15"] }` (1-6) — `jobs.manage` |
| * | `/api/users`, `/api/roles`, `/api/groups`, `/api/permissions` | Yönetim uçları |
| * | `/api/app-settings[/{id}]` | Veritabanındaki ayarlar — `app-settings.manage` |
| GET | `/healthz`, `/healthz/ready` | Sağlık kontrolleri — anonim |

Swagger UI (yalnızca Development): `/swagger`.

**Rate limiting** (sayaçlar Redis'te, sabit pencere — `RedisFixedWindowRateLimiter`; API'nin tüm örneklerinde ortak.
Redis'e ulaşılamazsa kesinti boyunca örnek başına bellek içi sayaç kullanılır. Önbellek temizleme sayaçları silmez.
Aşılırsa `429`):
- Giriş/kayıt/şifre uçları: **IP başına** dakikada 10.
- AI tahmin uçları: **kullanıcı başına** 10 dakikada 30 (ayrıca günlük maç limiti).
- Önbellek temizleme: **tüm istemciler için** 60 dakikada 2.

---

## Ana sayfa paneli (maç seçilmemişken)

Sağ panel boş kalmaz (`HomePanel.tsx` / `home-panel.ts`, seçim mantığı ortak `Home.ts` / `core/home.ts`):
- **Nasıl çalışır:** 3 adım (mobilde gizli; panel listenin altına iner).
- **Günün öne çıkan maçları:** popüler maçlardan tahmini hazır ve analizi açık olan en fazla 6 maç; sıra maçın **küresel
  ilgisine** göre (`FeaturedImportance`): tahmin araştırması (aynı Gemini çağrısı, ek maliyet yok) maça 0-100
  `globalInterest` verir (derbi, final, zirve yarışı, kulüplerin küresel taraftar kitlesi; büyük kulübün zayıf rakiple
  maçı orta puan). Puanı olmayan maç (araştırma kapalı / başarısız) puanlıların arkasında, lige göre; eşitse başlama
  saati. Canlı maçta skor + dakika, başlamamışta saat; ikisinde de varsa Türkiye yayıncısı. 1/X/2 olasılık çubuğu, tıklanınca analiz açılır. `GET /api/matches/featured?date=` önbellekten /
  kayıttan okur, AI çağırmaz, günlük analiz hakkından düşmez. Popüler takımlar listesindeki bir takımın maçı (`popular`) büyüklükten önce seçilir, 6 kartın içinde olur; kartlar saat sırasıyla.
  Maç başına küçük özet Redis'te tutulur (`featured:v1:{id}`,
  12 saat; tahmin yeniden kaydedilince silinir); tam tahmin yalnızca özeti olmayan maç için okunur.
- **İsabet şeridi:** son 30 günün seçilmiş tahmin isabeti ve en çok tahmin yapılan 4 market. `GET /api/accuracy/summary`
  (giriş yapmış herkes; 1 saat önbellek). 30'dan az sonuçlanan tahmin varsa şerit gösterilmez.

---

## Çoklu dil (TR / EN)

- Site adı: TR **"Maç Analiz"**, EN **"Match Forecast"**. Öncelik `?lang=` > `localStorage` > tarayıcı dili.
- Arayüz metinleri `messages.ts`'tedir (iki frontend'de aynı); anahtar önce `tr`'ye eklenir, `en` eksikse derleme hata verir.
- Backend mesajları `Lang.T("Türkçe", "English")`; tahminler iki dilli üretilir.

---

## Testler

```bash
dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj   # kök dizinden; DB/Redis gerekmez

cd frontend && npm run build                       # tsc -b + vite build
cd frontend-angular && npm run build               # production build (pipeline'daki ile aynı)
cd frontend-angular && npm test -- --watch=false   # Vitest
```

- Entegrasyon testleri `WebApplicationFactory`, bellek içi EF Core ve `InMemoryRedisCacheService` kullanır. **Her test
  istemcisi `WithTestJwt()` / `CreateAuthorizedClient()` üzerinden oluşturulmalı.** Testlerde Hangfire kapalıdır
  (`DailyForecast:Enabled=false`).

---

## Docker ve CI/CD

```bash
# Yerel (kök dizin): .env dosyasına Section__Key biçiminde yazın
docker compose up --build                                   # http://localhost:8080
docker compose logs -f api

# Canlı ortam (sunucuda /opt/matchforecast; Cloudflare Tunnel, açık port yok)
cd /opt/matchforecast
docker compose -f docker-compose.prod.yml up -d --build
```

- `.env` sunucuda `/opt/matchforecast/.env`; ama ayarlar ilk açılıştan sonra **veritabanından** okunur
  (bkz. "Ayarlar veritabanında"). API anahtarı değişikliği `app_settings` üzerinden yapılmalıdır.
- `docker-compose.prod.yml`'de `web: build: ./frontend-angular` (React için `./frontend`).
  Kontrol: `curl -s https://matchforecast.online/ | grep -o '<app-root>\|<div id="root">'`.
- `backend/Dockerfile`: `sdk:10.0` → `aspnet:10.0` (+ curl), port `8080`, `TZ=Europe/Istanbul`.
- Frontend Dockerfile'ları: `node:22-alpine` ile build → `nginx:alpine`. `nginx.conf` SPA'yı sunar, `/api/` ve
  `/healthz`'yi `http://api:8080`'e yönlendirir.
- `azure-pipelines.yml`: `main`'e push → `dotnet test` → sunucuda `git pull --ff-only` ve
  `docker compose -f docker-compose.prod.yml up -d --build`. Angular build hatası deploy adımında görülür; push etmeden
  önce yerelde `npm run build` çalıştırın.

---

## Geliştirme notları

- **Dosya adlarında büyük/küçük harf (Windows):** Docker/Linux harf farkını önemser; diskteki ad, git'teki ad
  (`git ls-files`) ve import aynı olmalı. Harfi değiştirmek için iki adımlı `git mv` kullanın.
- **Yeni tablo / kolon:** entity ekleyip `dotnet ef migrations add <Ad> --project MatchForecast.Data --startup-project MatchForecast.Api`.
- **Yeni market:** `ForecastCatalog.cs`'e bir satır + isabet için `PredictionSettler`'a bir satır.
- **Yeni metrik:** `StatMetric`, `AiStatsResponse`, `ProjectionBuilder.Defs`, `ForecastPrompt` (+ frontend `StatMetric` tipi).
- **Yeni popüler lig:** `MatchForecast.Infrastructure/ApiFootball/PopularLeagues.cs` (ülke + lig adı + sıra).
- **Yeni arayüz metni:** iki `messages.ts`'e de (TR ve EN).

---

## Bilinen sorunlar

- Redis'e ulaşılamazsa uygulama çalışmaya devam eder: maça tıklama veritabanındaki kayıtlı tahmini döner (AI yalnızca
  hiç tahmini olmayan maç için çağrılır); günlük maç sınırı `forecast_requests`'ten sayılır; kayıt doğrulaması
  veritabanındadır (`pending_registrations`); işlerin ve maç üretiminin kilitleri veritabanına düşer (`distributed_locks`,
  `DistributedLock`); rate limit örnek başına bellek içi sayaca düşer. Kesintide yalnızca önbellek yoktur (tahmin
  sonuçları ve API-Football cevapları her istekte kaynaktan okunur, daha yavaş).
- Birden fazla API örneği: Hangfire (PostgreSQL), rate limit (Redis) ve kilitler (Redis / DB) örnekler arasında ortaktır.
  Örnek başına kalanlar: hata e-postası kısıtlaması (`Smtp:ThrottleMinutes`) ve sağlık izleme e-postaları (her örnek
  kendi durumunu bildirir, aynı olay birden fazla mail üretebilir).
- Canlı / biten maçta `fixtures?id=` cevabı olay ve istatistikleri de içerdiği halde `fixtures/events` ve
  `fixtures/statistics` ayrıca isteniyor (gereksiz API kotası).
- Kayıt doğrulama e-postası bilerek istek içinde gönderilir (gönderilemezse kullanıcı hatayı hemen görür); SMTP yavaşsa
  "Doğrulama kodu gönder" en fazla `Smtp:TimeoutSeconds` kadar bekler (varsayılan 20 sn).
- Uzatmalı (AET) ve penaltılı maçlarda sarı kart isabeti ölçülmez (istatistik 90 dakikaya ayrılamıyor); penaltı
  tahmininin isabeti bilinçli olarak ölçülmez.
- React tarafında birim testi yok (yalnızca derleme); Angular'da yalnızca yönetim paneli ve uygulama kabuğu test ediliyor.

---

## Yol haritası

Tamamlananlar: Redis, rate limiting, Docker, Supabase, kimlik doğrulama, misafir girişi, sağlık kontrolleri ve
e-posta bildirimi, dış izleme (UptimeRobot), ayarların veritabanına taşınması, çoklu dil, favori ligler, tahmin kaydı,
yetki modeli ve yönetim paneli, isabet takibi, Kafka + DLQ yönetimi, Dixon-Coles / negatif binom, web araması (eksik,
hakem, VAR, form, dinlenme), canlı skor, API-Football kota takibi, günlük maç limiti, piyasa karşılaştırması (deneme),
gece maç analizi (Hangfire, açılışta telafi), ikinci yarı gol ve penaltı, "Günün popüler maçları" filtresi, popüler
takımlar, e-posta kodlu kayıt, pipeline'da frontend derleme / test ve ortak dosya kontrolü, Infrastructure projesi
(AI, e-posta, hava, bağlantılar, Redis, API-Football, Kafka yayıncısı), hakem ülke bayrağı ve fotoğrafı (Wikidata), maç
istatistikleri (bitmiş maçta herkese, canlıyken yalnızca Admin), bitmiş maçta oyuncu puanları (`/api/matches/{id}/ratings`,
herkese açık; Maçkolik tarzı saha + oyuna girenler), maç olaylarında oyuncu adından Transfermarkt bağlantısı, seçili maçın
ligi için puan durumu (`/api/matches/{id}/standings`), ana sayfadaki son değerlendirilen maçlardan yeni sekmede maç ayrıntısı.

Sıradaki işler (öneri):
- [ ] Maç yayıncısı (TV kanalı): API-Football vermiyor; kaynak seçimi gerekiyor.
- [ ] Piyasa karşılaştırmasının isabetini ölçmek (model / piyasa / harman Brier skoru); iyi çıkarsa harmanı tahmine
      uygulamak.
- [ ] Premium üyelik: `forecast.unlimited` veya rol bazında farklı günlük limit.
- [ ] Migration'ları deploy adımında otomatik uygulamak.
- [ ] Lig ortalamaları ve kalibrasyon (isabet verisi biriktikçe).

## API-Football istek kaydı

`ApiFootballQuotaHandler` her API-Football cevabını `ApiFootballRequestLog` kuyruğuna atar (uç nokta, sorgu, HTTP durumu,
`errors` alanı, süre, kalan kota); `ApiFootballRequestLogWriter` birkaç saniyede bir toplu yazar (`api_football_requests`)
ve 30 günden eskileri siler. İstek kaydı isteği bekletmez ve hatası isteği bozmaz. Yönetim paneli → AI kullanımı: toplam,
uç noktaya ve güne göre sayılar, son 50 istek. Migration: `AddApiFootballRequests`.

## Canlı puan durumu ve İY piyasa harmanı

- `GET /api/matches/{id}/standings`: ligde oynanan maç varsa anlık skorlar tabloya işlenir (`ApplyLive`: oynanan maç,
  G/B/M, gol, puan; yeniden sıralama, sıra değişimi, takımın anlık skoru). Seçili maç ayrıca kendi kaydından eklenir (listede bulunamasa da skoru işlenir); hata loglanır.
  Frontend tablo canlıyken ya da seçili maç oynanırken dakikada bir yeniler. Kaynak notu ("API-Football · 15 dk")
  yalnızca Admin'e görünür.
- İlk yarı 1/X/2: API-Football oranlarındaki "First Half Winner" (bet 13) ile `Forecast:MarketWeight` ağırlığında
  harmanlanır (`MarketBlender.BlendFirstHalf`), tahmin seçimi ve ekrandaki İY yüzdeleri harmanla yapılır.


## Tahmin seçimi ve e-postalar (ek kurallar)

- **İY gol olur / olmaz** (`Goals Over/Under First Half` · `Over/Under 0.5`): kendi grubunda (`FirstHalfGoal`), İY 1.5 alt/üst
  ile birlikte seçilebilir; sonuçlandırma pazar ve seçim adıyla eskisi gibi yapılır.
- **Karşılıklı gol** yalnızca `Forecast:BttsMinProbability` (varsayılan %52) ve üzerindeyse listeye girer.
- **Hoş geldin e-postası:** e-posta kaydı kod doğrulanınca, Google kaydı hesap ilk açıldığında arka planda gönderilir
  (mevcut hesaba Google bağlamak yeni kayıt sayılmaz; hata kaydı / girişi bozmaz).