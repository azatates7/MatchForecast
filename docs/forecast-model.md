# Tahmin modeli

Veri akışı, araştırma, olasılık hesabı ve tahmin seçimi. Genel bakış için [README](../README.md).

## Nasıl çalışır

1. **Maçlar:** `ApiFootballOddsProvider` günün maçlarını çeker (canlı maç varsa liste önbelleği 1 dk), bitmiş maçları
   eler. Canlı maçlarda skor ve dakika listede ve tahmin başlığında görünür; frontend listeyi canlı maç varken dakikada bir
   yeniler. Listede Türkiye Süper Lig grubu her zaman en üstte gösterilir.
2. **Araştırma** (`Absences:Enabled`): `GeminiAbsenceResearcher` tek bir Google aramasıyla eksik oyuncuları, hakemi
   (maç başı kart/penaltı, VAR/AVAR; orta hakemin adı API-Football biliyorsa ondan) ve yedek olarak son 5 maçı ve son resmi
   maç tarihini (dinlenme günü) bulur. Sıra ve iç saha / deplasman gol ortalamaları aramadan istenmez (puan durumundan
   gelir); Gemini'den xG ve PPDA istenmez. VAR/AVAR bu aramada bulunamazsa ayrıca aranmaz; maç öncesi yenileme aramayı
   tekrarlamaz. Maç günü değilse liste "ön bilgi" olarak gösterilir ve maç günü yenilenir
   (`PreliminaryDaysAhead`, `PreliminaryCacheHours`). Ekranda "Maç bağlamı" kartı ve hakem kartı olarak görünür.
   Aramadan önce iki takımın kadrosu API-Football `/players/squads` ile alınır (Redis `squad:v1:{teamId}`, 7 gün; boş kadro
   1 gün) ve prompt'a "id: ad" listesi olarak eklenir. Model eksik oyuncu için `playerId` döndürür; id kadroda yoksa ad ile
   eşlenir (`SquadMatcher`: soyadı + baş harf, tek aday şartı). Eşleşen oyuncu mevki, forma numarası ve fotoğrafla
   gösterilir; eşleşmeyen veya fotoğrafı yüklenemeyen oyuncuda baş harfler görünür. Kadro alınamazsa liste yalnızca adla döner.
   Aramanın bulduğu liste, arama ve AI çağrısı yapmayan üç kaynakla tamamlanır (önbellekteki rapor her okunuşta da):
   - API-Football'un maça özel listesi (`/injuries?fixture=`).
   - **Maç önü haberleri** (`AbsenceNews`; Türkiye'deki maçlar ve Türk takımının Avrupa maçı): "... forma giyemeyecek" gibi kesin cümleler ve
     "Sakatlar: ..." listeleri okunur. Ad, iki kadroda tek oyuncuya uymalıdır; dönen, belirsiz ya da başka maçla ilgili cümle atlanır.
     Aramanın şüpheli yazdığı oyuncuyu haber kesin yazıyorsa haber geçerlidir. Haberler kaynak listesinde görünür.
   - Son lig maçının sakatları: bu maçın API listesi boşsa (kupa maçlarında olur) son 21 gündeki lig maçının listesine bakılır. Oyuncu şüpheli
     yazılır; cezalı ve o maçtan beri maç kadrosuna giren oyuncu alınmaz.
   Aynı aramada basının **muhtemel 11**'i istenir (ek arama yok; tam 11
   farklı oyuncu yoksa veya kesin eksik listesindeki oyuncuyu içeriyorsa takım atılır; oyuncular kadroyla eşlenir).
   **Resmi 11** API-Football `/fixtures/lineups` ile maça `Forecast:PreMatchMinutes` (45) kala sorulmaya başlar
   (`lineups:v2:{id}`; açıklanmadıysa ya da tek takımınki geldiyse 5 dk, ikisi de açıklandıysa 6 saat önbellek); resmi 11 varsa muhtemelin yerine geçer ve prompt'a girer.
   API yedekleri de veriyorsa (`substitutes`) prompt'a "Yedekler" satırı yazılır ve ekranda ilk 11'in altında gösterilir (iki takımın dizilişi de biliniyorsa tek sahada, yoksa takım başına kartta): maç kadrosu
   ilk 11 + yedeklerdir, ikisinde de olmayan oyuncu o maçta oynamaz. Gerekçedeki "formdaki oyuncu" yalnızca resmi 11'de (resmi 11
   yoksa muhtemel 11'de) görünen oyuncudan seçilir; 11 hiç bilinmiyorsa bu kural uygulanmaz.
   Resmi 11 açıklanmadan önce muhtemel 11'in altında **muhtemel yedekler** gösterilir: son 3 maçın maç kadrolarında (11 + yedek) en
   sık yer alan, muhtemel 11'de olmayan ve kesin eksik olmayan oyuncular (sayı son maçlardaki yedek sayısı kadar, en fazla 12).
   11'deki ve yedekteki oyuncunun **sezon ortalama puanı** (`LineupRatings`, API-Football `players`, 12 saat önbellek) okunurken eklenir, tahmine girmez.
   **Teknik direktör** önce resmi 11'den (`fixtures/lineups` takım başına `coach`: maça özel, hoca değişikliğini hemen
   yansıtır), yoksa API-Football `/coachs?team=` kaydından (kariyerinde bu takım için bitişi boş olan; `coach:v3:{teamId}`,
   1 gün; değişiklikleri geç işleyebilir) alınır (`CoachLineups`). Ekranda takım adının altında; başlık tahminden bağımsız
   `GET /api/matches/{id}/coaches` ile de okur (bitmiş / tahmini olmayan maçlar; maça 90 dk kala resmi 11'e bakılır).
3. **Veriye dayalı beklenti (`GoalBaseline`, `Forecast:GoalBaseline`):** ayrıntılar ve ölçümler "Sezon verisinden beklenti"
   bölümünde. Değer prompt'a başlangıç noktası olarak girer; modelin gol beklentisi bundan en fazla `GoalBaselineMaxDeviation`
   (%20; kupada `GoalBaselineCupMaxDeviation`, %30), korner / sarı kart / ilk yarı golü en fazla `StatsMaxDeviation` (%25) sapabilir.
   Sezon verisi alınamazsa puan durumundaki iç saha / deplasman ortalamaları kullanılır; o da yoksa yalnızca model çalışır.
4. **Prompt:** `ForecastPrompt` modelden yalnızca beklenen değerleri (λ) JSON olarak ister: `homeGoals`, `awayGoals`,
   `firstHalfGoals`, `corners`, `yellowCards`, `redCards`, `penalties` (Türkçe ve İngilizce gerekçeler aynı çağrıda).
   Araştırma sonuçları ve kurallar (hakem, form, dinlenme, ön bilgi, eksiklerin gol ve süre payı, ek bilgiler) prompt'a eklenir.
5. **Olasılıklar:** `ProjectionBuilder` değerleri doğrular/sınırlar (`Forecast:Max*`) ve dağılımları kurar:
   - toplam, ilk yarı ve ikinci yarı gol => Dixon-Coles skor tablosu (`Forecast:DixonColesRho`, varsayılan −0,10);
     **ikinci yarı = toplam − ilk yarı** (modelden ayrıca istenmez)
   - korner / sarı kart => negatif binom (`CornersDispersion`, `YellowCardsDispersion`)
   - ev/deplasman gol, kırmızı kart, penaltı => Poisson
6. **Tahmin listesi:** `PredictionSelector`, `ForecastCatalog`'daki seçeneklerden `MinPickProbability`–`MaxPickProbability`
   bandındakileri tercih ederek, her gruptan en fazla bir tane olmak üzere `PredictionCount` (10) tahmin seçer.
   Seçenek olasılıkları önce **kalibre edilir** (`ForecastCalibration`, `Forecast:Calibration`): son `CalibrationDays` (60)
   günün tahmin türü × 10 puanlık güven aralığındaki isabetine göre, en az `CalibrationMinSamples` (30) örnekli aralıkta,
   örnek sayısıyla yumuşatılmış ve en fazla `CalibrationMaxShift` (6) puan. Ham olasılık `Prediction.RawConfidence`'ta
   saklanır, kalibrasyon bununla öğrenir. Grup bazında ayrı alt sınır: `GroupMinProbability` (ör. `{ "MatchWinner": 60 }`).
   Korner, kırmızı kart ve penaltı listeye girmez ("Yok/Olmaz" çoğu maçta %70+ çıkar); tabloda ve sonuç bölümünde
   ("Maçta penaltı: Olur / Olmaz") gösterilir.
7. **Piyasa:** tahmin üretilirken `/odds` ile bahis şirketlerinin oranları alınır, marj çıkarılıp ortalanır. Model / piyasa / harman
   (`Forecast:MarketWeight`, 0,5) karşılaştırması `forecast.market` olarak `result_json`'a kaydedilir ve isabet raporunda izlenir.
   Ekranda Olasılıklar'ın altındaki **Piyasa oranları** kartı ortalama oranı, piyasa olasılığını ve ekrandaki tahminimizi yan yana
   gösterir; fark 10 puan ve üstündeyse belirtir (`MarketCard`, `Market.ts`).
   Maç sonu tahminine piyasa `Forecast:ResultMarketWeight` (0,2) ağırlıkla katılır (`MarketBlender.BlendGoals`): oranları en iyi
   açıklayan gol beklentisi bulunur ve modelinkiyle karıştırılır; 1/X/2, alt / üst, KG ve muhtemel skorlar aynı beklentiden çıkar.
   Oran 1 saat önbellekte tutulur. Ortalamalar herkese `GET /api/matches/{id}/market-odds` ile verilir; hiçbir bahis şirketinin adı ya da
   kendi oranı saklanmaz ve gösterilmez. Oran artık yoksa (bitmiş maç) kart tahminle saklanan ortalamaları kullanır.

**Önbellek (Redis, `MatchForecast:` önekiyle):** `fixtures:{date}`, `fixture:{id}`, `head-to-head:v1:{ev}:{deplasman}` (24 saat), `forecast:v6:{id}`, `odds:v3:{id}`,
`absences:v1:{id}` / `absences:v1:pre:{id}`. Tahmin süresi: `Ai:CacheMinutes`, ancak eksik araması varsa onunla
sınırlı (maç günü `Absences:CacheMinutes` = 1440 dk: gece araması bütün günü kapsar, gün içinde tekrarlanmaz; ön bilgide maç gününe kadar). Redis hatası önbellek ıskası sayılır.
Aynı maç için eşzamanlı istekler tek bir AI çağrısını bekler. Listede ✓ işareti tahmini önbellekte hazır olan maçlardır
(`GET /api/matches/analyzed`).

**Tarih ve limit kuralları:**
- Admin dışındaki kullanıcılar **dün, bugün ve yarın**ı seçebilir (`matches.any-date` ile her gün). Geçmiş günün
  listesi kayıtlı analizlerden kurulur (skoruyla); kayıtlı analiz açılabilir, yeni analiz üretilmez.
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
  `PopularLeagues`'te **ülke + lig adıyla** ve sırayla tanımlıdır (Hollanda (Eredivisie, KNVB Beker), FIFA A milli takım
  turnuvaları, UEFA A milli takım organizasyonları, Şampiyonlar Ligi, Premier League, La Liga, Serie A, Bundesliga, Avrupa Ligi,
  Ligue 1, Konferans Ligi, Primeira Liga, Championship). Böylece ör. Ermenistan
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
- **Ertesi günü önceden hazırlama (`MatchDay`):** varsayılan saat 23:45. 23:00'ten sonra başlayan çalışma ERTESİ günün
  maçlarını hazırlar (elle "Eksikleri tamamla" dahil; daha önceki çalışmalar bugünü). Bu çalışmanın araması maç günü
  araması sayılır (ön bilgi değil; eksik oyuncu ve tahmin önbelleği 24 saat, bütün maç gününü kapsar).
  Seçim ertesi günün "popüler maçları"dır: bir günün seçimi, o günün 00:00'ından 1 saat önce başlayan pencerede yapılan son
  çalışmadır. Bugünün listesi ve önbelleği 00:00'a kadar dokunulmadan kalır.
  **Ortak maç:** hedef maçın önbellekte maç günü verisiyle üretilmemiş (ön bilgi / eksiksiz) eski tahmini varsa silinip
  maç günü verisiyle yeniden üretilir; maç günü tahmini varsa atlanır.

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
  `data/people.csv` (`key_api_football` => `key_transfermarkt`; people'da yalnızca `type = player`). v0 dosyaları Haziran 2026'dan
  beri güncellenmiyor: sonradan çıkan oyuncular aramaya düşer. Adresler `Transfermarkt:TeamsCsvUrl` / `PeopleCsvUrl`.
- Kulüplerde reep'te API-Football numarası çoğu zaman boş olduğundan, Transfermarkt numarası olan tüm kulüpler adlarıyla
  içe aktarılır. Numara eşleşmesi yoksa ad anahtarıyla bulunur (`TransfermarktLinks.NameKey`: aksansız, "FC/SK/JK" gibi
  kısaltmalar atılmış): önce tam eşit ad, yoksa o adla başlayanlar ("Coventry" => "Coventry City"); kadın/genç/rezerv takımları
  elenir, birden fazla aday kalırsa Transfermarkt numarası en küçük olan seçilir. Bulunamazsa arama.
- reep'te kulüp adı çoğu zaman İngilizcedir ("FC Bayern Munich"), API-Football yerel adı verir ("Bayern München"). Bu yüzden
  aynı satırdaki ad biçimli kimlikler (`key_kicker`, `key_worldfootball`, `key_capology`, `key_clubelo`) ek ad anahtarı olarak
  ayrı satırlara yazılır; aramada düz anahtar bulunmazsa Almanca yazım denenir ("München" => "muenchen"). Bu değişiklikten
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

**Stat ve hava durumu:** Stat API-Football fikstüründen (`fixture.venue`), hava Open-Meteo'dan (stat şehri => koordinat, başlama
saatinin saatlik tahmini; ~15 gün ilerisi). Tahmin üretilirken prompt'a "Stat" ve "Hava" satırları girer; zorlu koşulda
(yağış ≥ 4 mm/sa, kar, fırtına, rüzgâr ≥ 40 km/sa veya hamle ≥ 60, sıcaklık ≥ 32 °C ya da ≤ −5 °C — `Weather:*`) model gol,
ilk yarı golü ve korneri ~%5-10 düşürür, sarı kartı hafifçe artırabilir; zorlu koşul yoksa havayı etkisiz sayar. Hava sonuçla
saklanır (`ForecastResult.Weather`) ve başlığın altında gösterilir; maç öncesi yenilemede güncellenir. Hava alınamazsa tahmin
havasız üretilir. Open-Meteo'nun anahtarsız uç noktaları ticari olmayan kullanım içindir; ticari kullanımda abonelik alıp
`Weather:ApiKey` ve `customer-` önekli adresler yazılmalıdır.

