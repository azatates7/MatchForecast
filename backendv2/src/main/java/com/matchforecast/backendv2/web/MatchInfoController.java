package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.optional;
import static com.matchforecast.backendv2.web.AdminResponses.problem;
import static com.matchforecast.backendv2.web.AdminResponses.toResponse;

import java.util.Optional;

import com.matchforecast.backendv2.admin.MatchInfoAdmin;
import com.matchforecast.backendv2.admin.MatchInfoAdmin.MatchInfoView;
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
import org.springframework.web.bind.annotation.RestController;

/**
 * Maç bilgilerini elle düzeltme (matches.manage yetkisi; Admin örtük olarak sahip); v1'deki /api/admin/match-info uçlarıyla aynı yollar ve gövdeler (MatchInfoAdmin).
 * - GET: düzeltme girilmiş maçlar (en yeni maç önce, en fazla 100).
 * - GET {fixtureId}: maçın bilgisi, varsa düzeltmesi ve araştırmanın bulduğu yayıncı. Maç yoksa 404.
 * - PUT {fixtureId} { "broadcast": "Tabii Spor 1" }: düzeltmeyi kaydeder; boşsa kaldırır. Hemen geçerlidir.
 * - DELETE {fixtureId}: düzeltmeyi kaldırır.
 */
@RestController
@RequestMapping("/api/v2/admin/match-info")
public class MatchInfoController {

    public static final String MATCHES_MANAGE = "matches.manage";

    private final MatchInfoAdmin matchInfo;

    /**
     * @param matchInfo Maç bilgisi yönetimi
     */
    public MatchInfoController(MatchInfoAdmin matchInfo) {
        this.matchInfo = matchInfo;
    }

    /**
     * @param broadcast Yayıncı kanalı (en fazla 100); boşsa düzeltme kaldırılır
     */
    public record MatchInfoRequest(String broadcast) {
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Düzeltme girilmiş maçlar
     */
    @GetMapping
    public ResponseEntity<?> getAll(@AuthenticationPrincipal Jwt jwt) {
        return allowed(jwt) ? ResponseEntity.ok(matchInfo.list()) : forbidden();
    }

    /**
     * @param fixtureId Maç numarası
     * @param jwt Doğrulanmış token
     * @return Maçın bilgisi veya 404
     */
    @GetMapping("/{fixtureId}")
    public ResponseEntity<?> get(@PathVariable int fixtureId, @AuthenticationPrincipal Jwt jwt) {
        return allowed(jwt) ? orNotFound(matchInfo.get(fixtureId), fixtureId) : forbidden();
    }

    /**
     * @param fixtureId Maç numarası
     * @param request Yayıncı
     * @param jwt Doğrulanmış token
     * @return Maçın güncel bilgisi; 400 veya 404
     */
    @PutMapping("/{fixtureId}")
    public ResponseEntity<?> save(@PathVariable int fixtureId, @RequestBody MatchInfoRequest request, @AuthenticationPrincipal Jwt jwt) {
        if (!allowed(jwt)) {
            return forbidden();
        }

        String error = optional(request.broadcast(), 100, "Yayıncı", "Broadcaster");
        if (error != null) {
            return problem(HttpStatus.BAD_REQUEST, error);
        }

        return orNotFound(matchInfo.save(fixtureId, request.broadcast(), jwt.getClaimAsString(V1JwtClaims.NAME)), fixtureId);
    }

    /**
     * @param fixtureId Maç numarası
     * @param jwt Doğrulanmış token
     * @return 204 veya 404
     */
    @DeleteMapping("/{fixtureId}")
    public ResponseEntity<?> remove(@PathVariable int fixtureId, @AuthenticationPrincipal Jwt jwt) {
        return allowed(jwt) ? toResponse(matchInfo.remove(fixtureId, jwt.getClaimAsString(V1JwtClaims.NAME))) : forbidden();
    }

    private static ResponseEntity<?> orNotFound(Optional<MatchInfoView> view, int fixtureId) {
        return view.<ResponseEntity<?>>map(ResponseEntity::ok)
            .orElseGet(() -> problem(HttpStatus.NOT_FOUND, Lang.t(fixtureId + " numaralı maç bulunamadı.", "Match " + fixtureId + " was not found.")));
    }

    private static boolean allowed(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, MATCHES_MANAGE);
    }
}