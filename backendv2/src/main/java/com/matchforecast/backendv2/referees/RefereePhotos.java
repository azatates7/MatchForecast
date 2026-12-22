package com.matchforecast.backendv2.referees;

import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.Locale;

import com.matchforecast.backendv2.cache.V2Cache;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.http.client.SimpleClientHttpRequestFactory;
import org.springframework.stereotype.Component;
import org.springframework.web.client.RestClient;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/**
 * Hakem fotoğrafı Wikidata / Wikimedia Commons'tan; v1'deki WikidataRefereePhotoProvider ile aynı kurallar.
 * 1. Ad aranır (önce İngilizce, sonra Türkçe etiketler); açıklamasında "referee" / "hakem" geçen ilk sonuç alınır (aynı adlı futbolcu seçilmesin).
 * 2. O kişinin görsel (P18) özelliği okunur. Görseller serbest lisanslıdır; atıf için Commons dosya sayfası da döner.
 * Sonuç 30 gün, "bulunamadı" 7 gün önbellekte tutulur. Fail-open: hata olursa hakem fotoğrafsız gösterilir.
 */
@Component
public class RefereePhotos {

    private static final Duration FOUND_TTL = Duration.ofDays(30);
    private static final Duration NOT_FOUND_TTL = Duration.ofDays(7);
    private static final int MIN_NAME_LENGTH = 3;
    private static final Log LOG = LogFactory.getLog(RefereePhotos.class);

    private final RestClient rest;
    private final V2Cache cache;
    private final JsonMapper json;

    /**
     * @param cache V2 önbelleği
     * @param json JSON eşleyici
     */
    public RefereePhotos(V2Cache cache, JsonMapper json) {
        SimpleClientHttpRequestFactory requestFactory = new SimpleClientHttpRequestFactory();
        requestFactory.setConnectTimeout(Duration.ofSeconds(3));
        requestFactory.setReadTimeout(Duration.ofSeconds(5));
        // Wikimedia, istemcinin kendini tanıtan bir User-Agent göndermesini ister (v1 ile aynı).
        this.rest = RestClient.builder()
            .baseUrl("https://www.wikidata.org/w/api.php")
            .requestFactory(requestFactory)
            .defaultHeader("User-Agent", "MatchForecast/1.0 (https://matchforecast.online)")
            .build();
        this.cache = cache;
        this.json = json;
    }

    /**
     * @param refereeName Hakemin adı
     * @return Fotoğraf; bulunamazsa ya da kaynağa ulaşılamazsa null
     */
    public Photo find(String refereeName) {
        String name = refereeName == null ? "" : refereeName.strip();
        if (name.length() < MIN_NAME_LENGTH) {
            return null;
        }

        String key = "referee-photo:" + name.toLowerCase(Locale.ROOT);
        Photo cached = cache.get(key, Photo.class).orElse(null);
        if (cached != null) {
            return cached.url() == null ? null : cached;
        }

        try {
            String id = search(name, "en");
            id = id == null ? search(name, "tr") : id;
            Photo photo = id == null ? null : image(get("?action=wbgetentities&format=json&props=claims&ids={id}", id), id);
            cache.set(key, photo == null ? new Photo(null, null) : photo, photo == null ? NOT_FOUND_TTL : FOUND_TTL);

            return photo;
        } catch (RuntimeException ex) {
            // Geçici hata önbelleğe yazılmaz; bir sonraki görüntülemede yeniden denenir.
            LOG.warn("Referee photo lookup failed for " + name + ": " + ex.getMessage());

            return null;
        }
    }

    private String search(String name, String language) {
        JsonNode root = get("?action=wbsearchentities&format=json&type=item&limit=5&language=" + language + "&uselang=" + language + "&search={name}", name);
        for (JsonNode result : root.path("search")) {
            if (isReferee(result.path("description").asString("")) && result.path("id").isString()) {
                return result.path("id").stringValue();
            }
        }

        return null;
    }

    private JsonNode get(String uri, String value) {
        return json.readTree(rest.get().uri(uri, value).retrieve().body(String.class));
    }

    /**
     * @param description Wikidata açıklaması
     * @return "Turkish football referee", "Türk futbol hakemi" => true; "footballer" => false
     */
    static boolean isReferee(String description) {
        String lower = description.toLowerCase(Locale.ROOT);

        return lower.contains("referee") || lower.contains("hakem");
    }

    /**
     * @param root Wbgetentities cevabı
     * @param id Wikidata numarası
     * @return İlk görselin Commons adresleri; yoksa null
     */
    static Photo image(JsonNode root, String id) {
        for (JsonNode claim : root.path("entities").path(id).path("claims").path("P18")) {
            JsonNode file = claim.path("mainsnak").path("datavalue").path("value");
            if (file.isString() && !file.stringValue().isEmpty()) {
                String name = URLEncoder.encode(file.stringValue().replace(' ', '_'), StandardCharsets.UTF_8);

                return new Photo("https://commons.wikimedia.org/wiki/Special:FilePath/" + name + "?width=160",
                    "https://commons.wikimedia.org/wiki/File:" + name);
            }
        }

        return null;
    }

    /**
     * @param url Görsel; önbellekte null = bulunamadı
     * @param sourcePage Lisans / atıf sayfası
     */
    public record Photo(String url, String sourcePage) {
    }
}