**Bitmiş maç başlığı:** Saat yerine skor, altında `MS` (uzatmada `UZ`, penaltıda `PEN`) ve `(İY x-x)`. Bağlantıyla açılan,
listede olmayan maçta tahmin kaydı maç öncesinden kalmışsa durum okunurken fikstürden (önbellekli) güncellenir.

**Form (son 5 maç):** API-Football'dan (`fixtures?team={id}&last=20`; yalnızca bitmiş resmi maçlar, hazırlık maçları hariç,
uzatma / penaltıda kazanan sayılır), gösterilen maçın başlama saatine göre hesaplanır (`RecentForm`): bitmiş maç açılınca maçın
kendi sonucu da girer, ileri tarihli maçta öncesindeki 5 maç; sonradan oynanan maçlar sayılmaz. Son maç tarihi (dinlenme süresi)
bu maçtan önceki maçtır. Analiz üretilirken prompt'a bu girer ve her okumada yeniden hesaplanır (önbellekteki form ezilir).
Gemini'nin formu yalnızca API verisi yoksa kalır. **Lig sırası ve iç saha / deplasman ortalamaları** API-Football puan
durumundan (`StandingsForm`; satırlardaki `home` / `away` bölümü, `standings:v2`, 15 dk): ev sahibi için iç saha, deplasman
takımı için deplasman maçları; tablo yoksa (kupa) boş. PPDA kaldırıldı; son 5 maçın xG'si API-Football'dan (`RecentXg`). Takım başına `OddsProvider:CacheMinutes` sürede bir istek.

