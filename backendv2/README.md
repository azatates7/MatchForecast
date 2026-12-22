# MatchForecast v2 (Java)

V1 (.NET) ile aynı Supabase, Redis, SMTP, API-Sports anahtarı, JWT ve kullanıcıları kullanan Java sürümü. Kafka yerine RabbitMQ.

Spring Boot 4.2, Java 17. Sanal thread'ler Java 21 istediği için kapalı; JDK 21'e geçince `spring.threads.virtual.enabled: true` ile açılır.

## Neler var ?

V1'in uçları `/api/v2/...` altında aynı istek ve yanıt gövdeleriyle bulunur.

| Uçlar | Açıklama |
| --- | --- |
| `/api/v2/auth/...` | Giriş, 2FA, misafir, Google, kayıt, şifre sıfırlama, telefonla kurtarma, refresh, çıkış |
| `/api/v2/me/...` | Hesap, güncel yetkiler, 2FA, kurtarma telefonu, bildirimler, favoriler |
| `/api/v2/matches/...` | Maç listesi ve ayrıntıları, tahmin (`?refresh=true`: yeniden analiz), ikinci yarı analizi, öne çıkanlar |
| `/api/v2/ask` | "Bana Sor" sohbeti |
| `/api/v2/accuracy/...`, `/api/v2/ai-usage` | Tahmin isabeti ve AI kullanımı |
| `/api/v2/share/{id}`, `/api/v2/links/...` | Paylaşım önizlemesi, Transfermarkt bağlantıları |
| `/api/v2/admin/...`, `/api/v2/users`, `/api/v2/roles`... | Yönetim: kullanıcı, rol, grup, yetki, ayarlar, önbellek, işler, DLQ |
| `/actuator/health/liveness`, `/actuator/health/readiness` | Sağlık uçları (token istemez) |

V1'den kasıtlı farklar: zamanlar +03:00 ile döner, doğrulama hatası tek mesajdır.

## Klasörler

- `src/main/java`: controller, servis ve işler.
- `src/models/java`: API modelleri. İstek gövdeleri `models/request`, yanıt gövdeleri `models/response`, ortak türler `models/common` altındadır.
- `src/test/java`: testler.

## Ortam değişkenleri (`backendv2/.env`, repoya girmez)

```bash
ConnectionStrings__Supabase=Host=...;Port=5432;Database=postgres;Username=...;Password=...;SSL Mode=Require
AppSettings__EncryptionKey=<v1 ile aynı 32 byte base64 anahtar>
ASPNETCORE_ENVIRONMENT=Development   # Hangi app_settings satırları okunsun; varsayılan Development
RabbitMq__Enabled=false              # true: tahminler kuyruk üzerinden yazılır
JobsV2__ForecastListener=false       # V1 çalışmıyorsa ve RabbitMQ açıksa true: kuyruğu v2 tüketsin
```

Diğer her şey (Jwt, Auth, Redis, Smtp...) v1'in `app_settings` tablosundan okunur ve şifreli olanlar aynı anahtarla çözülür. DB'deki değer ortam değişkenini ezer (v1'deki gibi).

## Yerelde çalıştırma

```bash
cd backendv2
./mvnw verify                                       # Testler Supabase / Redis / RabbitMQ istemez
docker compose -f docker-compose.dev.yml up -d      # İsteğe bağlı: RabbitMQ (panel: localhost:15672)
./mvnw spring-boot:run                              # Ya da VS Code'da F5 (launch.json => envFile); port 8080
cd ../frontend && npm run dev                       # React: /api/v2 istekleri localhost:8080'e gider
```

## Ortak kaynak kuralları

- **Supabase:** tabloların sahibi v1'in EF Core migration'larıdır. V2 şema değiştirmez (`ddl-auto: none`), `hangfire` şemasına dokunmaz. Kullanıcı, tahmin, favori, ayar ve iş kayıtlarını v1 ile aynı tablolara yazar.
- **Şifreler:** ASP.NET Core Identity V3 biçimi (PBKDF2-HMAC-SHA512, 100.000 iterasyon); v2'nin ürettiği hash v1'de de geçerlidir.
- **Redis:** v2 önbelleği `MatchForecastV2:` önekiyle yazar; v1'in "Cache Temizle" işlemi bu anahtarlara dokunmaz. Üretilen tahmin ve maç üretim kilidi v1 ile ortaktır (`V1Keys`): birinin ürettiği tahmini diğeri hemen gösterir.
- **RabbitMQ:** varsayılan exchange, kalıcı kuyruk `matchforecast.forecast.generated` => DB. Bozuk mesaj veya 3 başarısız deneme => `matchforecast.forecast.generated.dlq`. Kuyruklar ve mesaj biçimi v1 ile ortaktır. V2 kuyruğu yalnızca `JobsV2__ForecastListener=true` iken tüketir.
- **Arka plan işleri:** v2'de hepsi yazılıdır ama varsayılan kapalıdır (`JobsV2__...`, liste `application.yml`'de). Bir iş v2'de açılmadan önce v1'deki karşılığı kapatılır (v1'de `JobsV1__ResultSettlement`, `JobsV1__FixtureCalendar`, `JobsV1__FavoriteNotifications`, `JobsV1__Cleanup` = `false`; Angular'ın iş paneli için `JOBS_PANEL_API=v2`).

## Canlı ortam

- `docker-compose.prod.yml`'deki `api-v2` servisi: `.env`'i v1 ile paylaşır, dışarıya port açmaz. Gereken iki değer `ConnectionStrings__Supabase` ve `AppSettings__EncryptionKey`; gerisi Production `app_settings` satırlarından gelir.
- nginx `/api/v2/` isteklerini v2'ye gönderir. Kontrol: `https://<site>/healthz/v2`.
- React sitesi `web-react` servisidir (`v2.matchforecast.online`); e-postalardaki adres `SITE_URL_V2`. Kurulum: `docs/operations.md`, "Docker ve CI/CD".
- `./storage` salt okunur bağlanır: haftalık fikstür dosyasını v1 yazar (v2 yazacaksa `STORAGE_V2_MODE=rw`).
- React (`frontend/`) v2'yi, Angular (`frontend-angular/`) v1'i kullanır. React'i yayınlamak için `web` => `build: ./frontend`. React'i v1'e döndürmek için imaj `VITE_API_BASE=/api` build argümanıyla derlenir, `frontend/share-api.conf` da v1'e çevrilir.
- Yalnızca v2'yi durdurmak v1'i ve Angular'ı etkilemez: `docker compose -f docker-compose.prod.yml stop api-v2`.
