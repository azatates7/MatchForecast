# AGENTS.md — MatchForecast

Yeni bir oturumda (insan ya da AI ajanı) projeye hızlı girmek için özet. Ayrıntı `README.md`'de; burası "neyi nerede
değiştiririm, neye dikkat ederim" rehberi. Kod yorumları ve arayüz Türkçe; bu dosya da öyle.

---

## 1. Çalışma kuralları (sahibin tercihleri)

- **Dil:** Türkçe cevap.
- **Minimal, hedefli değişiklik** + kısa gerekçe. Aşırı mühendislikten kaçın; öneriyi gerekçesiyle sun.
- **Değişen dosyalar tek tek** paylaşılır, her biri için "ne değişti" açıklamasıyla. **Zip yok** (açıkça istenmedikçe).
- **React ↔ Angular ortak dosyalar** (bkz. §5) gövdeleri birebir aynı olmalı; birinde değişen diğerinde de değişir.
- Yeni arayüz metni → **iki `messages.ts`'e de** (TR + EN).
- Yorum dili Türkçe; mevcut yorum üslubunu (neden yazıldığını anlatan blok yorumlar) koru.
- Commit / push kullanıcı istemedikçe yapılmaz.

---

## 2. Proje özeti

Futbol maç tahmini uygulaması: API-Football fikstür + istatistik, Gemini Google araması ile eksik oyuncu / hakem /
form / yayıncı araştırması, AI (varsayılan **Gemini**) ile istatistik tabanlı tahmin; Poisson / Dixon-Coles / negatif
binom ile olasılık, 10 seçilmiş tahmin, ikinci yarı analizi, isabet takibi.

| Katman | Teknoloji |
|---|---|
| Backend | .NET 10, ASP.NET Core, EF Core (Npgsql), Supabase Postgres |
| Önbellek / kilit | Redis (StackExchange.Redis 3.x) |
| Kuyruk | Kafka (tahmin kaydı, DLQ) — `Kafka:Enabled` |
| Zamanlanmış işler | Hangfire (PostgreSQL `hangfire` şeması; testlerde InMemory), `DailyForecast:Enabled` |
| Frontend (canlı) | Angular (`frontend-angular/`) |
| Frontend (eş) | React + Vite (`frontend/`) — Angular ile aynı davranış |
| Altyapı | AWS VPS `/opt/matchforecast`, Docker Compose, Cloudflare Tunnel, Azure Pipelines (self-hosted agent `matchforecast-vps`) |
| Domain | matchforecast.online |

---

## 3. Dizin haritası

```
backend/
  MatchForecast.Api/            Controllers, Program.cs (tüm DI + middleware), Options/, Services/
    Services/Forecast/          ForecastService (ana akış), ForecastPrompt, SecondHalf*, DailyForecastJob,
                                PreMatchRefreshJob, HalfTimeAnalysisJob, DailyForecastCatchUpService,
                                ForecastDailyLimit, ForecastCatalog, PredictionSelector,
                                ProjectionBuilder, MarketBlender, JobRunStore, AiUsageStore, ForecastStore
    Services/Absences/          GeminiAbsenceResearcher (Google araması), SquadMatcher, SourceLinkChecker
    Services/Accuracy/          ResultSettlementWorker, AccuracyReportBuilder, ApiFootballResultProvider
    Services/Security/          AuthService, JwtTokenService, TwoFactor, PermissionPolicyProvider, DisposableEmailDomains
    Services/Guest/             GuestAccess (misafir: yalnız bugünün Süper Lig maçları), MatchDateAccess
    Services/AppSetting/        DatabaseSettings (ayarları DB'den yükler, gizlileri şifreler, migration'ı uygular)
    Services/Health, Kafka/     sağlık kontrolleri, DLQ
  MatchForecast.Infrastructure/ Dış servisler (Api → Infrastructure; tersi yok)
    AI/                         IForecastAiClient, AiCompletion, AiUpstreamError; Gemini/, Claude/, Groq/, Ollama/
    ApiFootball/                IOddsProvider, ApiFootballOddsProvider, kota, PopularLeagues, CountryCodes
    Redis/                      IRedisCacheService (+ InMemory sahte), TryLockAsync, AcquireLockAsync/ReleaseLockAsync
    Email/ Weather/ Links/ Referees/ Kafka/ Persistence/ Options/
  MatchForecast.Data/           Entity, AppDbContext, Migrations, Seed (roller, yetkiler, popüler takımlar)
  MatchForecast.Models/         Request / Response DTO'ları
  MatchForecast.Common/         Enum'lar, IstanbulTime
  MatchForecast.Logger/         NLog, e-posta hata bildirimi
  MatchForecast.Tests/          xUnit + Moq + WebApplicationFactory
frontend/src/                   React (App.tsx, components/, api.ts, types.ts, i18n/messages.ts, styles.css)
frontend-angular/src/app/       Angular (app.ts/html, components/, core/)
scripts/check.sh                Push öncesi tüm kontroller; check-shared.sh ortak dosya karşılaştırması
.githooks/pre-push              check.sh'i çalıştırır (git config core.hooksPath .githooks)
azure-pipelines.yml             Test (backend + frontend) → Deploy (git pull + compose up --build)
docker-compose.yml / .prod.yml  Yerel / canlı
```

