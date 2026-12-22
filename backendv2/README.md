# MatchForecast v2 (Java)

V1 (.NET) ile aynı Supabase, Redis, SMTP, API-Sports anahtarı, JWT ve kullanıcıları kullanan Java sürümü. Kafka yerine RabbitMQ.

Spring Boot 4.2, Java 17. Sanal thread'ler Java 21 istediği için kapalı; JDK 21'e geçince `spring.threads.virtual.enabled: true` ile açılır.

## Neler var ?

| Uç | Açıklama |
| --- | --- |
| `POST /api/v2/auth/token` | Kullanıcı adı + şifre ile giriş (v1 ile aynı istek / yanıt ve HTTP kodları) |
| `POST /api/v2/auth/refresh` | Refresh token ile yenileme (v1'de alınan token da çalışır) |
| `POST /api/v2/auth/revoke` | Çıkış |
| `GET /api/v2/me` | Token'daki kullanıcı, rol ve yetkiler |
| `GET /api/v2/me/access` | Aynı kullanıcının DB'deki güncel rol ve yetkileri |
| `GET /actuator/health` | Sağlık ucu (token istemez) |

Henüz yok: hız sınırı, 2FA ikinci adımı (2FA'lı hesaplar 403 alır, v1'den giriş yapar), misafir / Google girişi, kayıt, şifre sıfırlama, tahmin üretimi.

## Ortam değişkenleri (`backendv2/.env`, repoya girmez)

```bash
ConnectionStrings__Supabase=Host=...;Port=5432;Database=postgres;Username=...;Password=...;SSL Mode=Require
AppSettings__EncryptionKey=<v1 ile aynı 32 byte base64 anahtar>
ASPNETCORE_ENVIRONMENT=Development   # Hangi app_settings satırları okunsun; varsayılan Development
RabbitMq__Enabled=false              # true: tahminler kuyruk üzerinden yazılır
```

Diğer her şey (Jwt, Auth, Redis, Smtp...) v1'in `app_settings` tablosundan okunur ve şifreli olanlar aynı anahtarla çözülür. DB'deki değer ortam değişkenini ezer (v1'deki gibi).

## Yerelde çalıştırma

```bash
cd backendv2
./mvnw verify                                       # Testler Supabase / Redis / RabbitMQ istemez
docker compose -f docker-compose.dev.yml up -d      # İsteğe bağlı: RabbitMQ (panel: localhost:15672)
./mvnw spring-boot:run                              # Ya da VS Code'da F5 (launch.json => envFile)
```

## Ortak kaynak kuralları

- **Supabase:** tabloların sahibi v1'in EF Core migration'larıdır. V2 şema değiştirmez (`ddl-auto: none`), `hangfire` şemasına dokunmaz. Yazdığı tek yerler: `users` (kilitleme sayacı, son giriş, yeniden hash), `refresh_tokens`, `forecasts`, `forecast_requests`.
- **Şifreler:** ASP.NET Core Identity V3 biçimi (PBKDF2-HMAC-SHA512, 100.000 iterasyon); v2'nin ürettiği hash v1'de de geçerlidir.
- **Redis:** v2 önbelleği `MatchForecastV2:` önekiyle yazar; v1'in "Cache Temizle" işlemi bu anahtarlara dokunmaz.
- **RabbitMQ:** `matchforecast.forecast` exchange => `matchforecast.forecast.generated` kuyruğu => DB. Bozuk mesaj veya 3 başarısız deneme => `matchforecast.forecast.generated.dlq`. Gövde ve başlıklar v1'in Kafka mesajıyla aynı.
- **Arka plan işleri:** gece analizi, maç öncesi yenileme, sonuç işleme ve push şimdilik yalnızca v1'de çalışır.