**Saha formu (`VenueForm`):** iç sahada / deplasmanda son 5 **lig** maçı; kupa, Avrupa ve milli maçlar sayılmaz
(`ApiFootballOddsProvider.IsLeagueRound`, `league.round`). Ekranda "İç sahada son 4 lig maçında ..." yazar. Seriler tüm resmi
maçlardan sayılır (son 10).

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
popüler liglerden `DailyForecast:PopularCount` (30) maçı alır. **Popüler takımlar** (`popular_teams` tablosu; admin paneli =>
Zamanlanmış işler => Popüler takımlar) listesindeki takımların maçları da (hazırlık maçları hariç) lig popüler olmasa da
alınır ve kontenjana sayılmaz. Takım API-Football numarası + adla eklenir; numara admin maç listesinde takım adının yanında
görünür. Migration: `AddPopularTeams` (ilk 15 büyük Avrupa kulübüyle). Ayar `app_settings` tablosunda tutulduğu için mevcut kurulumda
değer elle güncellenmelidir. Migration: `AddJobRunFixtureIds` (`job_runs.fixture_ids integer[]`).

**Analizi kapalı maçlar:** Bitmiş (ya da başlama saatinden 3 saat sonra hâlâ "NS"), ertelenmiş / iptal edilmiş ve ikinci
yarıda 60. dakikayı geçmiş maçlarda (uzatma ve penaltılar dahil) Gemini ve Google araması
çalışmaz (`ForecastService.ClosedReason`, frontend `analysisClosed`). Ekran analiz istemez ("analiz ediliyor" yazısı çıkmaz),
başlık, maç olayları ve altında bir not gösterir. Listede olmayan maçta durum önce `GET /api/matches/{id}` ile öğrenilir.
API doğrudan çağrılırsa 409 döner; önbellekte hazır tahmin olsa da maçın başlamasından 60 dk sonra güncel durum kontrol edilir.
Maç izlenirken 60. dakika geçerse ekrandaki analiz gizlenir.
Maç bittiğinde ya da 60. dakika geçtiğinde kayıtlı maç öncesi analiz **herkese açıktır** (`ForecastService.IsSavedPublic`, frontend
`savedIsPublic`): "Maç öncesi analizi göster" düğmesi `GET /api/matches/{id}/forecast/saved` ile açar, AI çağrılmaz, günlük hak düşmez.
Misafir yine yalnızca açabildiği maçlarda (bugün, kendi ligi) görür. Ertelenen ya da durdurulan maçta Admin ve üye (dün / bugün / yarın) içindir.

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
dakikada bir yineler, bitince durur. Seçili maçın bilgisi sırasıyla: güncel liste => tek maç sorgusu => listeden son görülen
kopya => tahmindeki kopya. Tek maç önbelleği (`fixture:{id}`) canlıda ve başlama saati geçmiş "NS"de 1 dk, maç öncesinde
başlama saatine kadar, bitmişte normal süredir (önceden maç öncesi kopya başladıktan sonra da dönebiliyordu).

