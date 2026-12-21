package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.problem;

import java.util.function.Supplier;

import com.matchforecast.backendv2.messaging.DlqAdmin;
import com.matchforecast.backendv2.messaging.DlqAdmin.DlqException;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.amqp.AmqpException;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Mesaj kuyruğu DLQ yönetimi (kafka.manage yetkisi; Admin örtük olarak sahip); v1'deki /api/admin/kafka/dlq uçlarıyla aynı yollar ve gövdeler (DlqAdmin).
 * Yoldaki "kafka" v1'den kalma addır; kuyruk RabbitMQ'dur. Partition her zaman 0, offset DLQ kaydının kimliğidir.
 * - GET: DLQ'daki kayıtlar ve hata nedenleri (okuma hiçbir kaydı silmez).
 * - POST {partition}/{offset}/replay: tek kaydı ana kuyruğa geri gönderir.
 * - POST replay-all: tüm kayıtları geri gönderir.
 * - DELETE {partition}/{offset}: tek kaydı kalıcı olarak siler.
 * - DELETE: DLQ'yu boşaltır.
 * - POST test: bilerek bozuk test mesajı gönderir; tüketici birkaç saniye içinde DLQ'ya taşır.
 * RabbitMQ kapalıysa GET enabled=false döner, diğer uçlar 409. RabbitMQ'ya ulaşılamazsa 503.
 */
@RestController
@RequestMapping("/api/v2/admin/kafka/dlq")
public class DlqController {

    public static final String KAFKA_MANAGE = "kafka.manage";

    private final DlqAdmin dlq;

    /**
     * @param dlq DLQ yönetimi
     */
    public DlqController(DlqAdmin dlq) {
        this.dlq = dlq;
    }

    /**
     * @param deleted Silinen mesaj sayısı
     */
    public record PurgeResponse(int deleted) {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return DLQ özeti
     */
    @GetMapping
    public ResponseEntity<?> get(@AuthenticationPrincipal Jwt jwt) {
        return run(jwt, dlq::report);
    }

    /**
     * @param partition Her zaman 0 (yok sayılır)
     * @param offset DLQ kimliği
     * @param jwt Doğrulanmış token
     * @return Sonuç
     */
    @PostMapping("/{partition}/{offset}/replay")
    public ResponseEntity<?> replay(@PathVariable int partition, @PathVariable long offset, @AuthenticationPrincipal Jwt jwt) {
        return run(jwt, () -> dlq.replay(offset));
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Sonuç
     */
    @PostMapping("/replay-all")
    public ResponseEntity<?> replayAll(@AuthenticationPrincipal Jwt jwt) {
        return run(jwt, dlq::replayAll);
    }

    /**
     * @param partition Her zaman 0 (yok sayılır)
     * @param offset DLQ kimliği
     * @param jwt Doğrulanmış token
     * @return 204
     */
    @DeleteMapping("/{partition}/{offset}")
    public ResponseEntity<?> dismiss(@PathVariable int partition, @PathVariable long offset, @AuthenticationPrincipal Jwt jwt) {
        ResponseEntity<?> response = run(jwt, () -> {
            dlq.dismiss(offset);

            return Boolean.TRUE;
        });

        return response.getStatusCode().is2xxSuccessful() ? ResponseEntity.noContent().build() : response;
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Test mesajının yazıldığı kuyruk
     */
    @PostMapping("/test")
    public ResponseEntity<?> sendTest(@AuthenticationPrincipal Jwt jwt) {
        return run(jwt, dlq::sendTest);
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Silinen mesaj sayısı
     */
    @DeleteMapping
    public ResponseEntity<?> purge(@AuthenticationPrincipal Jwt jwt) {
        return run(jwt, () -> new PurgeResponse(dlq.purge()));
    }

    /**
     * Yetki kontrolü ve hataların cevaba çevrilmesi.
     *
     * @param jwt Doğrulanmış token
     * @param action İşlem
     * @return 200 ve sonuç; 403, 404, 409 veya 503
     */
    ResponseEntity<?> run(Jwt jwt, Supplier<Object> action) {
        if (!V1JwtClaims.hasPermission(jwt, KAFKA_MANAGE)) {
            return forbidden();
        }

        try {
            return ResponseEntity.ok(action.get());
        } catch (DlqException ex) {
            return problem(ex.status(), ex.getMessage());
        } catch (AmqpException ex) {
            return problem(HttpStatus.SERVICE_UNAVAILABLE, Lang.t("RabbitMQ'ya bağlanılamadı.", "Could not connect to RabbitMQ."));
        }
    }
}