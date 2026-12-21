package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.first;
import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.optional;
import static com.matchforecast.backendv2.web.AdminResponses.problem;
import static com.matchforecast.backendv2.web.AdminResponses.required;
import static com.matchforecast.backendv2.web.AdminResponses.toResponse;

import java.net.URI;
import java.util.List;
import java.util.Objects;

import com.matchforecast.backendv2.admin.RoleAdmin;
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
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Roller; v1'deki /api/roles uçlarıyla aynı yollar, gövdeler ve kurallar (RoleAdmin).
 * Liste kullanıcıya veya gruba rol atarken ve yetkinin hangi rollerde olduğunu gösterirken de gerekir: users.view, roles.manage, groups.manage VEYA permissions.manage yeterli; değişiklikler roles.manage ister.
 */
@RestController
@RequestMapping("/api/v2/roles")
public class RolesController {

    public static final String ROLES_MANAGE = "roles.manage";
    public static final String PERMISSIONS_MANAGE = "permissions.manage";

    private final RoleAdmin roles;

    /**
     * @param roles Rol yönetimi
     */
    public RolesController(RoleAdmin roles) {
        this.roles = roles;
    }

    /**
     * @param name Ad (en fazla 50)
     * @param description Açıklama (en fazla 250)
     */
    public record RoleRequest(String name, String description) {
    }

    /**
     * @param permissionIds Yetkilerin tamamı; boş liste tüm yetkileri kaldırır
     */
    public record RolePermissionsRequest(List<Integer> permissionIds) {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Tüm roller
     */
    @GetMapping
    public ResponseEntity<?> getAll(@AuthenticationPrincipal Jwt jwt) {
        return canView(jwt) ? ResponseEntity.ok(roles.list()) : forbidden();
    }

    /**
     * @param id Rol id
     * @param jwt Doğrulanmış token
     * @return Rol veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> get(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        if (!canView(jwt)) {
            return forbidden();
        }

        return roles.get(id).<ResponseEntity<?>>map(ResponseEntity::ok).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param request Ad ve açıklama
     * @param jwt Doğrulanmış token
     * @return 201 ve rol; 400 geçersiz, 409 aynı adda rol var
     */
    @PostMapping
    public ResponseEntity<?> create(@RequestBody RoleRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = requestError(request);
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        RoleAdmin.Created created = roles.create(request.name(), request.description());
        if (!created.result().succeeded()) {
            return toResponse(created.result());
        }

        return ResponseEntity.created(URI.create("/api/v2/roles/" + created.id())).body(roles.get(created.id()).orElseThrow());
    }

    /**
     * @param id Rol id
     * @param request Ad ve açıklama (sistem rolünün adı değişmez)
     * @param jwt Doğrulanmış token
     * @return 204, 400, 404 veya 409
     */
    @PutMapping("/{id}")
    public ResponseEntity<?> update(@PathVariable int id, @RequestBody RoleRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = requestError(request);

        return error != null ? problem(HttpStatus.BAD_REQUEST, error) : toResponse(roles.update(id, request.name(), request.description()));
    }

    /**
     * Kullanıcıya veya gruba atanmış rol yalnızca force=true ile silinir.
     *
     * @param id Rol id
     * @param force Atanmış olsa da sil
     * @param jwt Doğrulanmış token
     * @return 204, 400 sistem rolü, 404, 409 atanmış
     */
    @DeleteMapping("/{id}")
    public ResponseEntity<?> delete(@PathVariable int id, @RequestParam(defaultValue = "false") boolean force, @AuthenticationPrincipal Jwt jwt) {
        return canManage(jwt) ? toResponse(roles.delete(id, force)) : forbidden();
    }

    /**
     * Rolün yetkilerini verilen listeyle değiştirir; Admin rolü için kullanılamaz.
     *
     * @param id Rol id
     * @param request Yetkilerin tamamı
     * @param jwt Doğrulanmış token
     * @return 204, 400 veya 404
     */
    @PutMapping("/{id}/permissions")
    public ResponseEntity<?> setPermissions(@PathVariable int id, @RequestBody RolePermissionsRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        if (request.permissionIds() == null || request.permissionIds().stream().anyMatch(Objects::isNull)) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Yetki listesi gerekli.", "The permission list is required."));
        }

        return toResponse(roles.setPermissions(id, request.permissionIds()));
    }

    /**
     * @param request Rol
     * @return Hata metni; geçerliyse null
     */
    static String requestError(RoleRequest request) {
        return first(required(request.name(), 50, "Ad", "Name"), optional(request.description(), 250, "Açıklama", "Description"));
    }

    private static boolean canView(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, UsersController.USERS_VIEW) || V1JwtClaims.hasPermission(jwt, ROLES_MANAGE)
            || V1JwtClaims.hasPermission(jwt, UsersController.GROUPS_MANAGE) || V1JwtClaims.hasPermission(jwt, PERMISSIONS_MANAGE);
    }

    private static boolean canManage(Jwt jwt) {
        return canView(jwt) && V1JwtClaims.hasPermission(jwt, ROLES_MANAGE);
    }
}