**Muhtemel skor ve xG:** Skor tablosundan (Dixon-Coles) en olası 3 ilk yarı ve 3 maç sonu skoru `Outcomes.LikelyScores` /
`LikelyFirstHalfScores` olarak döner. Ekranda (öne çıkan kart, yapay zekaların skoru, olasılıklar, ana sayfa, paylaşım) en olası sonuçla uyumlu
olan gösterilir: 1-1 tek başına en olası skor olsa da favori ev sahibiyse 2-1; olasılıklar kartında nedeni yazar. Maçın xG'si modelin ev/deplasman gol beklentisidir (ekranda sonuç çubuklarının altında).

**Maç öncesi güncelleme (`PreMatchRefreshJob`):** Hangfire 5 dakikada bir tarar (`DailyForecast:Enabled` ve
`Forecast:PreMatchRefresh` açıkken). Analizi olan maçlar (`forecasts` tablosunda kaydı olan; Redis ✓'ine bakılmaz çünkü maç
günü önbellek birkaç saatte dolar) başlamadan `Forecast:PreMatchMinutes` (45) ile 5 dk arası kala bir kez yenilenir.
- Yalnızca resmi 11 ile: iki takımın resmi 11'i açıklanınca tahmin `refresh=true` ile resmi 11'le üretilir; eksik oyuncu
  önbelleği silinmez, Google araması tekrarlanmaz. Pencerede her taramada (5 dk) resmi 11'e bakılır;
  iki takımınki de açıklanınca maç yenilenir, 11 geç açıklansa da tahmin güncellenir. 11'i hiç açıklanmayan maçta
  (kadro vermeyen lig) mevcut tahmin kalır; bunun bedeli maç başına en fazla 8-9 API-Football isteğidir.
