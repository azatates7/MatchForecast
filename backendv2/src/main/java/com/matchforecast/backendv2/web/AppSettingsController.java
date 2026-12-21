package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.first;
import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.optional;
import static com.matchforecast.backendv2.web.AdminResponses.problem;
import static com.matchforecast.backendv2.web.AdminResponses.toResponse;

import java.util.Optional;
import java.util.UUID;

import com.matchforecast.backendv2.admin.AppSettingsAdmin;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Veritabanındaki uygulama ayarları (app-settings.manage; Admin örtük olarak sahip, 2FA'lı token'la); v1'deki /api/app-settings uçlarıyla aynı yollar ve gövdeler (AppSettingsAdmin).
 * Değişiklikler uygulama yeniden başlatılınca geçerli olur (v1 ve v2 ayarları açılışta bir kez okur).
 */
@RestController
@RequestMapping("/api/v2/app-settings")
public class AppSettingsController {

    public static final String APP_SETTINGS_MANAGE = "app-settings.manage";

    private final AppSettingsAdmin settings;

    /**
     * @param settings Ayar yönetimi
     */
    public AppSettingsController(AppSettingsAdmin settings) {
        this.settings = settings;
    }

    /**
     * @param value Yeni değer (en fazla 4000); null ise mevcut değer korunur
     * @param isEncrypted Şifreli saklansın mı
     * @param description Açıklama (en fazla 500)
     */
    public record UpdateAppSettingRequest(String value, boolean isEncrypted, String description) {
    }

    /**
     * @param environment Ortam; yoksa uygulamanın çalıştığı ortam
     * @param targetProject Hedef proje; yoksa hepsi
     * @param jwt Doğrulanmış token
     * @return Ayarlar (şifreli değerler maskeli)
     */
    @GetMapping
    public ResponseEntity<?> getAll(@RequestParam(required = false) String environment, @RequestParam(required = false) String targetProject,
                                    @AuthenticationPrincipal Jwt jwt) {
        return allowed(jwt) ? ResponseEntity.ok(settings.list(environment, targetProject)) : forbidden();
    }

    /**
     * @param id Ayar id
     * @param reveal Şifreli değer çözülmüş haliyle dönsün mü
     * @param jwt Doğrulanmış token
     * @return Ayar veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> get(@PathVariable String id, @RequestParam(defaultValue = "false") boolean reveal, @AuthenticationPrincipal Jwt jwt) {
        if (!allowed(jwt)) {
            return forbidden();
        }

        return parse(id).flatMap(uuid -> settings.get(uuid, reveal)).<ResponseEntity<?>>map(ResponseEntity::ok)
            .orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * Değeri, açıklamayı veya şifreleme durumunu günceller; yeniden başlatma sonrası geçerli olur.
     *
     * @param id Ayar id
     * @param request Değer, şifreleme, açıklama
     * @param jwt Doğrulanmış token
     * @return 204, 400 veya 404
     */
    @PutMapping("/{id}")
    public ResponseEntity<?> update(@PathVariable String id, @RequestBody UpdateAppSettingRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!allowed(jwt)) {
            return forbidden();
        }

        String error = first(optional(request.value(), 4000, "Değer", "Value"), optional(request.description(), 500, "Açıklama", "Description"));
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        Optional<UUID> uuid = parse(id);
        if (uuid.isEmpty()) {
            return ResponseEntity.notFound().build();
        }

        return toResponse(settings.update(uuid.get(), request.value(), request.isEncrypted(), request.description(),
            jwt.getClaimAsString(V1JwtClaims.NAME)));
    }

    /**
     * Ayarı siler ("varsayılan değere dön": v1'in appsettings / env'inde tanımlıysa sonraki açılışta yeniden eklenir).
     *
     * @param id Ayar id
     * @param jwt Doğrulanmış token
     * @return 204 veya 404
     */
    @DeleteMapping("/{id}")
    public ResponseEntity<?> delete(@PathVariable String id, @AuthenticationPrincipal Jwt jwt) {
        if (!allowed(jwt)) {
            return forbidden();
        }

        return parse(id).map(uuid -> toResponse(settings.delete(uuid))).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param id Yoldaki id
     * @return Geçerli GUID ise değeri; değilse boş (v1'deki {id:guid} kısıtı gibi 404)
     */
    static Optional<UUID> parse(String id) {
        try {
            return Optional.of(UUID.fromString(id));
        } catch (IllegalArgumentException ex) {
            return Optional.empty();
        }
    }

    private static boolean allowed(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, APP_SETTINGS_MANAGE);
    }
}