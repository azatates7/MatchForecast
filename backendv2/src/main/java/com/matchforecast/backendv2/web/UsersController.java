package com.matchforecast.backendv2.web;

import java.net.URI;
import java.util.List;
import java.util.Objects;

import com.matchforecast.backendv2.admin.AdminResult;
import com.matchforecast.backendv2.admin.UserAdmin;
import com.matchforecast.backendv2.admin.UserAdmin.Created;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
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
 * Kullanıcı yönetimi; v1'deki /api/users uçlarıyla aynı yollar, gövdeler ve kurallar (UserAdmin).
 * Görüntülemek users.view ister; liste groups.manage ile de okunabilir (gruba üye seçmek için). Değiştirmek ayrıca users.manage ister (Admin her ikisine de sahiptir, 2FA'lı token'la).
 */
@RestController
@RequestMapping("/api/v2/users")
public class UsersController {

    public static final String USERS_VIEW = "users.view";
    public static final String USERS_MANAGE = "users.manage";
    public static final String GROUPS_MANAGE = "groups.manage";

    private final UserAdmin users;

    /**
     * @param users Kullanıcı yönetimi
     */
    public UsersController(UserAdmin users) {
        this.users = users;
    }

    /**
     * Yeni kullanıcı; v1'deki CreateUserRequest.
     *
     * @param userName Kullanıcı adı (3-50; harf, rakam, nokta, alt çizgi, tire)
     * @param email E-posta
     * @param displayName Görünen ad (en fazla 100)
     * @param password Şifre (8-128)
     */
    public record CreateUserRequest(String userName, String email, String displayName, String password) {
    }

    /**
     * @param email E-posta
     * @param displayName Görünen ad
     * @param isActive Aktif mi
     */
    public record UpdateUserRequest(String email, String displayName, boolean isActive) {
    }

    /**
     * @param password Yeni şifre (8-128)
     */
    public record SetPasswordRequest(String password) {
    }

    /**
     * @param roleIds Rollerin tamamı (listede olmayanlar kaldırılır)
     */
    public record UserRolesRequest(List<Integer> roleIds) {
    }

    /**
     * @param groupIds Grupların tamamı (listede olmayanlardan çıkarılır)
     */
    public record UserGroupsRequest(List<Integer> groupIds) {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Tüm kullanıcılar (etkin yetkileriyle)
     */
    @GetMapping
    public ResponseEntity<?> getAll(@AuthenticationPrincipal Jwt jwt) {
        return canView(jwt) ? ResponseEntity.ok(users.list()) : forbidden();
    }

