package com.matchforecast.backendv2.web;

import static org.assertj.core.api.Assertions.assertThat;
import static org.mockito.ArgumentMatchers.anyInt;
import static org.mockito.ArgumentMatchers.anyList;
import static org.mockito.ArgumentMatchers.eq;
import static org.mockito.Mockito.mock;
import static org.mockito.Mockito.never;
import static org.mockito.Mockito.verify;
import static org.mockito.Mockito.when;

import java.util.List;

import com.matchforecast.backendv2.admin.AdminResult;
import com.matchforecast.backendv2.admin.UserAdmin;
import com.matchforecast.backendv2.models.request.admin.UpdateUserRequest;
import com.matchforecast.backendv2.models.request.admin.UserRolesRequest;
import org.junit.jupiter.api.Test;
import org.springframework.http.HttpStatus;
import org.springframework.security.oauth2.jwt.Jwt;

/**
 * Kullanıcı yönetimi uçlarının yetki ve doğrulama kuralları (v1'deki UsersController).
 */
class UsersControllerTest {

    private final UserAdmin users = mock(UserAdmin.class);
    private final UsersController controller = new UsersController(users);

    private static Jwt jwt(String subject, List<String> permissions) {
        return Jwt.withTokenValue("t").header("alg", "HS256").subject(subject).claim("role", List.of("User")).claim("perm", permissions).build();
    }

    @Test
    void listNeedsUsersViewOrGroupsManage() {
        assertThat(controller.getAll(jwt("1", List.of())).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(controller.getAll(jwt("1", List.of("groups.manage"))).getStatusCode()).isEqualTo(HttpStatus.OK);
        assertThat(controller.getAll(jwt("1", List.of("users.view"))).getStatusCode()).isEqualTo(HttpStatus.OK);
    }

    @Test
    void changesNeedUsersManageToo() {
        assertThat(controller.delete(5, jwt("1", List.of("users.view"))).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        assertThat(controller.delete(5, jwt("1", List.of("groups.manage"))).getStatusCode()).isEqualTo(HttpStatus.FORBIDDEN);
        verify(users, never()).delete(anyInt(), eq(1));

        when(users.delete(5, 1)).thenReturn(AdminResult.ok());
        assertThat(controller.delete(5, jwt("1", List.of("users.view", "users.manage"))).getStatusCode()).isEqualTo(HttpStatus.NO_CONTENT);
    }

    @Test
    void serviceRefusalBecomesProblem() {
        Jwt admin = jwt("1", List.of("users.view", "users.manage"));
        when(users.setRoles(eq(1), anyList(), eq(1))).thenReturn(AdminResult.badRequest("Kendi Admin yetkinizi kaldıramazsınız."));
        when(users.unlock(9)).thenReturn(AdminResult.notFound());

        assertThat(controller.setRoles(1, new UserRolesRequest(List.of(2)), admin).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
        assertThat(controller.unlock(9, admin).getStatusCode()).isEqualTo(HttpStatus.NOT_FOUND);
        assertThat(controller.setRoles(1, new UserRolesRequest(null), admin).getStatusCode()).isEqualTo(HttpStatus.BAD_REQUEST);
    }

    @Test
    void updateValidatesEmailAndDisplayName() {
        assertThat(UsersController.updateError(new UpdateUserRequest("azat@example.com", "Azat", true))).isNull();
        assertThat(UsersController.updateError(new UpdateUserRequest("azat", "Azat", true))).startsWith("Geçerli bir e-posta");
        assertThat(UsersController.updateError(new UpdateUserRequest(null, null, true))).startsWith("Geçerli bir e-posta");
        assertThat(UsersController.updateError(new UpdateUserRequest("azat@example.com", "x".repeat(101), true))).startsWith("Görünen ad");
    }
}