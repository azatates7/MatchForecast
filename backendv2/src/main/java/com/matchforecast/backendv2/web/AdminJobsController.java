package com.matchforecast.backendv2.web;

import java.time.LocalTime;
import java.time.OffsetDateTime;
import java.util.List;
import java.util.Map;

import com.matchforecast.backendv2.jobs.DailyForecastRunner;
import com.matchforecast.backendv2.jobs.HalfTimeAnalysis;
import com.matchforecast.backendv2.jobs.JobAdmin;
import com.matchforecast.backendv2.jobs.JobRunStore;
import com.matchforecast.backendv2.matches.MatchProvider;
import com.matchforecast.backendv2.security.V1JwtClaims;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.quartz.SchedulerException;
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
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

/**
 * Zamanlanmış işler (jobs.manage yetkisi; Admin örtük olarak sahip, 2FA'lı token'la); v1'deki /api/admin/jobs ile aynı uçlar ve gövdeler.
 * - GET daily-forecasts: durum (saatler, sonraki çalışma, ilerleme, son çalışmalar).
 * - POST daily-forecasts/run?force=: işi arka planda başlatır (202); zaten çalışıyorsa ya da v2'nin işleri kapalıysa 409.
 * - PUT daily-forecasts/schedule { "times": ["00:15", "12:15"] }: 1-6 saat; hemen geçerli olur ve app_settings'e yazılır.
 * - GET / POST / DELETE popular-teams: gece analizine her zaman alınan takımlar (v1 ile ortak tablo; bir sonraki çalışmada geçerli).
 * - POST half-time/run: devre arasındaki maçların ikinci yarı analizini arka planda üretir (202); ayar kapalıysa ya da iş çalışıyorsa 409.
 */
@RestController
@RequestMapping("/api/v2/admin/jobs")
public class AdminJobsController {

    public static final String JOBS_MANAGE = "jobs.manage";

    private static final Log LOG = LogFactory.getLog(AdminJobsController.class);

    private final JobAdmin admin;
    private final DailyForecastRunner runner;
    private final JobRunStore runs;
    private final HalfTimeAnalysis halfTime;

    /**
     * @param admin İş yönetimi
     * @param runner Gece analizi
     * @param runs Çalışma kaydı ve popüler takımlar
     * @param halfTime İkinci yarı işi
     */
    public AdminJobsController(JobAdmin admin, DailyForecastRunner runner, JobRunStore runs, HalfTimeAnalysis halfTime) {
        this.admin = admin;
        this.runner = runner;
        this.runs = runs;
        this.halfTime = halfTime;
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Durum
     */
    @GetMapping("/daily-forecasts")
    public ResponseEntity<?> status(@AuthenticationPrincipal Jwt jwt) {
        return allowed(jwt) ? ResponseEntity.ok(admin.status()) : forbidden();
    }

    /**
     * Gece analizini elle başlatır. force=true (varsayılan, "Şimdi çalıştır"): hepsi yeniden üretilir; force=false ("Eksikleri tamamla"): yalnızca tahmini olmayanlar.
     *
     * @param jwt Doğrulanmış token
     * @param force Hazır tahminler de yeniden üretilsin mi
     * @return 202
     */
    @PostMapping("/daily-forecasts/run")
    public ResponseEntity<?> run(@AuthenticationPrincipal Jwt jwt, @RequestParam(defaultValue = "true") boolean force) {
        if (!allowed(jwt)) {
            return forbidden();
        } else if (!admin.isEnabled()) {
            return disabled();
        }

        String by = jwt.getClaimAsString(V1JwtClaims.NAME);
        if (!runner.startInBackground(force, by)) {
            return problem(HttpStatus.CONFLICT, Lang.t("İş zaten çalışıyor; bitince tekrar deneyin.", "The job is already running; try again when it finishes."));
        }

        LOG.info("Daily forecast job started manually by " + by + " (force: " + force + ").");

        return ResponseEntity.accepted().body(Map.of("jobId", "v2-" + System.currentTimeMillis()));
    }

    /**
     * Şu an devre arasında olan ve analizi bulunan maçların ikinci yarı analizini üretir.
     *
     * @param jwt Doğrulanmış token
     * @return 202
     */
    @PostMapping("/half-time/run")
    public ResponseEntity<?> runHalfTime(@AuthenticationPrincipal Jwt jwt) {
        if (!allowed(jwt)) {
            return forbidden();
        } else if (!halfTime.isEnabled()) {
            return problem(HttpStatus.CONFLICT, Lang.t("İkinci yarı işi v2'de kapalı (JobsV2__HalfTime=false); v1 panelinden başlatın.",
                "The second-half job is disabled in v2 (JobsV2__HalfTime=false); start it from the v1 panel."));
        } else if (!halfTime.secondHalfEnabled()) {
            return problem(HttpStatus.CONFLICT, Lang.t("İkinci yarı analizi kapalı (Forecast:SecondHalf=false).",
                "The second-half analysis is disabled (Forecast:SecondHalf=false)."));
        } else if (halfTime.isRunning()) {
            return problem(HttpStatus.CONFLICT, Lang.t("İş zaten çalışıyor; bitince tekrar deneyin.", "The job is already running; try again when it finishes."));
        }

        halfTime.startInBackground();
        LOG.info("Half-time analysis job started manually by " + jwt.getClaimAsString(V1JwtClaims.NAME) + ".");

        return ResponseEntity.accepted().body(Map.of("jobId", "v2-" + System.currentTimeMillis()));
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Saatler
     * @return 204
     */
    @PutMapping("/daily-forecasts/schedule")
    public ResponseEntity<?> schedule(@AuthenticationPrincipal Jwt jwt, @RequestBody UpdateJobScheduleRequest request) {
        if (!allowed(jwt)) {
            return forbidden();
        } else if (!admin.isEnabled()) {
            return disabled();
        }

        List<LocalTime> times = JobAdmin.parseTimes(request.times());
        if (times == null) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t(
                "1 ile " + JobAdmin.MAX_TIMES + " arasında saat girin (SS:dd, ör. 00:15).",
                "Enter between 1 and " + JobAdmin.MAX_TIMES + " times (HH:mm, e.g. 00:15)."));
        }

        try {
            admin.updateSchedule(times, jwt.getClaimAsString(V1JwtClaims.NAME));
        } catch (SchedulerException ex) {
            LOG.error("Daily forecast schedule could not be changed.", ex);

            return problem(HttpStatus.INTERNAL_SERVER_ERROR, Lang.t("Saatler kaydedilemedi.", "The schedule could not be saved."));
        }

        return ResponseEntity.noContent().build();
    }