    /**
     * @param id Kullanıcı id
     * @param jwt Doğrulanmış token
     * @return Kullanıcı veya 404
     */
    @GetMapping("/{id}")
    public ResponseEntity<?> get(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        if (!canView(jwt)) {
            return forbidden();
        }

        return users.get(id).<ResponseEntity<?>>map(ResponseEntity::ok).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param request Kullanıcı bilgileri
     * @param jwt Doğrulanmış token
     * @return 201 ve kullanıcı (rolü / yetkisi yok); 400 geçersiz, 409 kullanıcı adı / e-posta kullanılıyor
     */
    @PostMapping
    public ResponseEntity<?> create(@RequestBody CreateUserRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = AuthController.registerError(new AuthController.RegisterRequest(request.userName(), request.email(), request.password(),
            request.displayName()));
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        Created created = users.create(request.userName(), request.email(), request.displayName(), request.password());
        if (!created.result().succeeded()) {
            return toResponse(created.result());
        }

        return ResponseEntity.created(URI.create("/api/v2/users/" + created.id())).body(users.get(created.id()).orElseThrow());
    }

    /**
     * @param id Kullanıcı id
     * @param request E-posta, görünen ad, aktiflik
     * @param jwt Doğrulanmış token
     * @return 204; 400 kendini / son Admin'i pasife alma, 404, 409 e-posta kullanılıyor
     */
    @PutMapping("/{id}")
    public ResponseEntity<?> update(@PathVariable int id, @RequestBody UpdateUserRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = updateError(request);
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        return toResponse(users.update(id, request.email(), request.displayName(), request.isActive(), currentUserId(jwt)));
    }

    /**
     * Şifreyi belirler / sıfırlar ve tüm açık oturumları kapatır.
     *
     * @param id Kullanıcı id
     * @param request Yeni şifre
     * @param jwt Doğrulanmış token
     * @return 204, 400 veya 404
     */
    @PutMapping("/{id}/password")
    public ResponseEntity<?> setPassword(@PathVariable int id, @RequestBody SetPasswordRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        String error = AuthController.passwordError(request.password());
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        return toResponse(users.setPassword(id, request.password()));
    }

    /**
     * İki adımlı doğrulamayı kapatır; açık oturumlar da kapatılır.
     *
     * @param id Kullanıcı id
     * @param jwt Doğrulanmış token
     * @return 204 veya 404
     */
    @DeleteMapping("/{id}/2fa")
    public ResponseEntity<?> resetTwoFactor(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        return canManage(jwt) ? toResponse(users.resetTwoFactor(id)) : forbidden();
    }

    /**
     * Hatalı giriş kilidini süre dolmadan açar.
     *
     * @param id Kullanıcı id
     * @param jwt Doğrulanmış token
     * @return 204 veya 404
     */
    @DeleteMapping("/{id}/lockout")
    public ResponseEntity<?> unlock(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        return canManage(jwt) ? toResponse(users.unlock(id)) : forbidden();
    }

    /**
     * @param id Kullanıcı id
     * @param jwt Doğrulanmış token
     * @return 204; 400 kendini / son Admin'i silme, 404
     */
    @DeleteMapping("/{id}")
    public ResponseEntity<?> delete(@PathVariable int id, @AuthenticationPrincipal Jwt jwt) {
        return canManage(jwt) ? toResponse(users.delete(id, currentUserId(jwt))) : forbidden();
    }

    /**
     * @param id Kullanıcı id
     * @param request Rollerin tamamı
     * @param jwt Doğrulanmış token
     * @return 204; 400 bilinmeyen rol ya da Admin kaybı, 404
     */
    @PutMapping("/{id}/roles")
    public ResponseEntity<?> setRoles(@PathVariable int id, @RequestBody UserRolesRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        if (request.roleIds() == null || request.roleIds().stream().anyMatch(Objects::isNull)) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Rol listesi gerekli.", "The role list is required."));
        }

        return toResponse(users.setRoles(id, request.roleIds(), currentUserId(jwt)));
    }

    /**
     * @param id Kullanıcı id
     * @param request Grupların tamamı
     * @param jwt Doğrulanmış token
     * @return 204; 400 bilinmeyen grup ya da Admin kaybı, 404
     */
    @PutMapping("/{id}/groups")
    public ResponseEntity<?> setGroups(@PathVariable int id, @RequestBody UserGroupsRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!canManage(jwt)) {
            return forbidden();
        }

        if (request.groupIds() == null || request.groupIds().stream().anyMatch(Objects::isNull)) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Grup listesi gerekli.", "The group list is required."));
        }

        return toResponse(users.setGroups(id, request.groupIds(), currentUserId(jwt)));
    }

    /**
     * @param request Güncelleme
     * @return Hata metni; geçerliyse null
     */
    static String updateError(UpdateUserRequest request) {
        if (request.email() == null || request.email().isBlank() || request.email().length() > 256
            || !AuthController.EMAIL.matcher(request.email().strip()).matches()) {
            return Lang.t("Geçerli bir e-posta adresi girin.", "Enter a valid e-mail address.");
        }

        if (request.displayName() != null && request.displayName().length() > 100) {
            return Lang.t("Görünen ad en fazla 100 karakter olabilir.", "The display name can be at most 100 characters.");
        }

        return null;
    }

    /**
     * Sınıf düzeyindeki kural (v1'deki RequirePermission(UsersView, GroupsManage)): ikisinden biri yeter.
     */
    private static boolean canView(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, USERS_VIEW) || V1JwtClaims.hasPermission(jwt, GROUPS_MANAGE);
    }

    /**
     * Değiştiren uçlar sınıf kuralına ek olarak users.manage ister.
     */
    private static boolean canManage(Jwt jwt) {
        return canView(jwt) && V1JwtClaims.hasPermission(jwt, USERS_MANAGE);
    }

    private static Integer currentUserId(Jwt jwt) {
        try {
            return Integer.valueOf(jwt.getSubject());
        } catch (NumberFormatException ex) {
            return null;
        }
    }

    private static ResponseEntity<?> toResponse(AdminResult result) {
        if (result.succeeded()) {
            return ResponseEntity.noContent().build();
        }

        return result.error() == null ? ResponseEntity.status(result.status()).build() : problem(result.status(), result.error());
    }

    private static ResponseEntity<?> forbidden() {
        return problem(HttpStatus.FORBIDDEN, Lang.t("Bu işlem için yetkiniz yok.", "You do not have permission for this action."));
    }

    private static ResponseEntity<ProblemDetail> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }
}