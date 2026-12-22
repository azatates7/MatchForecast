package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyBoolean;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.util.List;

import com.matchforecast.backendv2.admin.AdminResult;
import com.matchforecast.backendv2.admin.GroupAdmin;
import com.matchforecast.backendv2.admin.PermissionAdmin;
import com.matchforecast.backendv2.admin.RoleAdmin;
import com.matchforecast.backendv2.models.request.admin.GroupRequest;
import com.matchforecast.backendv2.models.request.admin.GroupUsersRequest;
import com.matchforecast.backendv2.models.request.admin.PermissionRequest;
import com.matchforecast.backendv2.models.request.admin.RoleRequest;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Rol, grup ve yetki uçlarının yetki ve doğrulama kuralları (v1'deki RolesController, GroupsController, PermissionsController).
 */
class AccessControllersTest {

    private final RoleAdmin roleAdmin = mock(RoleAdmin.class);
    private final GroupAdmin groupAdmin = mock(GroupAdmin.class);
    private final PermissionAdmin permissionAdmin = mock(PermissionAdmin.class);
    private final RolesController roles = new RolesController(roleAdmin);
    private final GroupsController groups = new GroupsController(groupAdmin);
    private final PermissionsController permissions = new PermissionsController(permissionAdmin);

    private static Jwt jwt(String... permissions) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("role", List.of("User")).claim("perm", List.of(permissions)).build();
    }

    private static Jwt admin(boolean twoFactor) {
        Jwt.Builder builder = Jwt.withTokenValue("t").header("alg", "HS256").subject("1").claim("role", List.of("Admin"));

        return (twoFactor ? builder.claim("mfa", "1") : builder).build();
    }

    @Test
    void roleListIsReadableWithAnyOfFourPermissions() {
        assertThat(roles.getAll(jwt()).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        for (String permission : List.of("users.view", "roles.manage", "groups.manage", "permissions.manage")) {
            assertThat(roles.getAll(jwt(permission)).getStatusCode()).isEqualTo(HttpStatus.OK);
        }
    }

    @Test
    void roleChangesNeedRolesManage() {
        when(roleAdmin.delete(5, true)).thenReturn(AdminResult.ok());

        assertThat(roles.delete(5, true, jwt("groups.manage")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        verify(roleAdmin, never()).delete(anyInt(), anyBoolean());
        assertThat(roles.delete(5, true, jwt("roles.manage")).getStatusCode()).isEqualTo(HttpStatus.NO_CONTENT);
    }

    @Test
    void adminNeedsTwoFactorToken() {
        assertThat(groups.getAll(admin(false)).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(groups.getAll(admin(true)).getStatusCode()).isEqualTo(HttpStatus.OK);
    }

    @Test
    void groupsAndPermissionsFollowTheirOwnRules() {
        assertThat(groups.getAll(jwt("users.view")).getStatusCode()).isEqualTo(HttpStatus.OK);
        assertThat(groups.delete(3, jwt("users.view")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(permissions.getAll(jwt("roles.manage")).getStatusCode()).isEqualTo(HttpStatus.OK);
        assertThat(permissions.getAll(jwt("users.view")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(permissions.delete(3, jwt("roles.manage")).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
    }

    @Test
    void refusalAndMissingListBecomeBadRequest() {
        when(groupAdmin.delete(3, 1)).thenReturn(AdminResult.badRequest("Sistemde en az bir aktif Admin kalmalı."));

        assertThat(groups.delete(3, jwt("groups.manage")).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(groups.setUsers(3, new GroupUsersRequest(null), jwt("groups.manage")).getStatusCode())
            .isEqualTo(HttpStatus.BAD_REQUEST);
    }

    @Test
    void fieldsAreValidated() {
        assertThat(RolesController.requestError(new RoleRequest("Editor", null))).isNull();
        assertThat(RolesController.requestError(new RoleRequest("  ", null))).startsWith("Ad gerekli");
        assertThat(RolesController.requestError(new RoleRequest("x".repeat(51), null))).startsWith("Ad en fazla 50");
        assertThat(GroupsController.requestError(new GroupRequest("x".repeat(100), "y".repeat(251)))).startsWith("Açıklama en fazla 250");

        assertThat(PermissionsController.requestError(new PermissionRequest("app-settings.manage", "Ayarlar", "Settings", null))).isNull();
        assertThat(PermissionsController.requestError(new PermissionRequest(null, "Ayarlar", "Settings", null))).isNull();
        assertThat(PermissionsController.requestError(new PermissionRequest("reports", "Rapor", "Reports", null))).startsWith("Yetki anahtarı");
        assertThat(PermissionsController.requestError(new PermissionRequest("reports.view", "Rapor", null, null))).startsWith("İngilizce ad gerekli");
        assertThat(permissions.create(new PermissionRequest(null, "Rapor", "Reports", null), jwt("permissions.manage")).getStatusCode())
            .isEqualTo(HttpStatus.BAD_REQUEST);
    }
}