- Resmi kadro ve eksikler (`OfficialSquad`): kadroda (ilk 11 + yedekler) olan oyuncu eksik listesinden çıkar, kadroda
  olmayan şüpheli "kadroda yok" olur. Hem prompt'ta hem okunurken uygulanır.
- Aynı saatte başlayan maçlar `Forecast:PreMatchParallelism` (2) kadar paralel işlenir; her maç kendi DI scope'unda.
- Her maç bir kez (`jobs:pre-match:done:{id}`, SET NX, 6 saat). Yenileme hata verirse ya da günlük AI sınırı doluysa işaret kaldırılır;
  maç, başlamasına 5 dk kalana kadar sonraki taramalarda yeniden denenir (her deneme yeni bir AI çağrısıdır). Taramalar üst
  üste binmez (`jobs:pre-match:running` kilidi). İşlenen taramalar `job_runs`'a (`pre-match`) yazılır.
- Açık sayfa (iki arayüzde `lineupRefreshDue`): maça 45 dk kaladan başlama saatine kadar 5 dakikada bir kayıtlı tahmini
  okur; resmi 11 ve yenilenen tahmin sayfa yenilenmeden gelir. AI çağrılmaz, günlük haktan düşmez, sekme arka plandayken durur.
- Ekranda: yenileme zamanı gelmediyse "Maç öncesi otomatik güncelleme: HH:mm" (`ForecastResult.PreMatchRefreshAt`, okunurken
  eklenir); tahmin maçtan en fazla 75 dk önce üretildiyse "Maç öncesi son durumla güncellendi".
  11 açıklanmış ama tahmin henüz onunla üretilmemişse (`LineupsAfterForecast`) "Resmi 11 ile güncellendi" yazılmaz.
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

## Sezon verisinden beklenti (`SeasonRatings`)

Ligin bu ve önceki sezon bitmiş maçlarından hesaplanır (`Forecast:SeasonRatings`; false ise yalnızca puan durumu):

