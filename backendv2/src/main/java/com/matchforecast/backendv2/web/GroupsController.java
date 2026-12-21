package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.currentUserId;
import static com.matchforecast.backendv2.web.AdminResponses.first;
import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.optional;
import static com.matchforecast.backendv2.web.AdminResponses.problem;
import static com.matchforecast.backendv2.web.AdminResponses.required;
import static com.matchforecast.backendv2.web.AdminResponses.toResponse;

import java.net.URI;
import java.util.List;
import java.util.Objects;

import com.matchforecast.backendv2.admin.GroupAdmin;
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
 * Gruplar; v1'deki /api/groups uçlarıyla aynı yollar, gövdeler ve kurallar (GroupAdmin).
 * Liste kullanıcıya grup atarken de gerekir: users.view VEYA groups.manage yeterli; değişiklikler groups.manage ister.
 */
@RestController
@RequestMapping("/api/v2/groups")
public class GroupsController {

    private final GroupAdmin groups;

    /**
     * @param groups Grup yönetimi
     */
    public GroupsController(GroupAdmin groups) {
        this.groups = groups;
    }

    /**
     * @param name Ad (en fazla 100)
     * @param description Açıklama (en fazla 250)
     */
    public record GroupRequest(String name, String description) {
    }

    /**
     * @param roleIds Rollerin tamamı; boş liste tüm rolleri kaldırır
     */
    public record GroupRolesRequest(List<Integer> roleIds) {
    }

    /**
     * @param userIds Üyelerin tamamı; boş liste tüm üyeleri çıkarır
     */
    public record GroupUsersRequest(List<Integer> userIds) {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Tüm gruplar
     */
    @GetMapping
    public ResponseEntity<?> getAll(@AuthenticationPrincipal Jwt jwt) {
        return canView(jwt) ? ResponseEntity.ok(groups.list()) : forbidden();
    }

    /**
     * @param id Grup id
     * @param jwt Doğrulanmış token
     * @return Grup veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> get(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        if (!canView(jwt)) {
            return forbidden();
        }

        return groups.get(id).<ResponseEntity<?>>map(ResponseEntity::ok).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param request Ad ve açıklama
     * @param jwt Doğrulanmış token
     * @return 201 ve grup; 400 geçersiz, 409 aynı adda grup var
     */
    @PostMapping
    public ResponseEntity<?> create(@RequestBody GroupRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = requestError(request);
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        GroupAdmin.Created created = groups.create(request.name(), request.description());
        if (!created.result().succeeded()) {
            return toResponse(created.result());
        }

        return ResponseEntity.created(URI.create("/api/v2/groups/" + created.id())).body(groups.get(created.id()).orElseThrow());
    }

    /**
     * @param id Grup id
     * @param request Ad ve açıklama
     * @param jwt Doğrulanmış token
     * @return 204, 400, 404 veya 409
     */
    @PutMapping("/{id}")
    public ResponseEntity<?> update(@PathVariable int id, @RequestBody GroupRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = requestError(request);

        return error != null ? problem(HttpStatus.BAD_REQUEST, error) : toResponse(groups.update(id, request.name(), request.description()));
    }

    /**
     * Grubu siler; üyelikler ve rol atamaları da silinir, kullanıcılar silinmez.
     *
     * @param id Grup id
     * @param jwt Doğrulanmış token
     * @return 204, 400 Admin kaybı, 404
     */
    @DeleteMapping("/{id}")
    public ResponseEntity<?> delete(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        return canManage(jwt) ? toResponse(groups.delete(id, currentUserId(jwt))) : forbidden();
    }

    /**
     * @param id Grup id
     * @param request Rollerin tamamı
     * @param jwt Doğrulanmış token
     * @return 204, 400 veya 404
     */
    @PutMapping("/{id}/roles")
    public ResponseEntity<?> setRoles(@PathVariable int id, @RequestBody GroupRolesRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        if (request.roleIds() == null || request.roleIds().stream().anyMatch(Objects::isNull)) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Rol listesi gerekli.", "The role list is required."));
        }

        return toResponse(groups.setRoles(id, request.roleIds(), currentUserId(jwt)));
    }

    /**
     * @param id Grup id
     * @param request Üyelerin tamamı
     * @param jwt Doğrulanmış token
     * @return 204, 400 veya 404
     */
    @PutMapping("/{id}/users")
    public ResponseEntity<?> setUsers(@PathVariable int id, @RequestBody GroupUsersRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        if (request.userIds() == null || request.userIds().stream().anyMatch(Objects::isNull)) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Kullanıcı listesi gerekli.", "The user list is required."));
        }

        return toResponse(groups.setUsers(id, request.userIds(), currentUserId(jwt)));
    }

    /**
     * @param request Grup
     * @return Hata metni; geçerliyse null
     */
    static String requestError(GroupRequest request) {
        return first(required(request.name(), 100, "Ad", "Name"), optional(request.description(), 250, "Açıklama", "Description"));
    }

    private static boolean canView(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, UsersController.USERS_VIEW) || V1JwtClaims.hasPermission(jwt, UsersController.GROUPS_MANAGE);
    }

    private static boolean canManage(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, UsersController.GROUPS_MANAGE);
    }
}