    /**
     * @param jwt Doğrulanmış token
     * @return Popüler takımlar
     */
    @GetMapping("/popular-teams")
    public ResponseEntity<?> popularTeams(@AuthenticationPrincipal Jwt jwt) {
        return allowed(jwt) ? ResponseEntity.ok(runs.popularTeamList()) : forbidden();
    }

    /**
     * @param jwt Doğrulanmış token
     * @param request Takım numarası ve adı
     * @return Eklenen takım; numara zaten listedeyse 409
     */
    @PostMapping("/popular-teams")
    public ResponseEntity<?> addPopularTeam(@AuthenticationPrincipal Jwt jwt, @RequestBody PopularTeamRequest request) {
        if (!allowed(jwt)) {
            return forbidden();
        }

        String name = request.name() == null ? "" : request.name().trim();
        if (request.teamId() < 1 || name.isEmpty() || name.length() > 100) {
            return problem(HttpStatus.BAD_REQUEST, Lang.t("Takım adı boş olamaz.", "Team name cannot be empty."));
        }

        JobRunStore.PopularTeam team = new JobRunStore.PopularTeam(request.teamId(), name,
            OffsetDateTime.now(MatchProvider.ISTANBUL).withNano(0), jwt.getClaimAsString(V1JwtClaims.NAME));
        if (!runs.addPopularTeam(team)) {
            return problem(HttpStatus.CONFLICT, Lang.t(request.teamId() + " numaralı takım zaten listede.", "Team " + request.teamId() + " is already in the list."));
        }

        LOG.info("Popular team " + team.teamId() + " (" + team.name() + ") added by " + team.createdBy() + ".");

        return ResponseEntity.ok(team);
    }

    /**
     * @param jwt Doğrulanmış token
     * @param teamId Takım numarası
     * @return 204; listede yoksa 404
     */
    @DeleteMapping("/popular-teams/{teamId}")
    public ResponseEntity<?> removePopularTeam(@AuthenticationPrincipal Jwt jwt, @PathVariable int teamId) {
        if (!allowed(jwt)) {
            return forbidden();
        } else if (!runs.removePopularTeam(teamId)) {
            return ResponseEntity.notFound().build();
        }

        LOG.info("Popular team " + teamId + " removed by " + jwt.getClaimAsString(V1JwtClaims.NAME) + ".");

        return ResponseEntity.noContent().build();
    }

    private static boolean allowed(Jwt jwt) {
        return V1JwtClaims.hasPermission(jwt, JOBS_MANAGE);
    }

    private static ResponseEntity<?> forbidden() {
        return problem(HttpStatus.FORBIDDEN, Lang.t("Bu işlem için yetkiniz yok.", "You do not have permission for this action."));
    }

    private static ResponseEntity<?> disabled() {
        return problem(HttpStatus.CONFLICT, Lang.t(
            "V2'nin zamanlanmış işleri kapalı (JobsV2__Enabled=false); gece analizini v1 yönetiyor.",
            "V2 scheduled jobs are disabled (JobsV2__Enabled=false); the nightly analysis is run by v1."));
    }

    private static ResponseEntity<?> problem(HttpStatus status, String detail) {
        return ResponseEntity.status(status).body(ProblemDetail.forStatusAndDetail(status, detail));
    }

    /**
     * V1'deki UpdateJobScheduleRequest.
     *
     * @param times Saatler ("00:15")
     */
    public record UpdateJobScheduleRequest(List<String> times) {
    }

    /**
     * V1'deki PopularTeamRequest.
     *
     * @param teamId API-Football takım numarası
     * @param name Takım adı
     */
    public record PopularTeamRequest(int teamId, String name) {
    }
}