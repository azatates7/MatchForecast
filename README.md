# MatchForecast · Maç Analiz

[![Quality Gate](https://sonarcloud.io/api/project_badges/measure?project=azatates7_MatchForecast&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=azatates7_MatchForecast)
[![Coverage](https://sonarcloud.io/api/project_badges/measure?project=azatates7_MatchForecast&metric=coverage)](https://sonarcloud.io/summary/new_code?id=azatates7_MatchForecast)
[![Bugs](https://sonarcloud.io/api/project_badges/measure?project=azatates7_MatchForecast&metric=bugs)](https://sonarcloud.io/summary/new_code?id=azatates7_MatchForecast)

Futbol maçları için **açıklanabilir, olasılık tabanlı** maç analizi. Her maç için güncel veriyi (eksik oyuncular, hakem,
form, dinlenme, hava, resmi 11, piyasa oranları) toplar; yapay zekadan yalnızca istatistik **beklentilerini** alır ve
olasılıkları kodda, sayım modelleriyle (Dixon-Coles düzeltmeli Poisson, negatif binom) hesaplar. Tahminlerin isabeti maç
bitince otomatik ölçülür.

Canlı: [matchforecast.online](https://matchforecast.online)

![Ana sayfa](docs/images/home.png)

## Öne çıkanlar

- **Model + yapay zeka ayrımı:** yapay zeka bahis seçmez; gol, korner, kart ve penaltı beklentilerini verir. Olasılıklar,
  skor tablosu ve en olası 10 tahmin kodda hesaplanır; ilk yarı 1/X/2 bahis piyasasıyla harmanlanır.
- **Maç günü araştırması:** tek bir Google aramalı çağrıyla eksik / cezalı oyuncular, hakem ve VAR, muhtemel 11,
  Türkiye'deki yayıncı ve maçın küresel ilgisi. Form, lig sırası ve iç saha / deplasman ortalamaları API-Football'dan.
- **Maç öncesi yenileme:** resmi 11 açıklanınca tahmin kendiliğinden güncellenir (ek arama yapılmadan).
- **Canlı maç:** skor, olaylar, canlı puan durumu, devre arasında ikinci yarı analizi; bitmiş maçta oyuncu puanları.
- **İsabet takibi:** her tahmin maç sonucu geldiğinde pazar bazında değerlendirilir.
- **Gece analizi:** her gün 23:45'te ertesi günün Süper Lig, Türkiye Kupası ve popüler lig maçları hazırlanır
  (Hangfire, açılışta telafi, maliyet sınırları).
- **Yönetim paneli:** kullanıcı, rol, grup ve yetki yönetimi; AI ve API kullanım / maliyet raporu; işler; Kafka DLQ.
- **İki frontend, tek arayüz:** Angular 22 (canlı) ve React 19, birebir aynı ekranlar ve ortak çekirdek dosyalar
  (`scripts/check-shared.sh` ile denetlenir). TR / EN.

## Mimari

```mermaid
flowchart LR
  U[Tarayıcı<br/>Angular / React SPA] --> N[nginx]
  N -->|/api| A[.NET 10 Web API]
  A --> P[(PostgreSQL<br/>Supabase)]
  A --> R[(Redis<br/>önbellek, kilit, sınır)]
  A --> K[[Kafka<br/>tahmin kayıtları, DLQ]]
  A --> H[Hangfire<br/>gece analizi, maç öncesi yenileme]
  A --> F[API-Football<br/>maçlar, oranlar, kadrolar, puan durumu]
  A --> G[Gemini + Google Search<br/>maç günü araştırması]
  A --> L[LLM sağlayıcı<br/>Gemini / Claude / Groq / Ollama]
  A --> W[Open-Meteo, Wikidata, SMTP]
```

| Katman | Teknoloji |
|---|---|
| Backend | .NET 10 Web API, EF Core + Npgsql, Hangfire, Confluent.Kafka, StackExchange.Redis |
| Frontend | Angular 22 (signals, standalone) · React 19 + Vite |
| Veri | Supabase (PostgreSQL), Redis, Kafka |
| Dış servisler | API-Football v3, Gemini (Google Search grounding), Open-Meteo, Wikidata |
| Altyapı | Docker, docker compose, Cloudflare Tunnel, Azure Pipelines |

## Hızlı başlangıç

```bash
# 0) Redis (yerel)
docker run -d -p 6379:6379 redis:7-alpine

# 1) Backend
cd backend/MatchForecast.Api
dotnet user-secrets set "ConnectionStrings:Supabase" "Host=...;Port=5432;Database=postgres;Username=...;Password=...;SSL Mode=Require"
dotnet user-secrets set "AppSettings:EncryptionKey" "$(openssl rand -base64 32)"   # kaybetmeyin
dotnet user-secrets set "OddsProvider:ApiKey" "<api-sports anahtarı>"
# İsteğe bağlı ikinci kaynak; canlıda yönetim paneli => Veri kaynağı (docs/operations.md)
dotnet user-secrets set "OddsProvider:Bzzoiro:ApiKey" "<bzzoiro anahtarı>"
dotnet user-secrets set "Ai:Provider" "Gemini"                                    # Gemini | Claude | Groq | Ollama
dotnet user-secrets set "Ai:Gemini:ApiKey" "<anahtar>"                            # veya Ai:Claude:ApiKey / Ai:Groq:ApiKey / Ai:Ollama:*
dotnet user-secrets set "Jwt:SecretKey" "<en az 32 rastgele karakter>"
dotnet user-secrets set "Smtp:Password" "<Gmail uygulama şifresi>"                 # gerekmiyorsa Smtp:Enabled=false
dotnet user-secrets set "Admin:UserName" "admin"                                  # ilk Admin, bir kez oluşturulur
dotnet user-secrets set "Admin:Email" "<e-posta>"
dotnet user-secrets set "Admin:Password" "<şifre>"
dotnet run                                                                        # http://localhost:5080, API arayüzü: /scalar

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

## Testler

```bash
dotnet test backend/MatchForecast.Tests/MatchForecast.Tests.csproj   # DB / Redis gerekmez
cd frontend-angular && npm test -- --watch=false
./scripts/check.sh                                                    # backend + iki frontend + ortak dosya kontrolü
```

## Belgeler

- [Mimari](docs/architecture.md): klasör yapısı, kimlik doğrulama ve yetkiler, uç noktalar, ana sayfa, çoklu dil.
- [Tahmin modeli](docs/forecast-model.md): veri akışı, araştırma, olasılık hesabı, tahmin seçimi, canlı puan durumu.
- [İşletim](docs/operations.md): ayarlar, izleme, yönetim paneli, Docker ve CI/CD, testler, SonarCloud, bilinen sorunlar, yol haritası.

> Bu proje maç analizi sunar; bahis tavsiyesi değildir.