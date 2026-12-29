package com.matchforecast.backendv2.web;

import java.util.Optional;

import com.matchforecast.backendv2.favorites.FavoriteStore;
import com.matchforecast.backendv2.matches.ApiFootballException;
import com.matchforecast.backendv2.matches.MatchAccess;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.matches.MatchStatus;
import com.matchforecast.backendv2.models.common.account.NotificationSettings;
import com.matchforecast.backendv2.models.common.match.MatchSummary;
import org.springframework.http.HttpStatus;
import org.springframework.http.ProblemDetail;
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
 * Favori ligler, favori maçlar ve favori maç bildirim tercihleri; v1'deki /api/me/favorite-leagues, /api/me/favorite-matches ve /api/me/notification-settings ile aynı uçlar ve gövdeler.
 * Ekleme ve silme idempotenttir; ikisi de güncel listeyi döner ki frontend ayrıca GET yapmasın.
 * Misafir hesabı paylaşılan bir hesap olduğu için kapalıdır (403).
 */
@RestController
@RequestMapping("/api/v2/me")
public class FavoritesController {

    private final FavoriteStore store;
    private final MatchProvider matches;

    /**
     * @param store Favori deposu
     * @param matches Maç bilgisi (eklenen maçın saati ve takımları)
     */
    public FavoritesController(FavoriteStore store, MatchProvider matches) {
        this.store = store;
        this.matches = matches;
    }

    // ---------- Favori ligler ----------

    /**
     * @param jwt Doğrulanmış token
     * @return Lig anahtarları ("Ülke / Lig")
     */
    @GetMapping("/favorite-leagues")
    public ResponseEntity<?> leagues(@AuthenticationPrincipal Jwt jwt) {
        return MatchAccess.isGuest(jwt) ? guest() : ResponseEntity.ok(store.leagues(userId(jwt)));
    }

