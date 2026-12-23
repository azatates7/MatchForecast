package com.matchforecast.backendv2.web;

import static com.matchforecast.backendv2.web.AdminResponses.forbidden;
import static com.matchforecast.backendv2.web.AdminResponses.problem;

import java.net.URI;
import java.util.Optional;

import com.matchforecast.backendv2.links.ManualLinks;
import com.matchforecast.backendv2.links.TransfermarktImport;
import com.matchforecast.backendv2.links.TransfermarktLinkStore;
import com.matchforecast.backendv2.links.TransfermarktLinkStore.Link;
import com.matchforecast.backendv2.links.TransfermarktLinks;
import com.matchforecast.backendv2.matches.CoachPages;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;
import org.springframework.security.core.annotation.AuthenticationPrincipal;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.RequestMapping;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Dış bağlantılar; v1'deki LinksController ile aynı kurallar.
 * - GET /api/v2/links/transfermarkt/{kind}/{id}?name=&lang=: oyuncu (player) veya kulüp (team) için API-Football numarasıyla Transfermarkt profiline yönlendirir (302).
 *   Kulüpte önce elle girilmiş karşılık (manual-names.json), sonra numara eşleşmesi, o da yoksa ada göre bulma; hiçbiri yoksa Transfermarkt araması (name ile). Teknik direktör (coach): lig sayfalarında (CoachPages) bulunduysa profil, yoksa ada göre arama.
 *   Tarayıcı yeni sekmede açtığı için token gönderemez: anonimdir. Yalnızca transfermarkt alan adına yönlendirir (açık yönlendirme yok).
 * - GET /api/v2/admin/links/transfermarkt: eşleştirme sayıları (jobs.manage).
 * - POST /api/v2/admin/links/transfermarkt/import: içe aktarmayı arka planda başlatır (202); v2'de kapalıysa 409.
 */
@RestController
@RequestMapping("/api/v2")
public class LinksController {

    private static final int MAX_NAME_LENGTH = 100;

    private final TransfermarktLinkStore links;
    private final ManualLinks manual;
    private final TransfermarktImport importer;
    private final CoachPages coaches;

    /**
     * @param links Eşleştirmeler (veritabanı)
     * @param manual Elle girilen karşılıklar
     * @param importer İçe aktarma
     * @param coaches Lig sayfalarındaki hocalar
     */
    public LinksController(TransfermarktLinkStore links, ManualLinks manual, TransfermarktImport importer, CoachPages coaches) {
        this.links = links;
        this.manual = manual;
        this.importer = importer;
        this.coaches = coaches;
    }

    /**
     * @param kind team / player / coach
     * @param id API-Football numarası (hocada 0)
     * @param name Ekrandaki ad
     * @param lang Arayüz dili ("en" => transfermarkt.com)
     * @return 302 Transfermarkt profiline ya da aramasına; bilinmeyen tür 404
     */
    @GetMapping("/links/transfermarkt/{kind}/{id}")
    public ResponseEntity<Void> transfermarkt(@PathVariable String kind, @PathVariable int id, @RequestParam(required = false) String name,
                                              @RequestParam(required = false) String lang) {
        return target(kind, id, name, lang)
            .map(url -> ResponseEntity.status(HttpStatus.FOUND).location(URI.create(url)).<Void>build())
            .orElseGet(() -> ResponseEntity.notFound().build());
    }

    /**
     * @param kind team / player / coach
     * @param id API-Football numarası
     * @param rawName Ekrandaki ad
     * @param lang Arayüz dili
     * @return Yönlendirme adresi; bilinmeyen türde boş
     */
    Optional<String> target(String kind, int id, String rawName, String lang) {
        if (!TransfermarktLinks.TEAM.equals(kind) && !TransfermarktLinks.PLAYER.equals(kind) && !TransfermarktLinks.COACH.equals(kind)) {
            return Optional.empty();
        }

        String name = rawName == null || rawName.isBlank() ? null : rawName.strip();
        if (name != null && name.length() > MAX_NAME_LENGTH) {
            name = name.substring(0, MAX_NAME_LENGTH);
        }

        if (TransfermarktLinks.COACH.equals(kind)) {
            Integer coachId = coaches.transfermarktId(name);

            return Optional.of(coachId != null ? TransfermarktLinks.profileUrl(kind, coachId, name, lang) : TransfermarktLinks.searchUrl(name, lang));
        }

        if (TransfermarktLinks.TEAM.equals(kind)) {
            ManualLinks.Team team = manual.findTeam(id, name);
            if (team != null) {
                return Optional.of(TransfermarktLinks.profileUrl(kind, team.transfermarktId(), team.transfermarktName(), lang));
            }
        }

        // Adreste Transfermarkt'taki ad kullanılır ("Coventry" => "coventry-city"); kayıtta ad yoksa gelen ad.
        Optional<Link> link = links.find(kind, id);
        if (link.isPresent()) {
            String linkName = link.get().name() != null && !link.get().name().isEmpty() ? link.get().name() : name;

            return Optional.of(TransfermarktLinks.profileUrl(kind, link.get().transfermarktId(), linkName, lang));
        }

        if (TransfermarktLinks.TEAM.equals(kind) && name != null) {
            Optional<Link> byName = links.findTeamByName(name);
            if (byName.isPresent()) {
                return Optional.of(TransfermarktLinks.profileUrl(kind, byName.get().transfermarktId(), byName.get().name(), lang));
            }
        }

        return Optional.of(TransfermarktLinks.searchUrl(name, lang));
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Eşleştirme sayıları ve son içe aktarma
     */
    @GetMapping("/admin/links/transfermarkt")
    public ResponseEntity<?> status(@AuthenticationPrincipal Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, AdminJobsController.JOBS_MANAGE) ? ResponseEntity.ok(links.status()) : forbidden();
    }

    /**
     * İçe aktarma birkaç dakika sürebilir, bu yüzden arka planda çalışır.
     *
     * @param jwt Doğrulanmış token
     * @return 202; v2'de kapalıysa 409
     */
    @PostMapping("/admin/links/transfermarkt/import")
    public ResponseEntity<?> importLinks(@AuthenticationPrincipal Jwt jwt) {
        if (!V1JwtClaims.hasPermission(jwt, AdminJobsController.JOBS_MANAGE)) {
            return forbidden();
        }

        if (!importer.isEnabled()) {
            return problem(HttpStatus.CONFLICT, Lang.t("Transfermarkt içe aktarması v2'de kapalı (JobsV2__TransfermarktImport=false); v1 panelinden başlatın.",
                "The Transfermarkt import is disabled in v2 (JobsV2__TransfermarktImport=false); start it from the v1 panel."));
        }

        importer.startInBackground();

        return ResponseEntity.accepted().build();
    }
}