---

## 4. Doğrulama komutları

| Ne | Komut |
|---|---|
| Hepsi (pipeline ile aynı) | `./scripts/check.sh` (yalnız frontend: `./scripts/check.sh frontend`) |
| Backend | `dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj -c Release` |
| React | `cd frontend && npx tsc --noEmit -p .` (veya `npm run build`) |
| Angular | `cd frontend-angular && npx ng build && npx ng test --watch=false` (Vitest) |
| Ortak dosyalar | `bash scripts/check-shared.sh` (fark varsa `--fix`: React'i kaynak alıp Angular'a yazar) |
| Migration | `cd backend && dotnet ef migrations add <Ad> --project MatchForecast.Data --startup-project MatchForecast.Api` |

- AI oturumlarında NuGet çoğu zaman erişilemez: backend derlenemiyorsa `dotnet test`'i kullanıcı çalıştırır; bunu açıkça söyle.
- Migration **oluşturmak** geliştiricinin işi; **uygulamak** otomatik (açılışta `DatabaseSettings` → `MigrateAsync`).
  `MigrationTests` eksik migration'ı yakalar.

---

## 5. React ↔ Angular ortak dosyalar

`scripts/check-shared.sh` başlık (import / yorum) hariç gövdeyi karşılaştırır; pipeline'da fark = hata.

| React | Angular |
|---|---|
| `frontend/src/types.ts` | `frontend-angular/src/app/core/types.ts` |
| `frontend/src/api.ts` | `.../core/api.ts` |
| `frontend/src/Absences.ts` | `.../core/absences.ts` |
| `frontend/src/Market.ts` | `.../core/market.ts` |
| `frontend/src/AdminView.ts` | `.../core/admin-view.ts` |
| `frontend/src/styles.css` | `frontend-angular/src/styles.css` |
| `frontend/src/i18n/messages.ts` | `.../core/i18n/messages.ts` |
| `frontend/src/components/MatchStatus.tsx` | `.../core/match-status.ts` |
| `frontend/src/Home.ts` | `.../core/home.ts` (ana sayfa paneli: öne çıkan kartlar, isabet) |

Bileşenler ayrı yazılır ama aynı davranmalı (ör. `ForecastPanel.tsx` ↔ `forecast-panel.ts/.html`,
`MatchStats.tsx` ↔ `match-stats.ts/.html`). Angular yönetim paneli `@defer` ile yüklenir (bundle bütçesi).

---

## 6. Temel akışlar

**Tahmin (`ForecastService.GetForecastAsync`)**
1. Önbellek (`CacheKey(id)`) varsa → analiz kapalı mı kontrol (`EnsureOpenAsync`) → döner. Kullanıcı istekleri
   (`useSaved: true`: maça tıklama, popüler maçlar) önbellek yoksa DB'deki son tahmini döner; Gemini yalnızca
   hiç tahmin yoksa (ve analiz açıksa) ya da "Yeniden analiz et" ile çağrılır. İşler `useSaved: false` (önbellek düştüyse üretir).
2. Yoksa maç kilidi (`LockFixtureAsync`): süreç içi `SemaphoreSlim[64]` + Redis `forecast:lock:{id}` (5 dk TTL, sahipli,
   Redis yoksa fail-open). Kilit sonrası önbellek tekrar kontrol edilir.