- **Son maç ağırlığı:** maçın ağırlığı `GoalBaselineHalfLifeDays` (240) günde yarıya iner.
- **xG:** her maçta golün yerine %40 gol + %60 xG (`GoalBaselineXgWeight`).
- **Rakip gücü:** aynı maçlardan Elo; beklentinin %30'u Elo'dan (`GoalBaselineEloWeight`).
- **Kupa ve Avrupa:** takımların kendi ligindeki Elo'su + lig farkı (`LeagueStrength`: 27 üst lig, 22 alt lig; Türkiye'de 1., 2. ve 3. Lig dahil). Lig listede yoksa hesaplanmaz.
- **Kupada aynı üst ligden iki takım:** ligin xG'si varsa lig maçındaki hesap (gol, xG, Elo) kullanılır; sapma payı da ligdeki gibi %20'dir. xG yoksa ya da alt ligse yine
  yalnızca Elo. Korner, kart ve ilk yarı kupada kullanılmaz.
- **Takımların ligi:** kupa ve Avrupa maçında prompt'a her takımın bu sezonki ligi yazılır ("Aynı ligdeler" notuyla); model eski bilgisiyle yeni çıkan takımı alt ligde sanmasın.
- **Korner, sarı kart, ilk yarı golü:** lig ortalaması × iki takımın sapması; `StatsShrinkMatches` (20) ile ortalamaya çekilir. Sarı kartta hakemin aynı ligdeki maçlarının sapması da aynı yolla çarpılır.
- **Eksik oyuncu (`AbsenceImpact`):** kesin eksiklerin gol + asist payının `AbsenceWeight` (0,2) kadarı takımın beklentisinden düşer.
- **Hakem, VAR, AVAR:** Türkiye lig ve kupa maçlarında TFF'nin sayfası (`RefereePages`) => API-Football => araştırma.
- **Teknik direktör:** maçın resmi 11'i => Türkiye liglerinde Transfermarkt lig sayfası (`CoachPages`) => takımın son maçının 11'i => API-Football kaydı. Hoca yalnızca göreve başladığı günden sonraki maçlarda kullanılır; elle liste yoktur (operations.md).
- **Ek bilgiler (`MatchNotes`):** yeni teknik direktör (45 gün), 14 günde 4+ maç, 300 km üstü yol, penaltıcı. Yalnızca prompt'a girer; etkileri geçmiş maçlarda güvenle ölçülemedi.

API-Football isteği: maç istatistikleri 20'şerli alınıp `season-stats:v1` kaydında saklanır; lig başına ilk seferde en çok ~40 istek, sonra yalnızca yeni maçlar.

**Ölçüm (22 Aralık 2026).** Ayarlar 2025-26 ile seçildi, 2026-27 ile doğrulandı. AI katkısı olmadan yalnızca başlangıç değeri ölçüldü
(Premier League, Süper Lig, La Liga, Serie A, Bundesliga; sapma = 1/X/2 log-loss, düşük iyidir; xG yalnızca ilk iki ligde vardı):

| Sezon | Maç | Sapma, eski => yeni | Favorinin kazanma oranı, eski => yeni |
|---|---|---|---|
| 2025-26 | 1.649 | 1,036 => 1,000 | %49,0 => %51,7 |
| 2026-27 | 658 | 1,007 => 0,974 | %50,8 => %53,6 |

- Sarı kart hatası küçük ölçüde azaldı, kornerde anlamlı kazanç yok (takım farkı zayıf).
- Lig farkları 308 UEFA maçından çıkarıldı ve aynı maçlarda ölçüldü (1,030 => 0,946); ayrı bir sezonla doğrulanmadı.
- Piyasa ağırlığı (0,2) ölçülmedi: API-Football eski oranları vermiyor. Admin isabet raporundaki sürüm ayrımından (`v3`, `v4`, `v5`) izlenir.

### Maçın ortamı ve kadro (`v4`)

| Bilgi | Etkisi | Ayar | Sınıf |
|---|---|---|---|
| Tarafsız saha (final, süper kupa) | Ev sahibi avantajı kalkar | - | `VenueEffect` |
| Seyircisiz maç (araştırmadaki `closedDoors`, yalnızca duyurulduysa) | Avantajın %70'i kalır | - | `VenueEffect` |
| Aynı ligdeki son 5 karşılaşma | En fazla yaklaşık %8 | `HeadToHeadWeight` (0,04) | `HeadToHead` |
| Derbi (listedeki büyük rekabetler) | Sarı kart +%25, gol değişmez | `DerbyCardFactor` (0,25) | `Derbies` |
| Resmi 11'in gol + asist payı | Alışılmış 11'den farkın %20'si; eksik oyuncu payının yerine geçer | `LineupWeight` (0,2) | `LineupStrength` |
| Düzenli kaleci yok | Rakibin golü +%5 | `KeeperAbsenceWeight` (0,05) | `AbsenceImpact` |
| Savunma eksikleri | Rakibin golü en fazla +%10 | `DefenceAbsenceWeight` (0,1) | `AbsenceImpact` |

Sonradan eklenenler (`v5`):

