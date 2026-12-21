package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.first;
import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.optional;
import static com.matchforecast.backendv2.web.AdminResponses.problem;
import static com.matchforecast.backendv2.web.AdminResponses.required;
import static com.matchforecast.backendv2.web.AdminResponses.toResponse;

import java.net.URI;
import java.util.regex.Pattern;

import com.matchforecast.backendv2.admin.PermissionAdmin;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.DeleteMapping;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RestController;

/**
 * Yetki tanımları; v1'deki /api/permissions uçlarıyla aynı yollar, gövdeler ve kurallar (PermissionAdmin).
 * Liste rol düzenlerken de gerekir: permissions.manage VEYA roles.manage yeterli; değişiklikler permissions.manage ister.
 */
@RestController
@RequestMapping("/api/v2/permissions")
public class PermissionsController {

    // "alan.işlem" (en az iki parça); parçalar harf, rakam ve '-' (ör. "app-settings.manage"); v1'deki PermissionKeyPattern.
    static final Pattern KEY = Pattern.compile("^[a-zA-Z0-9-]+(\\.[a-zA-Z0-9-]+)+$");

    private final PermissionAdmin permissions;

    /**
     * @param permissions Yetki yönetimi
     */
    public PermissionsController(PermissionAdmin permissions) {
        this.permissions = permissions;
    }

    /**
     * Yeni yetki; v1'deki CreatePermissionRequest. Güncellemede (UpdatePermissionRequest) key null ise anahtar değişmez.
     *
     * @param key Anahtar ("alan.işlem", en fazla 100)
     * @param name Ad (en fazla 100)
     * @param nameEn İngilizce ad (en fazla 100)
     * @param description Açıklama (en fazla 500)
     */
    public record PermissionRequest(String key, String name, String nameEn, String description) {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Tüm yetkiler
     */
    @GetMapping
    public ResponseEntity<?> getAll(@AuthenticationPrincipal Jwt jwt) {
        return canView(jwt) ? ResponseEntity.ok(permissions.list()) : forbidden();
    }

    /**
     * @param id Yetki id
     * @param jwt Doğrulanmış token
     * @return Yetki veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> get(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        if (!canView(jwt)) {
            return forbidden();
        }

        return permissions.get(id).<ResponseEntity<?>>map(ResponseEntity::ok).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param request Anahtar, ad, İngilizce ad ve açıklama
     * @param jwt Doğrulanmış token
     * @return 201 ve yetki; 400 geçersiz, 409 anahtar tanımlı
     */
    @PostMapping
    public ResponseEntity<?> create(@RequestBody PermissionRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = first(request.key() == null || request.key().isBlank() ? keyError() : null, requestError(request));
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        PermissionAdmin.Created created = permissions.create(request.key(), request.name(), request.nameEn(), request.description());
        if (!created.result().succeeded()) {
            return toResponse(created.result());
        }

        return ResponseEntity.created(URI.create("/api/v2/permissions/" + created.id())).body(permissions.get(created.id()).orElseThrow());
    }

    /**
     * @param id Yetki id
     * @param request Anahtar (null: değişmez; sistem yetkisinde değiştirilemez), ad, İngilizce ad ve açıklama
     * @param jwt Doğrulanmış token
     * @return 204, 400, 404 veya 409
     */
    @PutMapping("/{id}")
    public ResponseEntity<?> update(@PathVariable int id, @RequestBody PermissionRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = requestError(request);
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        return toResponse(permissions.update(id, request.key(), request.name(), request.nameEn(), request.description()));
    }

    /**
     * @param id Yetki id
     * @param jwt Doğrulanmış token
     * @return 204, 400 sistem yetkisi, 404
     */
    @DeleteMapping("/{id}")
    public ResponseEntity<?> delete(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        return canManage(jwt) ? toResponse(permissions.delete(id)) : forbidden();
    }

    /**
     * Anahtar verilmişse biçimi (en fazla 100, "alan.işlem"); ad ve İngilizce ad zorunlu, açıklama isteğe bağlı.
     *
     * @param request Yetki
     * @return Hata metni; geçerliyse null
     */
    static String requestError(PermissionRequest request) {
        String keyError = request.key() != null && (request.key().length() > 100 || !KEY.matcher(request.key()).matches()) ? keyError() : null;

        return first(keyError, required(request.name(), 100, "Ad", "Name"), required(request.nameEn(), 100, "İngilizce ad", "English name"),
            optional(request.description(), 500, "Açıklama", "Description"));
    }

    private static String keyError() {
        return Lang.t("Yetki anahtarı 'alan.işlem' biçiminde olmalı (ör. reports.view); yalnızca harf, rakam ve '-' içeren, noktayla ayrılmış en az iki parça.",
            "Permission key must look like 'area.action' (e.g. reports.view): at least two dot-separated parts of letters, digits and '-'.");
    }

    private static boolean canView(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, RolesController.PERMISSIONS_MANAGE) || V1JwtClaims.hasPermission(jwt, RolesController.ROLES_MANAGE);
    }

    private static boolean canManage(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, RolesController.PERMISSIONS_MANAGE);
    }
}