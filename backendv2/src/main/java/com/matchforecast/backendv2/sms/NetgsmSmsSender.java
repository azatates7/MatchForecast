package com.matchforecast.backendv2.sms;

import java.io.IOException;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.HttpRequest;
import java.net.http.HttpResponse;
import java.nio.charset.StandardCharsets;
import java.time.Duration;
import java.util.Base64;
import java.util.List;
import java.util.Map;

import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Component;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.json.JsonMapper;

/**
 * Netgsm REST v2 ile SMS; v1'deki NetgsmSmsSender ile aynı istek ve kurallar.
 * - POST {BaseUrl}sms/rest/v2/send, Basic auth (UserCode:Password), gövde { msgheader, encoding, messages: [{ msg, no }] }.
 * - Başarılı cevapta "code" "00"dır; diğer kodlar (yetki, başlık, bakiye) hata sayılır ve kodla birlikte fırlatılır.
 * - Türkiye numarası yurt içi biçime çevrilir ("+905321234567" => "5321234567"); yurt dışı "00" + ülke kodu ile gönderilir (Netgsm hesabında yurt dışı gönderim açık olmalı).
 * - encoding TR: Türkçe karakterler bozulmasın. Sms__Enabled=false iken gönderim yapılmaz.
 * Ayarlar v1 ile aynı adlardır (Sms__*; app_settings'ten de gelir).
 */
@Component
public class NetgsmSmsSender implements SmsSender {

    private final JsonMapper json;
    private final boolean enabled;
    private final String baseUrl;
    private final String userCode;
    private final String password;
    private final String header;
    private final Duration timeout;
    private final HttpClient http;

    /**
     * @param json JSON eşleyici
     * @param enabled Sms__Enabled
     * @param baseUrl Sms__BaseUrl
     * @param userCode Sms__UserCode
     * @param password Sms__Password
     * @param header Sms__Header (onaylı gönderici başlığı)
     * @param timeoutSeconds Sms__TimeoutSeconds
     */
    public NetgsmSmsSender(JsonMapper json, @Value("${Sms__Enabled:false}") boolean enabled,
                           @Value("${Sms__BaseUrl:https://api.netgsm.com.tr/}") String baseUrl, @Value("${Sms__UserCode:}") String userCode,
                           @Value("${Sms__Password:}") String password, @Value("${Sms__Header:}") String header,
                           @Value("${Sms__TimeoutSeconds:15}") int timeoutSeconds) {
        this.json = json;
        this.enabled = enabled;
        this.baseUrl = baseUrl.endsWith("/") ? baseUrl : baseUrl + "/";
        this.userCode = userCode;
        this.password = password;
        this.header = header;
        this.timeout = Duration.ofSeconds(Math.max(1, timeoutSeconds));
        this.http = HttpClient.newBuilder().connectTimeout(this.timeout).build();
    }

    @Override
    public void send(String phone, String message) {
        if (!enabled) {
            throw new IllegalStateException("SMS sending is disabled (Sms__Enabled=false).");
        }

        String body = json.writeValueAsString(Map.of("msgheader", header, "encoding", "TR",
            "messages", List.of(Map.of("msg", message, "no", netgsmNumber(phone)))));
        String auth = Base64.getEncoder().encodeToString((userCode + ":" + password).getBytes(StandardCharsets.UTF_8));
        HttpRequest request = HttpRequest.newBuilder(URI.create(baseUrl + "sms/rest/v2/send"))
            .timeout(timeout)
            .header("Authorization", "Basic " + auth)
            .header("Content-Type", "application/json; charset=utf-8")
            .POST(HttpRequest.BodyPublishers.ofString(body, StandardCharsets.UTF_8))
            .build();

        HttpResponse<String> response;
        try {
            response = http.send(request, HttpResponse.BodyHandlers.ofString(StandardCharsets.UTF_8));
        } catch (IOException ex) {
            throw new IllegalStateException("Netgsm request failed: " + ex.getMessage(), ex);
        } catch (InterruptedException ex) {
            Thread.currentThread().interrupt();

            throw new IllegalStateException("Netgsm request was interrupted.", ex);
        }

        if (response.statusCode() < 200 || response.statusCode() >= 300) {
            throw new IllegalStateException("Netgsm returned HTTP " + response.statusCode() + ": " + response.body());
        }

        String code = resultCode(response.body());
        if (!"00".equals(code)) {
            throw new IllegalStateException("Netgsm rejected the SMS (code " + (code == null ? "?" : code) + "): " + response.body());
        }
    }

    /**
     * @param body Netgsm cevabı
     * @return "code" alanı (metin ya da sayı); okunamazsa null
     */
    String resultCode(String body) {
        try {
            Object root = json.readValue(body, Object.class);

            return root instanceof Map<?, ?> map && map.get("code") != null ? map.get("code").toString() : null;
        } catch (JacksonException ex) {
            return null;
        }
    }

    /**
     * Netgsm numara biçimi: Türkiye yurt içi 10 hane, yurt dışı "00" + ülke kodu.
     *
     * @param phone E.164 numara
     * @return Netgsm'e gönderilecek numara
     */
    public static String netgsmNumber(String phone) {
        return phone.startsWith("+90") ? phone.substring(3) : "00" + (phone.startsWith("+") ? phone.substring(1) : phone);
    }
}