| Bilgi | Etkisi | Ayar | Sınıf |
|---|---|---|---|
| Hakemin sarı kart ortalaması (lig maçı, hakem biliniyorsa) | Sarı kart beklentisi en fazla yaklaşık %15 değişir | `StatsShrinkMatches` (20) | `SeasonRatings` |
| UEFA rövanşı: ilk maçta geride kalan takım (ön elemeden yarı finale; final ve diğer kupalar hariç) | Kendi golü +%15 | `SecondLegWeight` (0,15) | `SecondLeg` |

**Turu kim geçer (`Qualification`):** turu belirleyen kupa maçında `Outcomes.QualifyHome` / `QualifyAway`. 90 dakika skor tablosundan (rövanşta ilk maçın averajıyla),
eşitlikte uzatma (gol beklentisinin üçte biri), o da eşitse penaltılar yarı yarıya. İki ayaklı eşleşmenin ilk maçında ve kuralı bilinmeyen kupada boştur.

Ek API-Football isteği: aradaki maçlar için maç başına 1 (24 saat önbellek). Ek AI çağrısı yok.

**Ölçüm (23 Aralık 2026).** AI katkısı olmadan, geçmiş maçlarda:

| Bilgi | Örnek | Sonuç |
|---|---|---|
| Alt ligler | 531 ulusal kupa maçı | Üst lig - 2. lig maçında sapma 1,508 => 1,389; daha alt liglerde 1,745 => 1,460 |
| Kupada aynı lig, xG var | 86 maç (İngiltere, Almanya, Türkiye) | Gol sapması 1,650 => 1,592 (kazanç 0,058 ± 0,024), 1/X/2 sapması 0,976 => 0,958 (0,018 ± 0,014) |
| Kupada aynı lig, xG yok | 165 maç | Kazanç yok (gol sapması 0,020 kötü); bu yüzden Elo hesabı kaldı |
| Aradaki maçlar | 1.935 lig maçı | Sapma 0,9951 => 0,9941 (2025-26), 0,9657 => 0,9624 (2026-27) |
| Derbi | 67 maç | Sarı kart beklenenin 1,33 ± 0,08 katı, gol 1,00 katı |
| Resmi 11 | 4.058 takım maçı | Payı %10'dan fazla yüksek 11 beklenenin 1,10 ± 0,04 katı gol attı; iki sezonda da küçük kazanç |
| Kaleci / savunma eksiği | 4.058 takım maçı | Etki belirsiz: kaleci yedekken rakip 1,06 ± 0,04 kat; bir sezonda kazanç, diğerinde kayıp. Katsayılar bu yüzden düşük |
| Tarafsız saha | 186 final ve süper kupa | Kâğıt üstündeki ev sahibi 1,42, rakibi 1,26 gol: fark küçük, örnek az |
| Seyircisiz maç | 5 lig, 2020-21 | Ev / deplasman gol oranı 1,16; diğer sezonlarda yaklaşık 1,24 |
| Hakemin sarı kart ortalaması | 2.216 lig maçı | Ortalama kare hata 4,561 => 4,493 (2025-26, kazanç 0,068 ± 0,023), 4,070 => 4,015 (2026-27, 0,055 ± 0,030) |
| UEFA rövanşı | 181 maç | Geride kalan takım beklenenin 1,26 ± 0,08 katı gol attı, öndeki 1,02 katı. %15 ile gol sapması 0,026 ± 0,011, 1/X/2 sapması 0,011 ± 0,007 azaldı |
| Penaltı serisi | 229 seri | Ev sahibi 115, deplasman 114 |

- Alt lig farkları ölçüldükleri maçlardan çıkarıldı; ayrı bir sezonla doğrulanmadı. Yeni sezonun kupa maçlarıyla yeniden bakılmalı.
- UEFA rövanşında örnek küçük olduğu için ölçülen etkinin yaklaşık yarısı kullanılır; ilk maçta geride kalan takımlar aynı sezonun lig aşamasında beklenen kadar gol attı (0,99 kat), yani etki takım gücü hatasından gelmiyor.
- xG koşulu, ligler ayrı ayrı incelendikten sonra konuldu ve örnek küçük (Türkiye 24 maç); isabet raporundan izlenmeli.
- Resmi 11 ve eksik oyuncu ölçümünde oyuncunun sezon sonu istatistiği değil, o maça kadarki maçları kullanıldı.

### Tahminin yanındaki bilgiler (`v6`)

`ForecastResult.Insights` tahmin üretilirken hesaplanır ve onunla saklanır; önceki tahminlerde yoktur. Olasılıkları değiştiren tek yenilik, şampiyonluğu garantileyen
takımın rakibinin gol beklentisidir. Diğerleri yalnızca gösterilir.