3. Paralel: eksik oyuncu araştırması (Gemini + Google), form, hava, koçlar, kadrolar → `ForecastPrompt` → AI →
   `ProjectionBuilder` / `PredictionSelector` → önbellek + DB (Kafka açıksa kuyruktan).
4. Gösterimde: tam koç adı (`WithFullCoachNamesAsync`), hakem fotoğrafı (`WithRefereePhotoAsync`, Wikidata).
   Teknik direktör: resmi 11'deki ad önce (`CoachLineups`), yoksa `coachs` kaydı (1 gün); başlık `GET /api/matches/{id}/coaches` ile tahminden bağımsız gösterir.

**Analizin kapanması** (`ForecastService.ClosedReason` ↔ frontend `analysisClosed`, ikisi aynı kural):
`finished` (FT/AET/PEN/hükmen ya da başlamadan 3 saat sonra hâlâ NS), `cancelled` (PST/CANC/ABD),
`suspended` (INT/SUSP), `late` (2H'de 60. dk sonrası, ET/BT/P). Kapalı maçta tahmin bloğu yok; olaylar ve
(Admin için) istatistikler görünür.

**Zamanlanmış işler** (Hangfire, `DailyForecast:Enabled`):
- `DailyForecastJob` (varsayılan 00:15 TSİ): tüm Süper Lig + Türkiye Kupası + popüler takımlar + popüler liglerden
  `PopularCount` (30) maç. `SelectTargets` analizi açık maçları alır (başlamamış + 60. dk'ya kadar canlı).
  "Günün popüler maçları" = son çalışmanın seçtiği maçlar (`job_runs.fixture_ids`).
- `DailyForecastCatchUpService`: API planlı saatte kapalıysa açılışta bir kez telafi (`MissedRun`).
- `PreMatchRefreshJob` (maça 60 dk kala yenileme). `HalfTimeAnalysisJob` zamanlanmaz: admin paneli → Zamanlanmış işler →
  "İkinci yarı analizini çalıştır" (`POST api/admin/jobs/half-time/run`).
- Girişte ısıtma yok (kaldırıldı): Süper Lig maçlarını gece işi doldurur.

**AI sağlayıcısı:** `Ai:Provider` = Gemini | Claude | Groq | Ollama (boş/tanımsız → Gemini; açılışta okunur, değişince
API yeniden başlatılır). Yalnızca tahmin + ikinci yarıyı üretir; **eksik oyuncu araştırması her zaman `Ai:Gemini`**.
VAR/AVAR yalnızca ana aramada aranır (ikinci VAR araması kaldırıldı). Groq istemcisi hazır (`openai/gpt-oss-120b`, `Ai:Groq:MaxTokens`, `ThinkingLevel` → reasoning_effort). Şu an canlıda Gemini.

**Ayarlar:** `app_settings` tablosu (ortam + proje başına). Açılışta tabloda olmayan, boş olmayan değerler
appsettings/env'den kopyalanır; gizliler (`DatabaseSettings.SecretKeys`) şifreli. **DB değeri env/compose'u ezer.**
Canlıda ayar değiştirmek = panel ya da `app_settings` satırı (+ açılışta okunan ayarlar için yeniden başlatma).

**Yetki:** Roller Admin / User / Guest (`RoleSeed`); yetkiler `PermissionSeed` (`forecast.refresh`,
`forecast.unlimited`, `matches.any-date`, `jobs.manage`, `ai-usage.view`, ...). Yalnız-Admin UI: ✓ işareti,
"Yeniden analiz et", maç istatistikleri, piyasa karşılaştırması. Günlük maç limiti `Forecast:DailyMatchLimit` (5;
açık maçta tahmin önbellekteyse sayılmaz, önbellekte yoksa sayılır; kapalı maç — bitmiş/ertelenmiş/60'+ — sayılmaz;
Redis yoksa `forecast_requests`'ten sayılır). Rate limiting: `token` (IP, dk'da 10),
`ai` (kullanıcı/misafir IP, 10 dk'da 30), `cache-clear` (global, saatte 2) — sayaçlar Redis'te.

---

## 7. "Şunu değiştireceğim, nereye bakarım?"

| İş | Dosyalar |
|---|---|
| Yeni market / tahmin türü | `ForecastCatalog.cs` + isabet için `PredictionSettler` |
| Yeni metrik | `StatMetric`, `AiStatsResponse`, `ProjectionBuilder.Defs`, `ForecastPrompt` + frontend `types.ts` (×2) |
| Prompt | `ForecastPrompt.cs`, `SecondHalfPrompt.cs`, araştırma: `GeminiAbsenceResearcher.SystemPrompt` (+ `ForecastPromptTests`, `GeminiAbsenceResearcherTests`) |
| Araştırmaya yeni alan (hakem, yayıncı, form...) | `GeminiAbsenceResearcher` (Raw* tipleri + prompt) → `Models/Response/AbsenceReport.cs` → `types.ts` (×2) → `ForecastPanel` (×2) |
| Popüler lig | `Infrastructure/ApiFootball/PopularLeagues.cs` |
| Popüler takım | DB `popular_teams` (admin paneli → Zamanlanmış işler → Popüler takımlar) |
| Gece işi kapsamı / seçim | `DailyForecastJob.SelectTargets` (+ `DailyForecastJobTests`) |
| Analiz kapanma kuralı | `ForecastService.ClosedReason` **ve** `MatchStatus.tsx`/`match-status.ts` `analysisClosed` |
| Yeni AI sağlayıcısı | `Infrastructure/AI/<Ad>/`, `AiOptions` (özellik + `CurrentModel` + `CurrentPrices`), `Program.cs` kaydı, `DatabaseSettings.SecretKeys`, appsettings, test |
| Yeni ayar | Options sınıfı + `appsettings.json`; DB'ye ilk açılışta kendisi kopyalanır |
| Yeni endpoint | `Controllers/`, yetki `[RequirePermission(...)]`, AI üretiyorsa `[EnableRateLimiting(AiPolicy)]`, misafir kuralı `GuestAccess` |
| Yeni tablo / kolon | Entity + `AppDbContext` + migration (geliştirici oluşturur) |
| Arayüz metni | iki `messages.ts` (TR + EN) |
| Admin paneli sekmesi | React `components/admin/*`, Angular `admin-*-tab.*`; `AdminView.ts` (ortak) |
| Maç istatistikleri | backend `MatchesController.GetStatistics` (bitmiş maçta herkes, canlıyken Admin; başlamamışsa 204); `MatchStats.tsx` / `match-stats.*`; satırlar `statisticsRows` (ortak) |
| Oyuncu puanları | backend `MatchesController.GetPlayerRatings` + `ApiFootballOddsProvider.GetPlayerRatingsAsync` (`fixtures/players` + resmi 11 sırası/diziliş, yalnızca bitmiş maç; `player-ratings:v2`, 12 sa, boşsa 15 dk); `PlayerRatings.tsx` / `player-ratings.*` (saha + oyuna girenler); `ratingsTeams`, `ratingTone`, `bestRated` (Absences.ts, ortak) |
| Puan durumu | backend `MatchesController.GetStandings` + `GetStandingsAsync` (`standings?league=&season=`, lig+sezon başına 15 dk; `MatchSummary.LeagueId/Season`); `LeagueTable.tsx` / `league-table.*` (≥1500px sağda, altında aşağıda); bölge `standingZone` |

---

## 8. Testlerle ilgili tuzaklar

- `TestAuth.WithTestJwt`: ortam "Testing" (user-secrets ve DB ayarları yüklenmez), InMemory Redis + InMemory EF,
  sahte e-posta / Google.
- `Program.cs` bazı ayarları `builder.Build()`'den **önce** okur (`DailyForecast:Enabled`, `Ai:Provider`).
  `ConfigureAppConfiguration` bunlara yetişmeyebilir; testte kapatılması gerekenler için `UseSetting(...)` kullan.
- Mock'lar host'a singleton verildiğinde arka plan işleri de aynı mock'u çağırabilir; çağrı sayısında `Times.Once`
  yerine kuralı ölçen doğrulama tercih et.
- `Ai:Provider` boş metin olabilir (`?? ` yetmez) — `Program.cs` boşu Gemini sayar.

---

## 9. Deploy ve operasyon

- Pipeline: Test (backend + paylaşılan dosyalar + React + Angular) → Deploy (`/opt/matchforecast`: `git pull --ff-only`
  + `docker compose -f docker-compose.prod.yml up -d --build`). Redis container'ına dokunulmaz (veri korunur).
- Sunucu komutları `/opt/matchforecast` içinde: `docker compose -f docker-compose.prod.yml ps|logs api|restart api`.
- `.env` (repoda yok): `CLOUDFLARE_TUNNEL_TOKEN`, `ConnectionStrings__Supabase`, `AppSettings__EncryptionKey`;
  yeni gizli anahtar (ör. `Ai__Groq__ApiKey`) bir kez eklenir, ilk açılışta DB'ye şifreli kopyalanır, sonra silinebilir.
- Hangfire PostgreSQL'de (Supabase `hangfire` şeması, tabloları kendisi oluşturur): deploy'da kuyruk/geçmiş korunur, birden
  fazla örnekte planlı iş bir kez çalışır. Connection string yoksa (testler) InMemory + `DailyForecastCatchUpService`.
- Çok örnek: rate limit sayaçları Redis'te (`RedisFixedWindowRateLimiter`, Redis yoksa örnek başına bellek içi); kilitler
  `DistributedLock` (Redis, yoksa DB `distributed_locks`); bekleyen kayıtlar DB'de (`pending_registrations`).

---

## 10. Maliyet / kota referansı (son 30 gün ölçümü, `ai_usages`)

| purpose | istek/maç | girdi token | çıktı token | arama/istek |
|---|---|---|---|---|
| Absences (Gemini + Google) | ≈ 2,4 | ≈ 3.000 | ≈ 4.400 | ≈ 0,9 |
| Forecast | ≈ 2,0 | ≈ 1.700 | ≈ 1.500 | 0 |
| SecondHalf | ≈ 0,3 | ≈ 800 | ≈ 360 | 0 |

- Günde 30 maçta ≈ 1.950 Google sorgusu/ay (Gemini 3: ayda 5.000 ücretsiz, sonra $14/1.000; `Absences:MonthlySearchLimit`).
- Maliyetin çoğu Absences çıktı token'ı (düşünme). `Ai:Gemini:ThinkingLevel=low` ve `Absences:ThinkingLevel=low`.
- Fiyatlar `Ai:Gemini:InputPricePer1M=1.5` / `OutputPricePer1M=7.5` (gemini-3.6-flash standart; 2026 sonuna kadar
  tanıtım fiyatı bunun yarısı) → AI kullanım raporu tahmini $ gösterir. Gerçek fatura: Cloud Billing → Reports (SKU).
- `Absences:PreliminaryDaysAhead=2` (30 iken maç başına günde bir ön bilgi araması tekrarlanıyordu).
- Maç öncesi yenileme yalnızca resmi 11 açıklanınca yapılır (resmi 11'e ≈60 dk ve 30 dk kala iki kez bakılır), aramayı tekrarlamaz;
  resmi 11 yoksa (kadro vermeyen lig, hazırlık maçı) yenileme yok.
- Groq ücretsiz katmanı günlük token ile sınırlı (gpt-oss-120b ≈ 200K/gün); 30 maç/gün için sınırda.
- API-Football `injuries` / `sidelined` uçları kullanılmıyor; eksik oyuncu için aramayı azaltabilir (öneri).

---

## 11. Yakın geçmiş (son çalışma oturumu)

Tamamlananlar:
- Infrastructure projesi (dış servisler Api'den ayrıldı); keyed `IForecastStore` (Kafka fallback).
- Hakem ülke bayrağı + Wikidata fotoğrafı, yayıncı (TV) bilgisi (Gemini araması, yalnız Türkiye yayıncısı), maç
  istatistikleri (Admin; canlı ve **analizi kapanmış/biten** maçlarda da), `suspended` kapanma nedeni.
- Popüler takımlar tablosu + admin UI; e-posta kodlu kayıt (geçici e-posta engeli); SMTP gönderimine gerçek zaman aşımı
  (`Smtp:TimeoutSeconds`, varsayılan 20; `SendMailAsync` `Timeout`'u yok saydığı için token ile).
- Gece işi canlı maçları da alıyor (60. dk'ya kadar); `PopularCount` 30.
- Maç üretim kilidi Redis'e taşındı (`AcquireLockAsync`/`ReleaseLockAsync`, StackExchange `LockTake`/`LockRelease`).
- Groq istemcisi (OpenAI uyumlu, JSON modu); DeepSeek denendi ve **kaldırıldı**.
- `GuestAccessIntegrationTests` kararsızlığı (açılış telafisi mock'u ikinci kez çağırıyordu) → `UseSetting` + gevşek doğrulama.
- Uyarılar: CS0105 (yinelenen using), NU1903 (Newtonsoft.Json 13.0.3 doğrudan referans).

Son oturum (ölçeklenme + Redis kesintisi + ana sayfa):
- Hangfire PostgreSQL depolaması, rate limit Redis'te, `DistributedLock` (Redis → DB), bekleyen kayıt DB'de.
- Görünüm: öne çıkan kartlar ve puan durumu yüklenirken iskelet (`.skeleton`); kartta en olası sonuç vurgulu
  (`favouriteOutcome`, Home.ts); puan durumu altında bölge açıklaması (`standingZones`); maç listesinde takım logoları;
  skoru değişen maç satırı / başlığı 5 sn parlar ("Gol!"; `scoreChanges` Absences.ts, React `UseGoalFlash.ts`, Angular
  `core/goal-flash.ts`); ≤ 760 px maç listesi soldan çekmece ("Maçlar" düğmesi, Esc / arka plan / ✕ kapatır).
- Ana sayfa paneli (adımlar, öne çıkan maçlar; sağ sütunda — maç sayfasındaki puan durumu gibi `match-view`/`match-aside`, dar ekranda altta — son değerlendirilen maçlar ve isabet şeridi); `GET /api/matches/featured`, `GET /api/accuracy/summary`. Öne çıkan sıra: önce PopularTeams'teki bir takımın maçı (`FeaturedOutcome.Popular`, okunurken işaretlenir; 6 kartın içinde olur), sonra araştırmadaki `AbsenceReport.GlobalInterest` (0-100, aynı Gemini çağrısı), yoksa lig (`FeaturedImportance`); seçilen 6 kart saat sırasıyla gösterilir.
- `Absences:CacheMinutes=1440` (yapıldı): maç günü eksik oyuncu ve tahmin önbelleği bütün günü kapsar; maç öncesi yenileme
  ve "Eksikleri tamamla" aramayı tekrarlamaz (240 iken önbellek 04:15'te düşüp ikisi de her şeyi yeniden üretiyordu).
  DB'deki app_settings değeri JSON'u ezer: canlıda DB satırı da güncellenmeli.
- Kullanıcı tıklaması önbellek yoksa DB'deki tahmini döner (`useSaved`); VAR ikinci araması kaldırıldı; `HalfTimeAnalysisJob` elle.

- Form API-Football'dan: son 5 ve dinlenme (`RecentForm`), lig sırası ve iç saha / deplasman ortalamaları puan durumundan
  (`StandingsForm`, `StandingRow.Home/Away`, `standings:v2`). Gemini formda yalnızca yedek son 5 / son maç ister; xG ve PPDA
  kaldırıldı. Orta hakem adı API-Football'dan (`MatchSummary.Referee`), VAR/AVAR ve hakem istatistikleri Gemini'den.

Açık / öneri (onay bekleyen):
- `Absences:ThinkingLevel=low` sonrası eksik/hakem/form kalitesinin izlenmesi.
- API-Football `injuries` ucu ile arama azaltma; `fixtures?id=` cevabındaki events/statistics'i kullanıp ek istekleri kaldırma.
- Admin yönetimli `referees` tablosu (Wikidata'da olmayan hakem fotoğrafları için).
- React'e Vitest + ortak saf fonksiyon testleri; Playwright ile iki frontend'e ortak uçtan uca test.
- Redis `docker-compose.prod.yml`'de isimli volume (`redis-data:/data`) ile kalıcılaştırma.
- Migration'lar (geliştirici, oluşturulmadıysa): `AddDistributedLocksAndPendingRegistrations` (`distributed_locks`,
  `pending_registrations`) ve `AddApiFootballRequests` (`api_football_requests`).
- Oluşturulması gereken migration'lar varsa (`AddPopularTeams`, `RemoveSampleItems` vb.) `MigrationTests` uyarır.