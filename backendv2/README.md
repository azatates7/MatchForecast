# MatchForecast v2 (Java)

V1 (.NET) ile aynı Supabase, Redis, SMTP, API-Sports anahtarı, JWT ve kullanıcıları kullanacak Java sürümü. Kafka yerine RabbitMQ denenecek.

## Şu an ne var ?

- Spring Boot 4.2, Java 17. Sanal thread'ler Java 21 istediği için kapalı; JDK 21'e geçince `spring.threads.virtual.enabled: true` ile açılır.
- V1'in ürettiği JWT'yi doğrular (aynı `Jwt__SecretKey`, issuer, audience; HS256; 30 sn saat toleransı).
- `GET /api/v2/me`: token'daki kullanıcı, rol ve yetkiler (v1 token'ı ile denenir).
- `GET /actuator/health`: sağlık ucu (token istemez).

Token üretimi (giriş, refresh) şimdilik yalnızca v1'dedir. DB, Redis ve RabbitMQ sonraki PR'larda eklenecek.

## Yerelde çalıştırma

```bash
cd backendv2
./mvnw verify                                   # Windows: mvnw.cmd verify (testler anahtar istemez)
export Jwt__SecretKey='<v1 ile aynı anahtar>'   # PowerShell: $env:Jwt__SecretKey='<anahtar>'
./mvnw spring-boot:run                          # http://localhost:8080
```

VS Code'da F5 ile çalıştırırken anahtar `backendv2/.env` dosyasından okunur (`launch.json` → `envFile`); `.env` repoya girmez.

V1'den token alıp deneme:

```bash
curl -H "Authorization: Bearer <v1 access token>" http://localhost:8080/api/v2/me
```

## Ortak kaynak kuralları (sonraki PR'lar için)

- **Supabase:** tabloların sahibi v1'in EF Core migration'larıdır. V2 şema değiştirmez (`ddl-auto: none`), `hangfire` şemasına dokunmaz.
- **Redis:** v2 önbelleği `MatchForecastV2:` önekiyle yazar. Kilit ve kota anahtarları (ör. `apifootball:quota`) bilerek ortaktır.
- **Arka plan işleri:** gece analizi, maç öncesi yenileme, sonuç işleme ve push şimdilik yalnızca v1'de çalışır.