| Kart | Hesap | Ölçüm | Olasılığa katılır mı |
|---|---|---|---|
| Gol atma ihtimali (`ScorerChances`) | Takımın gol beklentisi, oyuncuların 90 dakikadaki golü ve beklenen süresiyle paylaştırılır; iki takımdan toplam 4 oyuncu | 8.072 oyuncu maçı: resmi 11 belliyken tahmin %21,9, gerçekleşen %22,8; 11 belli değilken %23,0 / %20,7 (bu yüzden 0,9 ile çarpılır) | Hayır |
| Oynarsa / oynamazsa (`PlayerImpacts`) | Her takımdan bir oyuncu (önce şüpheliler, sonra payı en yüksek olan); yokluğunda takımın gol beklentisi payı × `Forecast:AbsenceWeight` düşer | Katsayı kesin eksiklerle aynı | Yalnızca kesin eksikler |
| Maçın önemi (`SeasonStakes`) | Puan durumundan: şampiyonluk, Avrupa / yükselme, düşme hattı, iddiasız, garantiledi, düştü; lidere, bölgeye ve düşme hattına puan farkıyla yazılır | Beş lig, 2019-2025, son 6 hafta: şampiyonluğu garantileyen takım beklenenin 1,77 ± 0,18 katı gol yedi (69 maç). Düşme hattı 0,88, iddiasız 1,04: önceki haftalardan belirgin ayrılmıyor | Yalnızca garantileyen takımda: rakibin beklentisi × 1,3 |
| Kupada yedek kadro (`CupRotations`) | Rakibin ligi, sonraki maç, yoğunluk, tur, derbi; resmi 11 varsa dinlendirilen as sayısı | Alt lig rakibi ve 4 gün içinde maç: 1,49 ± 0,17 kat gol yedi (71 maç), dinlenmiş takımlar 1,02 ± 0,16 | Hayır |
| Duran top (`SetPieces`) | Son 5 maçın korner ortalaması, sezonun penaltıları (kullanılan / gol; kaynak vermiyorsa araştırmadan); Süper Lig ve 1. Lig'de gol türleri (`GoalTypePages`, TFF) | Korner gücü 2025'te kazanç sağlamadı, 2026'da küçük kazanç; tutarsız | Hayır |
| Belirsizlik aralığı (`ForecastRanges`) | Gol beklentileri hata payı kadar kaydırılır (yaklaşık %80 aralık) | Temel hata takım başına yaklaşık %8. Eksik bilgi için eklenen paylar ölçülmedi, temkinli seçildi | Hayır |

Gol türleri (`GoalTypePages`): TFF'nin maç sayfası her golü ayak, kafa, penaltı ya da kendi kalesine diye işaretler. Korner ya da serbest vuruştan geldiğini yazmaz; API-Football da vermez. Fikstür 6 saatte bir, oynanmış maç bir kez okunur.
Yedek kadro (`CupRotations`): resmi 11 yoksa muhtemel 11'de olmayan düzenli oyuncular da sayılır (en az orta, 4 ve üzeri yüksek). Muhtemel 11 seviyeyi düşürmez.

Yapay zekaların skoru: Gemini'nin skoru asıl tahmin cevabındaki `score` alanıdır. Diğer modellere sorulmaz; ChatGPT, Claude, Grok ve Kumru'nun skoru haberlerden alınır (`PublishedScores`, `ScoreNews`).
Kartta sitenin skoru (`Outcomes.LikelyScores` ilk sırası) da yer alır. Skorlar olasılıkları değiştirmez.

- Süper Lig, Türkiye Kupası ve Türk takımının Avrupa maçında, eksik oyuncu araştırması aynı aramada yayımlanmış ChatGPT, Gemini, Claude, Grok ve Kumru skorlarını da ister. Ayrı AI çağrısı yoktur.
- Sunucu haberi açar (`PublishedScoreChecker`). Başlığında ya da özetinde iki takım geçmeyen, maçtan 7 günden eski ya da tarihi okunamayan haber kullanılmaz; skor, modelin adından sonraki ilk skor değilse atılır.
- Kazananı başa yazan skor ("Galatasaray 2-1 kazanır", Galatasaray deplasmanda) çevrilir. Kartta skorun altında haber sitesi ve bağlantısı yazar; aynı modele farklı siteler farklı skor yazabildiği için ilk doğrulanan kullanılır.
- `ScoreNews`: sunucu haber sitelerinin listelerini kendisi okur (Google araması ve AI çağrısı yok) ve gece araştırmasından sonra çıkan haberleri de yakalar. Skorlar tahmin okunurken eklenir; araştırmanın bulduğu skor değişmez.
  Skoru doğrulayacak ikinci kaynak olmadığı için, hangi takımın golü olduğu belli olmayan yazım ("sarı-kırmızılılar 2-1 kazanır"), ilk yarının ve geçmiş maçların skoru alınmaz.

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