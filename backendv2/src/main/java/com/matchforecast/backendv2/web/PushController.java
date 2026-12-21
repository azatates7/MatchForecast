package com.matchforecast.backendv2.web;

import java.util.List;

import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.push.PushNotifier;
import com.matchforecast.backendv2.push.PushSender;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Web Push aboneliği; v1'deki /api/push ile aynı uçlar ve gövdeler. Misafire kapalı (403).
 * - GET public-key: tarayıcının abone olurken kullandığı VAPID açık anahtarı; push kapalıysa 204 (arayüz düğmeyi gizler).
 * - PUT subscription: tarayıcının aboneliğini kaydeder (endpoint'e göre upsert).
 * - DELETE subscription?endpoint=: bu tarayıcının aboneliğini siler (yalnızca kendi aboneliği).
 * - POST test: kullanıcının tüm cihazlarına deneme bildirimi; gönderilen sayısını döner.
 */
@RestController
@RequestMapping("/api/v2/push")
public class PushController {

    private final PushSender sender;
    private final PushNotifier notifier;

    /**
     * @param sender Web Push gönderici (açık anahtar, açık / kapalı)
     * @param notifier Abonelikler ve bildirim
     */
    public PushController(PushSender sender, PushNotifier notifier) {
        this.sender = sender;
        this.notifier = notifier;
    }

    /**
     * @param jwt Doğrulanmış token
     * @return publicKey; push kapalıysa 204
     */
    @GetMapping("/public-key")
    public ResponseEntity<?> publicKey(@AuthenticationPrincipal Jwt jwt) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        }

        return sender.isEnabled() ? ResponseEntity.ok(new PublicKeyResponse(sender.publicKey())) : ResponseEntity.noContent().build();
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Tarayıcının aboneliği
     * @return 204; push kapalıysa ya da abonelik geçersizse 400
     */
    @PutMapping("/subscription")
    public ResponseEntity<?> save(@AuthenticationPrincipal Jwt jwt, @RequestBody SubscriptionRequest request) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        } else if (!sender.isEnabled()) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Bildirimler kapalı.", "Notifications are disabled."));
        } else if (!PushNotifier.isValid(request.endpoint(), request.p256dh(), request.auth())) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Geçersiz abonelik.", "Invalid subscription."));
        }

        notifier.save(userId(jwt), request.endpoint(), request.p256dh(), request.auth(), request.language());

        return ResponseEntity.noContent().build();
    }

    /**
     * @param jwt Doğrulanmış token
     * @param endpoint Push adresi
     * @return 204
     */
    @DeleteMapping("/subscription")
    public ResponseEntity<?> delete(@AuthenticationPrincipal Jwt jwt, @RequestParam(required = false) String endpoint) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        }

        notifier.delete(userId(jwt), endpoint);

        return ResponseEntity.noContent().build();
    }

    /**
     * @param jwt Doğrulanmış token
     * @return sent: gönderilen bildirim sayısı
     */
    @PostMapping("/test")
    public ResponseEntity<?> test(@AuthenticationPrincipal Jwt jwt) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        }

        int sent = notifier.notify(List.of(userId(jwt)), language -> "en".equals(language)
            ? new PushSender.PushMessage("MatchForecast", "Notifications are on. You'll be notified about your favourite matches.", "/", "test")
            : new PushSender.PushMessage("MatchForecast", "Bildirimler açık. Favori maçlarınız için bildirim alacaksınız.", "/", "test"));

        return ResponseEntity.ok(new TestResponse(sent));
    }

    private static int userId(Jwt jwt) {
        return Integer.parseInt(jwt.getSubject());
    }

    private static ResponseEntity<?> guest() {
        return problem(HttpStatus.FORBIDDEN, Lang.t("Misafir hesabında bildirimler kullanılamaz.", "Notifications are not available for the guest account."));
    }

    private static ResponseEntity<?> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }

    /**
     * @param publicKey VAPID açık anahtarı
     */
    public record PublicKeyResponse(String publicKey) {
    }

    /**
     * V1'deki SubscriptionRequest.
     *
     * @param endpoint Push adresi
     * @param p256dh Tarayıcının açık anahtarı
     * @param auth Tarayıcının auth değeri
     * @param language Tarayıcı dili
     */
    public record SubscriptionRequest(String endpoint, String p256dh, String auth, String language) {
    }

    /**
     * @param sent Gönderilen bildirim sayısı
     */
    public record TestResponse(int sent) {
    }
}