    /**
     * Örnek: PUT /api/v2/me/favorite-leagues?league=Turkey%20%2F%20S%C3%BCper%20Lig
     *
     * @param jwt Doğrulanmış token
     * @param league Lig anahtarı
     * @return Güncel liste
     */
    @PutMapping("/favorite-leagues")
    public ResponseEntity<?> addLeague(@AuthenticationPrincipal Jwt jwt, @RequestParam(required = false) String league) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        } else if (!validLeague(league)) {
            return invalidLeague();
        }

        return ResponseEntity.ok(store.addLeague(userId(jwt), league.trim()));
    }

    /**
     * @param jwt Doğrulanmış token
     * @param league Lig anahtarı
     * @return Güncel liste
     */
    @DeleteMapping("/favorite-leagues")
    public ResponseEntity<?> removeLeague(@AuthenticationPrincipal Jwt jwt, @RequestParam(required = false) String league) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        } else if (!validLeague(league)) {
            return invalidLeague();
        }

        return ResponseEntity.ok(store.removeLeague(userId(jwt), league.trim()));
    }

    // ---------- Favori maçlar ----------

    /**
     * @param jwt Doğrulanmış token
     * @return Dünden bu yana başlayan / başlayacak favorilerin maç numaraları
     */
    @GetMapping("/favorite-matches")
    public ResponseEntity<?> favoriteMatches(@AuthenticationPrincipal Jwt jwt) {
        return MatchAccess.isGuest(jwt) ? guest() : ResponseEntity.ok(store.matches(userId(jwt)));
    }

    /**
     * Zil paneli: bildirimi beklenen favoriler (takımlar, saat, kadro / başlama bildiriminin durumu).
     *
     * @param jwt Doğrulanmış token
     * @return Bekleyen favoriler
     */
    @GetMapping("/favorite-matches/pending")
    public ResponseEntity<?> pending(@AuthenticationPrincipal Jwt jwt) {
        return MatchAccess.isGuest(jwt) ? guest() : ResponseEntity.ok(store.pending(userId(jwt)));
    }

    /**
     * Maçı favorilere ekler; bitmiş / ertelenmiş maç eklenemez, en fazla 50 favori.
     *
     * @param jwt Doğrulanmış token
     * @param fixtureId Maç numarası
     * @return Güncel liste; maç yoksa 404, bitmişse ya da sınır dolduysa 400
     */
    @PutMapping("/favorite-matches/{fixtureId}")
    public ResponseEntity<?> addMatch(@AuthenticationPrincipal Jwt jwt, @PathVariable int fixtureId) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        }

        int userId = userId(jwt);
        if (store.isFavorite(userId, fixtureId)) {
            return ResponseEntity.ok(store.matches(userId));
        }

        Optional<MatchSummary> match;
        try {
            match = matches.getMatch(fixtureId);
        } catch (ApiFootballException ex) {
            return problem(ex.getStatus(), ex.getMessage());
        }

        if (match.isEmpty()) {
            return problem(HttpStatus.NOT_FOUND, Lang.t("Maç bulunamadı.", "Match not found."));
        } else if (MatchStatus.isFinished(match.get().status())) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Bitmiş ya da ertelenmiş maç favorilere eklenemez.",
                "A finished or postponed match cannot be added to favourites."));
        } else if (store.activeMatchCount(userId) >= FavoriteStore.MAX_FAVORITE_MATCHES) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("En fazla " + FavoriteStore.MAX_FAVORITE_MATCHES + " favori maç eklenebilir.",
                "You can add at most " + FavoriteStore.MAX_FAVORITE_MATCHES + " favourite matches."));
        }

        return ResponseEntity.ok(store.addMatch(userId, match.get()));
    }

    /**
     * @param jwt Doğrulanmış token
     * @param fixtureId Maç numarası
     * @return Güncel liste
     */
    @DeleteMapping("/favorite-matches/{fixtureId}")
    public ResponseEntity<?> removeMatch(@AuthenticationPrincipal Jwt jwt, @PathVariable int fixtureId) {
        return MatchAccess.isGuest(jwt) ? guest() : ResponseEntity.ok(store.removeMatch(userId(jwt), fixtureId));
    }

    // ---------- Bildirim tercihleri ----------

    /**
     * @param jwt Doğrulanmış token
     * @return lineups, kickoff, goals, redCards, halfTime, fullTime (true = açık)
     */
    @GetMapping("/notification-settings")
    public ResponseEntity<?> notificationSettings(@AuthenticationPrincipal Jwt jwt) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        }

        return store.notificationSettings(userId(jwt)).<ResponseEntity<?>>map(ResponseEntity::ok).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Yeni tercihler
     * @return Kaydedilen tercihler
     */
    @PutMapping("/notification-settings")
    public ResponseEntity<?> saveNotificationSettings(@AuthenticationPrincipal Jwt jwt, @RequestBody NotificationSettings request) {
        if (MatchAccess.isGuest(jwt)) {
            return guest();
        }

        return store.saveNotificationSettings(userId(jwt), request).<ResponseEntity<?>>map(ResponseEntity::ok).orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param league Lig anahtarı
     * @return Boş değil ve en fazla 200 karakter
     */
    static boolean validLeague(String league) {
        return league != null && !league.isBlank() && league.trim().length() <= FavoriteStore.MAX_LEAGUE_LENGTH;
    }

    private static ResponseEntity<?> invalidLeague() {
        return problem(HttpStatus.BAD_REQUEST, Lang.t(
            "Lig adı boş olamaz ve en fazla " + FavoriteStore.MAX_LEAGUE_LENGTH + " karakter olabilir.",
            "League must not be empty and can be at most " + FavoriteStore.MAX_LEAGUE_LENGTH + " characters."));
    }

    private static int userId(Jwt jwt) {
        return Integer.parseInt(jwt.getSubject());
    }

    private static ResponseEntity<?> guest() {
        return problem(HttpStatus.FORBIDDEN, Lang.t("Misafir hesabında favoriler kullanılamaz.", "Favourites are not available for the guest account."));
    }

    private static ResponseEntity<?> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }
}