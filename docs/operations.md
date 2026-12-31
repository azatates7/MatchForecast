# İşletim

Ayarlar, izleme, yönetim paneli, dağıtım, testler ve bilinen sorunlar. Genel bakış için [README](../README.md).

## Ayarlar veritabanında (`app_settings`)

Açılışta migration'lar otomatik uygulanır ve ayarlar `app_settings` tablosundan okunur. İlk çalıştırmada
appsettings.json / user-secrets / ortam değişkenlerindeki değerler tabloya kopyalanır; sonrasında **veritabanındaki
değer geçerlidir** (`.env`'yi değiştirmek tek başına yetmez).
- Ortamda kalması gereken yalnızca iki değer vardır: `ConnectionStrings:Supabase` ve `AppSettings:EncryptionKey`
  (32 byte base64; kaybolursa şifreli satırlar okunamaz).
- API anahtarları, şifreler ve JWT anahtarı AES-256-GCM ile şifreli saklanır, API yanıtlarında maskelenir
  (`GET /api/app-settings/{id}?reveal=true` ile açık hali).
- Değişiklik `/api/app-settings` (`app-settings.manage`) ile yapılır ve **yeniden başlatınca** geçerli olur.
  `DELETE` = varsayılana dön (bir sonraki açılışta dosya/secrets/env'den yeniden kopyalanır).
- Gece analizinin saatleri yönetim panelinden değiştirilir (hemen geçerli; `DailyForecast:Times`'a yazılır).
- Bağlantı dizesi yoksa (CI testleri) bu adım atlanır.

## İzleme ve bildirimler

| Katman | Ne yapar | Bildirim |
|---|---|---|
| `GET /healthz` | Liveness; hiçbir şeyi kontrol etmez. Docker healthcheck bunu kullanır (30 sn) | — |
| `GET /healthz/ready` | Veritabanı, Redis, (açıksa) Kafka ya da RabbitMQ. DB yoksa 503, Redis/Kafka/RabbitMQ yoksa 200 + Degraded | — |
| `HealthMonitorService` | `/healthz/ready` kontrollerini `HealthMonitor:IntervalSeconds` (120) aralıkla çalıştırır | Durum `ConsecutiveChecks` (2) kez üst üste değişince e-posta: "[MatchForecast][env] Sorun: ..." / "Düzeldi: ..." |
| **UptimeRobot** (dış) | `https://matchforecast.online/healthz/ready` adresini 5 dakikada bir kontrol eder | Kesintide "Monitor is DOWN", düzelince süreyle birlikte "Monitor is UP" e-postası (isteğe bağlı mobil uygulama / Telegram) |
| `EmailErrorNotifier` | İşlenmeyen 5xx hataları | Hata e-postası (4xx gönderilmez) |
| `ErrorNotifier` (v2, Java) | V2'nin 5xx hataları, aynı kurallarla | Hata e-postası; adres `/api/v2/...` ile başlar |

Dış izleme neden gerekli: sunucu, Docker veya API tamamen durursa uygulamanın kendi `HealthMonitorService`'i de durur
ve e-posta atamaz. UptimeRobot bu durumu dışarıdan yakalar.

**UptimeRobot kurulumu:**
1. uptimerobot.com => **New monitor** => **HTTP(s)**.
2. URL: `https://matchforecast.online/healthz/ready`, aralık **5 dakika**. nginx `/healthz` ile başlayan adresleri
   API'ye yönlendirir (`location /healthz`).
3. **Alert contacts**: e-posta (isteğe bağlı mobil uygulama veya Telegram).

**Test:** sunucuda `cd /opt/matchforecast`, sonra
- `docker compose -f docker-compose.prod.yml stop api` => 5–10 dk içinde DOWN e-postası; `start api` => UP e-postası.
- `stop redis` => `/healthz/ready` Degraded/503; hem UptimeRobot hem `HealthMonitorService` e-postası. `start redis` ile
  düzelir.

## Mesaj kuyruğu: Kafka ↔ RabbitMQ

Tahminler bir mesaj kuyruğu üzerinden veritabanına yazılabilir. Kafka ve RabbitMQ kodu birlikte durur; hangisinin
kullanılacağı ayarla seçilir, ikisi aynı anda açık olamaz (açılışta doğrulanır). İkisi de kapalıysa tahmin doğrudan
veritabanına yazılır. Kuyruğa ulaşılamazsa yayıncı yine doğrudan veritabanına yazar (fallback).

| Seçim | Ayarlar |
|---|---|
| Kafka | `Kafka:Enabled = true`, `RabbitMq:Enabled = false` |
| RabbitMQ | `Kafka:Enabled = false`, `RabbitMq:Enabled = true`, `RabbitMq:HostName/UserName/Password` |
| Kuyruksuz | ikisi de `false` |

Ayarlar veritabanında tutuluyorsa (Ayarlar tablosu) yönetim panelinden değiştirilir; değişiklik yeniden başlatınca
geçerli olur. Docker Compose'da RabbitMQ yalnızca profil ile başlar: `docker compose --profile rabbitmq up -d`
(yönetim arayüzü http://localhost:15672). Geçişte eski kuyruğun DLQ'su panelde görünmez; önce yeniden işlenmesi önerilir.

DLQ: tüketici bozuk mesajı ya da `MaxPersistAttempts` denemede kaydedilemeyen mesajı hata nedeniyle DLQ'ya taşır
(Kafka'da DLQ topic'i, RabbitMQ'da DLQ kuyruğu). Panelde **Test hatası gönder** bilerek bozuk bir mesajı ana kuyruğa
yazar; birkaç saniye içinde "JsonException: Forecast message has no match." nedeniyle DLQ'da görünür. Uçtan uca akışı
denemek içindir; kayıt panelden silinebilir.

## Yönetim paneli

Üst çubuktaki "Yönetim" düğmesi en az bir sekmeyi görebilen kullanıcıya çıkar. Adres tabanlıdır: `#admin` ilk görünen
sekmeyi, `#admin/<sekme>` ilgili sekmeyi açar; tarayıcının geri/ileri düğmeleri çalışır.

| Sekme (`#admin/...`) | İçerik |
|---|---|
| Kullanıcılar (`users`) | arama, oluşturma, roller, gruplar, şifre, silme |
| Roller (`roles`) | rol oluşturma, alana göre gruplanmış yetki listesi |
| Gruplar (`groups`) | roller ve aranabilir üye listesi |
| Yetkiler (`permissions`) | sistem ve özel yetkiler, hangi rollerde olduğu |
| AI kullanımı (`usage`) | günlük AI çağrısı, token, arama, tahmini maliyet (hepsi gerçek harcama); türe göre maliyet (tahmin, eksik oyuncu araması, ikinci yarı, Bana Sor); tahmini üretilen maç sayısı (bir maçın birkaç tahmini tek sayılır, son başarılı tahminin satırında görünür); API-Football kotası |
| Tahmin isabeti (`accuracy`) | market bazında isabet, olasılık aralıkları, son maçlar |
| DLQ (`kafka`) | açık mesaj kuyruğunun (Kafka ya da RabbitMQ) kaydedilemeyen tahmin mesajları; yeniden işle / sil / tümünü sil / **test hatası gönder** |
| Zamanlanmış işler (`jobs`) | gece analizi: çalışma saatleri (saat/dakika seçilir, birden fazla), sonraki çalışma, ilerleme ve başlatan, son 3 çalışma (kalıcı, `job_runs`), **Eksikleri tamamla**, **Şimdi çalıştır**; maç öncesi güncellemenin durumu ve son 5 çalışması |
| Güvenlik (`security`) | kendi hesabının iki adımlı doğrulaması; yetki istemez, paneli açabilen herkese görünür |

**Admin için zorunlu 2FA (geçiş süresi yok):**
- 2FA'sı kapalı Admin'in token'ına Admin rolü ve yetki yazılmaz; `/api/me` `twoFactorRequired: true` döner ve
  uygulama üstte "İki adımlı doğrulama zorunlu" kurulum kutusunu açar. Kurulum bitip **Tamam**'a basılınca token
  yenilenir, yönetim yetkileri gelir. Yeni eklenen Admin'ler ilk girişte aynı ekranı görür.
- Kural öncesi üretilmiş Admin token'ları (`mfa` claim'i yok) yayından hemen sonra yetki vermez (403); sayfa
  yenilenince yeni kurala göre token alınır.
- Admin kendi 2FA'sını kapatamaz. Telefonunu kaybeden Admin: kurtarma kodu ile girer veya başka bir yönetici
  `DELETE /api/users/{id}/2fa` ile sıfırlar; sonraki girişte kurulum ekranı yeniden açılır.
- Tek Admin telefonunu ve kurtarma kodlarını kaybederse: veritabanında `users.two_factor_enabled = false` yapılır,
  girişte kurulum ekranı açılır.

## Favori maç bildirimleri (Web Push)

Giriş yapmış kullanıcı maç listesindeki yıldızla maçı favoriler (misafirde yok). Favori maç için giden bildirimler:
resmi 11'ler açıklanınca (maça en fazla 60 dk kala; açıklanmazsa bildirim yok), maç başlayınca, gol olunca (VAR iptal
ederse "gol iptal"), kırmızı kartta, devre arasında (varsayılan kapalı) ve maç bitince (varsa maç öncesi tahminin
sonucuyla). Tarama dakikada bir çalışır (`FavoriteNotificationWorker`, yalnızca v1); her bildirim en fazla bir kez gider.
Süren favori maçların hepsi tek API-Football isteğiyle okunur (`fixtures?ids=`, 20 maça kadar): favori maç sürerken
dakikada bir istek. Son bildirilen skor ve kart sayısı `match_favorites.live_*` kolonlarındadır.

Kurulum:
1. VAPID anahtar çifti üret (bir kez; değişirse tüm abonelikler geçersiz olur): `npx web-push generate-vapid-keys`
2. Sunucudaki `.env`'e ekle: `Push__PublicKey=...`, `Push__PrivateKey=...` ve API'yi yeniden başlat. Değerler
   `app_settings`'e kopyalanır (`Push:PrivateKey` şifreli). Anahtar yoksa push kapalıdır; yıldız yine çalışır.
3. Migration: `dotnet ef migrations add AddMatchFavoritesAndPush --project MatchForecast.Data --startup-project MatchForecast.Api`
   (`match_favorites`, `push_subscriptions` tabloları). Bildirim tercihleri için ayrıca:
   `dotnet ef migrations add AddNotificationPreferences --project MatchForecast.Data --startup-project MatchForecast.Api`
   (`users.lineup_notifications_off`, `users.kickoff_notifications_off`; varsayılan false = bildirim açık). Gol, kırmızı
   kart, devre arası ve maç sonu kolonları: `AddLiveMatchNotifications`. İlk migration
   henüz oluşturulmadıysa tek migration ikisini birlikte kapsar.

Bildirim tercihleri: üst bardaki zil (üyelerde). Altı tür ayrı ayrı açılıp kapanır, hesaba bağlıdır
(`GET/PUT /api/me/notification-settings`). Kapalı tür gönderilmez ama yine işaretlenir; sonradan açılınca geçmiş maç
için bildirim gelmez. Misafir yıldıza dokununca üyelik notu çıkar ("Ücretsiz kayıt ol" => kayıt formu).
Zilde bildirimi bekleyen maç sayısı (rozet) ve panelde liste (`GET /api/me/favorite-matches/pending`; yalnızca
`match_favorites` ve tercihten okunur). Favoriye eklerken tarayıcı bildirim izni verilmezse (reddedildi / pencere
kapatıldı) favori otomatik geri alınır ve not gösterilir.

iPhone / iPad: bildirim yalnızca ana ekrana eklenen sitede çalışır (iOS 16.4+). Safari sekmesinde yıldıza dokunan
kullanıcıya "Paylaş => Ana Ekrana Ekle" notu gösterilir. Site bu yüzden kurulabilir (manifest + simgeler, `public/`).
`sw.js` yalnızca bildirimleri gösterir, önbellek tutmaz; nginx onu önbelleklemez.

## İzleme: OpenTelemetry + Grafana Cloud

API izleri (trace), metrikleri ve Warning / Error loglarını OTLP ile Grafana Cloud'a gönderir (`Observability/Telemetry.cs`).
Sunucuda ek servis yok. `OTEL_EXPORTER_OTLP_ENDPOINT` boşsa OpenTelemetry hiç eklenmez (yerel, test ve CI etkilenmez).

Kurulum:
1. grafana.com'da Free hesap => stack => *Connections => OpenTelemetry (OTLP)*: endpoint ve token (Instance ID + API token).
2. Sunucudaki `.env`'e ekle (api servisi `env_file: .env` ile alır; değerler `app_settings`'e kopyalanmaz):
   ```
   OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf
   OTEL_EXPORTER_OTLP_ENDPOINT=https://otlp-gateway-<bölge>.grafana.net/otlp
   OTEL_EXPORTER_OTLP_HEADERS=Authorization=Basic <base64(instanceId:token)>
   OTEL_SERVICE_NAME=matchforecast-api
   # OTEL_TRACES_SAMPLER_ARG=0.1   # isteğe bağlı: izlerin %10'u (varsayılan hepsi)
   ```
3. `docker compose -f docker-compose.prod.yml up -d api`. Birkaç dakika içinde *Explore => Traces* altında `matchforecast-api`.
4. Kapatmak için `OTEL_EXPORTER_OTLP_ENDPOINT` silinip API yeniden başlatılır.

Ne gider:
- İz: gelen istekler (`/healthz` hariç), giden HTTP (Gemini, Groq, API-Football, Wikidata, push), EF Core SQL (parametre
  değerleri yok), Redis komutları; her Hangfire işi ayrı kök iz (`job DailyForecastJob.RunAsync`, `TelemetryJobFilter`).
- Metrik: ASP.NET Core, HttpClient, .NET runtime ve uygulamaya özel (`AppMetrics`, `ApiFootballMetrics`):
  `mf.ai.request.duration` (provider, purpose, outcome), `mf.ai.tokens` (provider, direction), `mf.ai.cost` (USD),
  `mf.apifootball.quota.remaining` / `.limit`, `mf.forecast.served` (source: cache / saved / generated),
  `mf.forecast.daily_limit_hit`, `mf.push.sent` (type, result), `mf.job.duration` (job_name, outcome).
- Log: yalnızca Warning ve üstü (NLog dosya / konsol aynen devam). İstek / yanıt gövdeleri (Information) gitmez.

Yerelde denemek: `docker run -p 3000:3000 -p 4318:4318 grafana/otel-lgtm` ve
`OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4318 OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf dotnet run`; Grafana
`http://localhost:3000` (admin / admin).

### Pano ve alarmlar

Dosyalar: `ops/grafana/matchforecast-dashboard.json` (uygulama panosu), `ops/grafana/alert-rules.yaml` (alarm kuralları).

**1. Panolar** (*Dashboards => New => Import*):
- `19924` ASP.NET Core ve `19925` ASP.NET Core Endpoint (.NET ekibinin hazır panoları): istek sayısı, süre, hata, Kestrel.
  Veri kaynağı olarak stack'in Prometheus'u (`grafanacloud-<stack>-prom`) seçilir; `job` = `matchforecast-api`.
- `matchforecast-dashboard.json` (*Upload dashboard JSON file*): hata oranı, p95, API-Football kota kullanımı, AI süresi /
  token / maliyet, gösterilen tahminler (önbellek / kayıt / yeni), günlük hak reddi, push, Hangfire işleri.
- Panelde veri yoksa metrik adını *Explore => Metrics* içinde `mf_` yazarak doğrulayın (OTLP dönüşümü: nokta => alt çizgi,
  saniye => `_seconds`, sayaç => `_total`). Maliyet metriği `mf_ai_cost_USD_total` olabilir; pano bunu desenle bulur.

**2. Bildirim kanalı** (*Alerting => Contact points => Add contact point*):
- E-posta: Integration = Email, adres(ler) girilir, *Test* ile denenir.
- Telegram: Telegram'da `@BotFather` => `/newbot` => bot token'ı alınır. Bota bir mesaj yazılıp
  `https://api.telegram.org/bot<token>/getUpdates` adresinden `chat.id` okunur. Integration = Telegram, *BOT API Token* ve
  *Chat ID* girilir. Token yalnızca Grafana'da durur (repoya, `.env`'e, sohbete yazılmaz).
- *Notification policies => Default policy* bu kanala yönlendirilir (ya da `service=matchforecast` etiketiyle ayrı bir politika).

**3. Alarmlar** (*Alerting => Alert rules => New alert rule*), her biri için: sorgu = `alert-rules.yaml`'daki `expr`,
koşul *IS ABOVE 0* (eşik ifadenin içinde), klasör `MatchForecast`, değerlendirme grubu 1 dk, *Pending period* = `for`:

| Alarm | Koşul | Bekleme |
|---|---|---|
| Hata oranı | 5 dk'da 5xx oranı > %5 (dakikada en az 3 istek varken) | 5 dk |
| Gemini yavaş | Gemini çağrılarının p95 süresi > 60 sn (15 dk) | 5 dk |
| API-Football kotası | Günlük kotanın > %90'ı kullanıldı | 5 dk |

Komut satırından tek seferde: `mimirtool rules load ops/grafana/alert-rules.yaml --address=<Prometheus URL>
--id=<Instance ID> --key=<token>` (bilgiler *Connections => Prometheus*; token yalnızca bu komutta).
Denemek için: kuralın *Preview* ekranı değeri gösterir; kanal *Test* düğmesiyle sınanır.

## Gece yarısını geçen maçlar

Maç listesi tarihe göre alınır; 23:00'te başlayan bir maç 00:00'dan sonra "bugün"ün listesinde yoktu. `MatchDay`
(Services/Forecast) bugünün listesine dün başlayıp hâlâ süren maçları ekler (`GET /api/matches`, `analyzed`, `picked`):
- Yalnızca bugünün listesi ve gece 06:00'ya kadar (İstanbul); dışında dünün listesi hiç sorulmaz.
- Maç bitince (FT / AET / PEN …) dünün listesinden düşer, bugünün listesinden de kalkar. Önbellek süresi uzatılmaz
  (canlıyken 1 dk; skor tazelenir).
- Dünün gece analizinde seçilen maç bugünün "popüler" süzgecinde de kalır. Misafir kuralı değişmez (yalnızca bugün).

## Maç bilgilerini elle düzeltme (yayıncı kanalı)

Kanal, maç başına yapılan tek araştırmadan gelir. Yeniden araştırma kanalı bulamazsa önceki tahmindeki kanal korunur.
Önce yayıncıların kendi sayfaları kullanılır (`BroadcastPages`):

- `Broadcasts:CupPageUrl` (A Spor): Türkiye Kupası.
- `Broadcasts:LeaguePageUrl` (beIN SPORTS "Bu hafta hangi maç, hangi kanalda"): Süper Lig, 1. Lig, Premier League, Championship, Primeira Liga,
  Ligue 1, Ligue 2. Adresin sonundaki numara haftalık artmaz; aynı sayfa güncellenir. Adres değişirse yalnızca bu ayar değiştirilir.

Sayfalar en sık 3 saatte bir okunur, bugünün ve yarının maçlarıyla eşleştirilir; okunamazsa son bilinen kanallar, o da yoksa araştırmanın bulduğu
kanal gösterilir. Boş bırakılan adres okunmaz. Öncelik: elle girilen, yayıncının sayfası, araştırma.

Gemini araştırması bir maçın Türkiye'deki yayıncısını bulamazsa ya da yanlış bulursa, kanal yönetim panelinden düzeltilir:
**Yönetim => Maç bilgileri**. Maç numarası ya da maç bağlantısı (`…/match/<id>`) yapıştırılır, "Getir" ile maç ve
araştırmanın bulduğu kanal görünür, yeni kanal yazılıp kaydedilir.

- Hemen geçerlidir (yeniden başlatma gerekmez); maç başlığında ve ana sayfa kartında bir sonraki istekte görünür.
- Okunurken uygulanır: kayıtlı tahmin, maç öncesi yenileme ve tahmin önbelleği değişmez, AI çağrılmaz.
- Ad tek biçimde saklanır ("tabii spor 1" => "Tabii Spor 1"). Alan boş bırakılıp kaydedilirse ya da "Kaldır" ile düzeltme
  silinir; araştırmanın bulduğu kanal geri gelir.
- Kayıtlar `match_overrides` tablosunda; yetki `matches.manage` (Admin örtük olarak sahip). İleride başka maç bilgileri
  (ör. stadyum) aynı sekmeye ve tabloya kolon olarak eklenir.
- Eski yöntemin (`app_settings` => `Forecast:BroadcastOverrides:<id>`) kayıtları artık okunmaz; varsa silinebilir.

## Teknik direktörler (Türkiye ligleri)

API-Football'un teknik direktör kaydı aylarca eski kalabildiği için Süper Lig, 1. Lig ve 2. Lig hocaları Transfermarkt'ın lig sayfalarından okunur
(`CoachPages`, v1 ve v2'de ortak Redis kaydı). Elle işlem gerekmez.

- `Coaches:PageUrls`: sayfalar, virgülle ayrılır: TR1 (Süper Lig), TR2 (1. Lig), TR3A (2. Lig Beyaz Grup), TR3B (2. Lig Kırmızı Grup). Boş bırakılırsa okunmaz ve API-Football'a dönülür.
- Sayfalar en sık 12 saatte bir okunur; okunamayan ya da biçimi değişen sayfa 1 saat sonra yeniden denenir ve uyarı loglanır ("Coach page ...").
- Hoca değişince yenisi başladığı günden itibaren geçerlidir; eski maçlar eski hocayı gösterir.
- 2. Lig sayfaları görevinden alınanları da listeler: yerine gelen yoksa ad boş kalır. Süper Lig ve 1. Lig sayfalarında bu liste yoktur;
  14 gün sayfada görünmeyen kulüpte öteki kaynaklara dönülür.
- Transfermarkt otomatik okumayı kısıtlayabilir (robots.txt, kullanım koşulları); istek sayısı bu yüzden düşük tutulur.

## Hakem atamaları (Türkiye lig ve kupa maçları)

Süper Lig, 1. Lig, 2. Lig, 3. Lig, Türkiye Kupası ve Süper Kupa maçlarının hakemi, VAR'ı ve AVAR'ı TFF'nin "Haftanın Hakemleri" sayfasından okunur
(`RefereePages`, v1 ve v2'de ortak Redis kaydı). Elle işlem gerekmez.

- `Referees:PageUrl`: sayfanın adresi. Boş bırakılırsa okunmaz.
- Öncelik: TFF, API-Football, araştırma (Gemini). Kart ortalamaları ve tarz araştırmadan gelir; araştırma başka bir hakem bulduysa onunkiler gösterilmez.
- Sayfa en sık 3 saatte bir okunur, bugün ile sonraki iki günün maçlarıyla eşleştirilir. Hakem tahminden sonra atanır ya da değişirse hazır tahminde de görünür.
- Sayfa okunamazsa son bilinen atamalar kullanılır, 15 dakika sonra yeniden denenir ve uyarı loglanır ("Referee page ...").

## Resmi 11'ler (Türkiye lig ve kupa maçları)

Resmi 11 önce API-Football'dan istenir. Aynı maçlarda API iki takımın 11'ini vermediyse (kupa maçlarında ve alt liglerde olur) eksik olan, TFF'nin
maç sayfasından okunur (`LineupPages`): ilk 11, yedekler ve teknik sorumlu. Elle işlem gerekmez.

- `Referees:MatchPageUrl`: maç sayfasının adresi (sonuna sayfa numarası eklenir). Boş bırakılırsa okunmaz. Numara hakem sayfasından gelir.
- Maça 45 dakika kaladan başlayarak maç başına en sık 5 dakikada bir okunur; bulunan kadro 30 dakika saklanır, sonra yine önce API'ye sorulur.
- Sayfada diziliş yoktur: kadro saha yerine listede görünür. Takım kadrosunda bulunmayan oyuncunun yalnızca adı ve numarası yazılır.
- Sayfa okunamazsa muhtemel 11 kalır ve uyarı loglanır ("TFF match page ..."). Açık sayfa eksik 11'i maç boyunca 5 dakikada bir yeniden sorar.

## Yapay zekaların skoru

Bu kart için ek API anahtarı gerekmez: Gemini'nin skoru asıl tahminden, ChatGPT, Claude, Grok ve Kumru'nun skoru haberlerden (kaynağıyla) gelir. Skoru bulunamayan model kartta yer almaz.

- Haberler Süper Lig, Türkiye Kupası ve Türk takımlarının Avrupa maçlarında eksik oyuncu aramasıyla birlikte aranır (`Absences:Enabled` açık olmalı). Kapatmak için `Absences:PublishedScores=false`.
- Arama sorgusu artabilir; `Absences:MonthlySearchLimit` sınırı aynen geçerlidir. Logda "published AI scores verified" satırı kaç skorun haberinde doğrulandığını yazar.
- Ayrıca haber sitelerinin listeleri doğrudan okunur (`ScoreNews`; site haritaları ve "yapay zeka" etiket sayfaları, 24 adres). Başlamamış bir maç açılınca ve son okumanın üzerinden 30 dakika geçtiyse okunur; iki sürüm aynı kaydı kullanır.
  Maçı açan en çok 3 saniye bekler; okuma daha uzun sürerse skor bir sonraki açılışta görünür.
- `ScoreNews:Pages`: adresler, virgülle ayrılır; verilirse varsayılan listenin yerine geçer, boş bırakılırsa siteler okunmaz. `Absences` ayarlarından bağımsızdır.
- Logda "AI score news read" satırı kaç sitenin okunduğunu ve kaç yeni haber açıldığını yazar.

Aynı adresler ("yapay zeka" etiket sayfaları hariç) maç önü haberlerindeki eksik oyuncular için de okunur (`AbsenceNews`): haber listesi 30 dakika, maçın
haberleri 1 saat önbellekte kalır (`match-news:v1`, `absence-news:v1:{id}`; iki sürümde ortak). Haberler araştırma ve yeniden analiz sırasında, en çok
15 saniye beklenerek okunur. Logda "Absence news for fixture" satırı kaç haber açıldığını ve kaçında eksik yazdığını gösterir.

## Kadro değerleri (UEFA maçları)

UEFA turnuvalarında iki takımın toplam kadro piyasa değeri maç başlığında, "Maç bağlamı" kartında ve tahmin prompt'unda
görünür. Değerler elle güncellenen statik dosyadan gelir: `backend/MatchForecast.Api/Data/squad-values.json` (derlemeye
gömülü; değişiklik dağıtımla gelir, önbellekteki tahminlere gösterilirken uygulanır). AI / arama çağrısı yok.

- Lig başına `source` ve `date`; `complete: false` olan ligde yalnızca bazı kulüpler var.
- Eşleştirme takım adıyla: büyük-küçük harf, Türkçe / aksanlı harfler, FC / SC / AC gibi ekler ve yıllar yok sayılır.
  API-Football'daki ad tutmazsa takımın `aliases` listesine eklenir. Dosyada olmayan takımda değer gösterilmez.
- Güncelleme: Transfermarkt'ın büyük güncellemelerinden sonra (yaz / kış transfer dönemi sonu, sezon sonu) ilgili
  ligin değerleri ve `date` alanı düzeltilir. `SquadValuesTests` dosyanın okunabildiğini ve örnek eşleşmeleri denetler.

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
- `docker-compose.prod.yml`'de iki site vardır: `web` (Angular, ana adres, v1 `api`) ve `web-react` (React, `v2.` alt adresi, `api-v2`). İkisi aynı veritabanını kullanır, hesaplar ortaktır.
  React sitesini açmak (bir kez):
  1. Cloudflare Tunnel => Public hostname: `v2.matchforecast.online` => `http://web-react:80`.
  2. Google Cloud => OAuth istemcisi => "Authorized JavaScript origins": `https://v2.matchforecast.online` (yoksa Google ile giriş çalışmaz).
  3. Sunucudaki `.env`: `SITE_URL_V2=https://v2.matchforecast.online/`, ardından `docker compose -f docker-compose.prod.yml up -d api-v2`. V2'nin e-postaları bu adrese götürür.

  Kapatmak: `.env`'den `SITE_URL_V2` silinir, `up -d api-v2` ve `docker compose -f docker-compose.prod.yml stop web-react` (sonraki deploy yeniden başlatır). Oturum ve bildirim izni adrese özeldir: kullanıcı yeni
  adreste yeniden giriş yapar; iki adreste de bildirime izin verirse aynı bildirimi iki kez alır.
- `api-v2`: nginx `/api/v2/` isteklerini buraya gönderir; durumu `/healthz/v2`. Yalnızca görüntüleme: zamanlanmış işler, tahmin üretimi ve yönetim paneli `api`'dedir (.NET). `.env`'deki eski `JobsV1__...`, `JobsV2__...`,
  `JOBS_PANEL_API` ve `STORAGE_V2_MODE` satırları etkisizdir, silinebilir. Ayrıntılar: `backendv2/README.md`.
  Kontrol: `curl -s https://matchforecast.online/ | grep -o '<app-root>\|<div id="root">'`.
- `site`: `pratiqapps/` klasöründeki pratiqapps.com tanıtım sitesi (statik, nginx). Cloudflare Tunnel'da `pratiqapps.com` ve
  `www.pratiqapps.com` => `http://site:80`. Kontrol: `curl -sI https://pratiqapps.com/`.
- `./storage` klasörü `api` konteynerine bağlanır; haftalık fikstür dosyası (`fixtures.json`) burada kalır. Klasörü Docker oluşturur, dosyayı
  uygulama ilk açılışta yazar. Ayarları `appsettings.json` içindeki `FixtureCalendar` bölümündedir (yönetim panelinde değil).
- `backend/Dockerfile`: `sdk:10.0` => `aspnet:10.0` (+ curl), port `8080`, `TZ=Europe/Istanbul`.
- Frontend Dockerfile'ları: `node:22-alpine` ile build => `nginx:alpine`. `nginx.conf` SPA'yı sunar, `/api/` ve
  `/healthz`'yi `http://api:8080`'e yönlendirir.
- Güvenlik header'ları: `security-headers.conf` (iki frontend'de aynı; `check-shared.sh` denetler) her location'a
  include edilir: Content-Security-Policy, nosniff, X-Frame-Options, Referrer-Policy, Permissions-Policy, HSTS.
  CSP satır içi script'e izin vermez: tema / dil ilk boyamadan önce `public/boot.js` ile ayarlanır; Angular'da
  `inlineCritical: false` (aksi halde stil yükleme için satır içi script eklenirdi). Yeni bir dış kaynak (analitik,
  CDN) eklenince CSP'ye de eklenmeli; tarayıcı konsolunda "Refused to load …" görünür. Acil durumda başlık adı
  `Content-Security-Policy-Report-Only` yapılarak engelleme kapatılır. Kontrol:
  `curl -sI https://matchforecast.online/ | grep -i content-security`.
- `azure-pipelines.yml`: `main`'e push => `dotnet test` => sunucuda `git pull --ff-only` ve
  `docker compose -f docker-compose.prod.yml up -d --build`. Angular build hatası deploy adımında görülür; push etmeden
  önce yerelde `npm run build` çalıştırın.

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

## Futbol veri kaynağı: API-Football ↔ Bzzoiro

Yönetim paneli => **Veri kaynağı** (`app-settings.manage`; yalnızca Angular). Seçim hemen ve iki sitede birden geçerli olur, yeniden başlatma gerekmez; aynı yerden geri dönülür.
Varsayılan API-Football'dur, Bzzoiro anahtarı girilmeden hiçbir şey değişmez.

| Grup | Veriler | Ayar |
|---|---|---|
| Maçlar | fikstür, skor, istatistik, puan durumu, form, geçmiş maçlar | `OddsProvider:Sources:Matches` |
| Oyuncular | resmi 11, kadro, eksikler, oyuncu puanı, maç olayları, teknik direktör | `OddsProvider:Sources:Players` |
| Oranlar | piyasa ortalaması | `OddsProvider:Sources:Odds` |

**Geçiş:** sports.bzzoiro.com'da ücretsiz hesap ve anahtar (günde 7.500 istek) => anahtarı sekmeye girip kaynağı seçmek => kaydetmek. Anahtar önce denenir; kabul edilmezse hiçbir şey değişmez. Anahtar `app_settings`'te şifreli durur (`OddsProvider:Bzzoiro:ApiKey`).

**Nasıl çalışır**
- `FootballSourceHandler` API-Football istemcilerinin önündedir. Bzzoiro seçiliyse `BzzoiroFootball` cevabı API-Football biçimine çevirir; ayrıştırma, önbellek ve hesaplar iki kaynakta aynıdır.
- Bzzoiro cevap veremezse (hata, kota, eşleşmeyen maç) o istek API-Football'a gider. O da veremezse kullanıcı hata görür.
- Numaralar `football_links` tablosunda eşlenir (başlama saati + iki takımın adı). Eşleşen maç, takım ve lig API-Football numarasını ve adını korur; kayıtlı tahmin ve favoriler bağlı kalır. Yalnızca Bzzoiro'da olan kayıt 1.000.000.000 + kendi numarasını alır. API-Football'a dönünce bu maçların karşılığı aranır, numaraları değişmez.
- Geçişten sonra API-Football aboneliğini birkaç gün açık tutmak eşlemeyi kolaylaştırır. Kapalıysa kayıtlı tahminler ve bilinen lig adlarıyla (`KnownLeagues`) eşlenir.
- v2 veriyi v1'den okur (`FOOTBALL_GATEWAY_URL`, `/internal/football/...`; nginx bu yolu iletmez, ortak API-Football anahtarı istenir). v1'e ulaşamazsa doğrudan API-Football'a gider.

**Bzzoiro'da olmayan seçili maçlar (`GapMatches`):** Bzzoiro bazı kupaları kapsamaz (ör. Türkiye Süper Kupa). Yalnızca Galatasaray (645), Fenerbahçe (611), Trabzonspor (998) ve Muş Sport Kulübü'nün (6536), yalnızca 4 ve 5 Ocak 2027 maçları API-Football'dan eklenir; takım ve gün listesi `GapMatches.cs` içindedir. `GapMatchUpdater` istekleri:
- Gece 00:05: günün listesi (gün başına bir istek; maç bulununca tekrarlanmaz, bulunmazsa ertesi gece denenir). Maç günü gecesi maç başına oran ve eksik oyuncu.
- Başlamadan 50 dk önce: maç + ilk 11 ve oran. İlk 11 yoksa başlama saatine kadar 5 dakikada bir.
- Maç başlayınca bitene kadar 5 dakikada bir tek istek: dakika, skor, olaylar, istatistik, oyuncu puanları.

Geceyi beklemeden denemek için: Yönetim => Veri kaynağı => **Şimdi kontrol et** (`POST /api/football-source/gap`; gün başına en çok bir istek, maçı bulunmuş gün sorulmaz). Aynı bölümde bulunan maçlar, oran ve ilk 11 durumu görünür.

Kayıt Redis'tedir (`football-gap:`); kullanıcı istekleri buradan karşılanır. Bu takım ya da lig için Bzzoiro'da karşılığı olmayan istekler (ör. puan durumu, kadro) günde en çok bir kez API-Football'a gider. Maç Bzzoiro'ya eklenirse ya da maçlar API-Football'a alınırsa istekler durur.

**Bzzoiro'da eksik kalanlar:** ilk yarı oranı, iç saha / deplasman puan tablosu, oranın kaç şirketten hesaplandığı, ayrılan teknik direktörler. Oyuncunun ilk 11 sayısı dakikadan yaklaşık hesaplanır.

## API-Football istek kaydı

`ApiFootballQuotaHandler` her API-Football cevabını `ApiFootballRequestLog` kuyruğuna atar (uç nokta, sorgu, HTTP durumu,
`errors` alanı, süre, kalan kota); `ApiFootballRequestLogWriter` birkaç saniyede bir toplu yazar (`api_football_requests`)
ve 30 günden eskileri siler. İstek kaydı isteği bekletmez ve hatası isteği bozmaz. Yönetim paneli => AI kullanımı: toplam,
uç noktaya ve güne göre sayılar, son 50 istek. Migration: `AddApiFootballRequests`.

Bzzoiro istekleri aynı tabloya `source = 'Bzzoiro'` ile yazılır (`BzzoiroRequestHandler`; migration `AddFootballRequestSource`). Kullanıldıysa aynı sekmede kendi kotası ve istek tablolarıyla ayrı görünür.

## Geliştirme notları

- **Dosya adlarında büyük/küçük harf (Windows):** Docker/Linux harf farkını önemser; diskteki ad, git'teki ad
  (`git ls-files`) ve import aynı olmalı. Harfi değiştirmek için iki adımlı `git mv` kullanın.
- **Yeni tablo / kolon:** entity ekleyip `dotnet ef migrations add <Ad> --project MatchForecast.Data --startup-project MatchForecast.Api`.
- **Yeni market:** `ForecastCatalog.cs`'e bir satır + isabet için `PredictionSettler`'a bir satır.
- **Yeni metrik:** `StatMetric`, `AiStatsResponse`, `ProjectionBuilder.Defs`, `ForecastPrompt` (+ frontend `StatMetric` tipi).
- **Yeni popüler lig:** `MatchForecast.Infrastructure/ApiFootball/PopularLeagues.cs` (ülke + lig adı + sıra).
- **Yeni arayüz metni:** iki `messages.ts`'e de (TR ve EN).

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
- Sarı kart isabeti maç istatistiğinden ölçülür; istatistik yoksa (kupa, küçük ligler) ya da maç uzatmaya gittiyse 90. dakikaya
  kadarki kart olaylarından. Kart henüz gelmediyse maç `Accuracy:CardsLookbackDays` (3) gün boyunca `CardsRecheckHours` (1)
  saatte bir yeniden sorulur. Penaltı tahmininin isabeti bilinçli olarak ölçülmez.
- React tarafında birim testi yok (yalnızca derleme); Angular'da yalnızca yönetim paneli ve uygulama kabuğu test ediliyor.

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
- [ ] Piyasa karşılaştırmasının isabetini ölçmek (model / piyasa / harman Brier skoru); iyi çıkarsa harmanı tahmine
      uygulamak.
- [ ] Premium üyelik: `forecast.unlimited` veya rol bazında farklı günlük limit.
- [ ] Migration'ları deploy adımında otomatik uygulamak.
- [ ] Lig ortalamaları ve kalibrasyon (isabet verisi biriktikçe).

## Kod kalitesi (SonarCloud)

Analiz `scripts/sonar.sh` ile yapılır (`dotnet-sonarscanner`: begin => derleme => testler + kapsama => end). Aynı script
yerelde ve Azure Pipelines'ta çalışır; Azure DevOps eklentisi gerekmez.

**Yerelde (Azure'a dokunmadan):** 1-3. adımlar yapıldıktan sonra repo kökünde:

```bash
export SONAR_TOKEN=<token>     # repoya, sohbete, .env'e yazılmaz
./scripts/sonar.sh             # organizasyon: azatates7, proje: azatates7_MatchForecast
```

Pipeline'a geçmek istenirse 4. adım yeterli. Kurulum bir kez:

1. **SonarCloud hesabı:** [sonarcloud.io](https://sonarcloud.io) => GitHub ile giriş => **+ => Analyze new project** => GitHub
   organizasyonu (`azatates7`) içe aktarılır, `MatchForecast` deposu seçilir. Organizasyon anahtarı (ör. `azatates7`) ve
   proje anahtarı (ör. `azatates7_MatchForecast`) proje sayfasında **Information** altında görünür.
2. **Otomatik analizi kapatmak:** Proje => **Administration => Analysis Method** => *Automatic Analysis* kapalı, *With other
   CI tools* seçili. (Açık kalırsa pipeline analizi "otomatik analizle çakışıyor" hatası verir.)
3. **Token:** Sağ üst profil => **My Account => Security => Generate Tokens** (tür: *Project analysis token*, proje:
   MatchForecast). Token bir kez gösterilir.
4. **Pipeline değişkenleri:** Azure DevOps => Pipelines => MatchForecast => **Edit => Variables**:
   - `SonarOrganization` = organizasyon anahtarı, `SonarProjectKey` = proje anahtarı (düz değişken),
   - `SONAR_TOKEN` = token (**Keep this value secret** işaretli).
   `SonarProjectKey` boşsa adım atlanır, eskisi gibi yalnızca testler çalışır.
5. **Çalıştırma:** `main`'e push. "Backend testleri + SonarCloud analizi" adımı: `begin` => çözüm derlemesi => testler
   (kapsama OpenCover biçiminde, `coverlet.collector`) => `end`. Sonuç SonarCloud'da (hatalar, kod kokuları, güvenlik
   bulguları, kapsama, tekrar eden kod) ve README rozetlerinde.
6. **Kalite kapısı:** Varsayılan "Sonar way" yeni koda uygulanır (yeni kodda kapsama ≥ %80, tekrar ≤ %3, yeni hata yok).
   **New Code** tanımı *Previous version* ya da *Number of days: 30* seçilebilir.

Notlar:
- Tarayıcı JRE'yi kendisi indirir; indiremezse self-hosted ajana Java 17+ kurulur (`sudo apt install openjdk-17-jre`).
- Migration'lar analiz ve kapsama dışıdır; `Program.cs` kapsama dışıdır.
- Frontend (TypeScript, CSS) varsayılan olarak taranmaz: JS/TS analizi ayrıca ~1 GB'lık Node.js süreci açar, 2 GB'lık
  sunucuda bellek bitiyor ve analiz düşüyor. Belleği yeterli makinede `SONAR_FRONTEND=1 ./scripts/sonar.sh` ile taranır
  (her analiz öncekinin yerine geçer; iki yolu karıştırmak TS bulgularını gidip getirir).
- Tarayıcının yerel çalışma klasörü `.sonarqube/` ve test çıktıları `TestResults/` `.gitignore`'dadır.