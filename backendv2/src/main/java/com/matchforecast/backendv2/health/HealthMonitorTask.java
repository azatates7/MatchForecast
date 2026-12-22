package com.matchforecast.backendv2.health;

import java.net.InetAddress;
import java.net.UnknownHostException;
import java.time.Clock;
import java.time.Duration;
import java.time.OffsetDateTime;
import java.time.format.DateTimeFormatter;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.function.BooleanSupplier;

import com.matchforecast.backendv2.config.JobsProperties;
import com.matchforecast.backendv2.health.HealthStateTracker.Change;
import com.matchforecast.backendv2.health.HealthStateTracker.Check;
import com.matchforecast.backendv2.health.HealthStateTracker.Status;
import com.matchforecast.backendv2.jobs.BackgroundTask;
import com.matchforecast.backendv2.mail.MailService;
import com.matchforecast.backendv2.matches.ApiFootballQuotaAlert;
import com.matchforecast.backendv2.matches.MatchProvider;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.amqp.rabbit.connection.Connection;
import org.springframework.amqp.rabbit.connection.ConnectionFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.core.env.Environment;
import org.springframework.data.redis.core.RedisCallback;
import org.springframework.data.redis.core.StringRedisTemplate;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Component;

/**
 * Uygulama içi sağlık izleme; v1'deki HealthMonitorService ile aynı kurallar ve e-postalar.
 * Veritabanı, Redis ve (açıksa) RabbitMQ düzenli denenir; bir bileşen bozulunca ve düzelince yöneticiye bir kez e-posta gider.
 * Redis ve RabbitMQ bozulunca site çalışmaya devam ettiği için dışarıdan izleme bunu fark etmez.
 */
@Component
public class HealthMonitorTask implements BackgroundTask {

    private static final Log LOG = LogFactory.getLog(HealthMonitorTask.class);
    private static final DateTimeFormatter TIME = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss xxx");

    private final JdbcClient jdbc;
    private final StringRedisTemplate redis;
    private final ConnectionFactory rabbit;
    private final MailService mail;
    private final Clock clock;
    private final boolean enabled;
    private final boolean rabbitEnabled;
    private final boolean smtpEnabled;
    private final int intervalSeconds;
    private final List<String> adminEmails;
    private final String environmentName;
    private final HealthStateTracker tracker;

    /**
     * @param jdbc JDBC istemcisi
     * @param redis Redis istemcisi
     * @param rabbit RabbitMQ bağlantısı
     * @param mail E-posta
     * @param clock Saat
     * @param jobs İş ayarları
     * @param rabbitEnabled RabbitMQ kullanılıyor mu
     * @param smtpEnabled Yönetici e-postaları açık mı
     * @param intervalSeconds Kontrol aralığı (saniye, en az 30)
     * @param consecutiveChecks Değişikliğin onaylanması için gereken ardışık kontrol
     * @param environment Spring ortamı (yönetici adresleri ve ortam adı)
     */
    public HealthMonitorTask(JdbcClient jdbc, StringRedisTemplate redis, ConnectionFactory rabbit, MailService mail, Clock clock,
                             JobsProperties jobs, @Value("${matchforecast.rabbitmq.enabled:false}") boolean rabbitEnabled,
                             @Value("${Smtp__Enabled:true}") boolean smtpEnabled,
                             @Value("${HealthMonitor__IntervalSeconds:120}") int intervalSeconds,
                             @Value("${HealthMonitor__ConsecutiveChecks:2}") int consecutiveChecks, Environment environment) {
        this.jdbc = jdbc;
        this.redis = redis;
        this.rabbit = rabbit;
        this.mail = mail;
        this.clock = clock;
        this.enabled = jobs.healthMonitor();
        this.rabbitEnabled = rabbitEnabled;
        this.smtpEnabled = smtpEnabled;
        this.intervalSeconds = Math.max(30, intervalSeconds);
        this.adminEmails = ApiFootballQuotaAlert.adminEmails(environment);
        this.environmentName = environment.getProperty("ASPNETCORE_ENVIRONMENT", "Development");
        this.tracker = new HealthStateTracker(consecutiveChecks);
    }

    @Override
    public String name() {
        return "health-monitor";
    }

    @Override
    public boolean enabled() {
        return enabled;
    }

    @Override
    public Duration startDelay() {
        // Açılışta bağımlılıklar henüz hazır olmayabilir.
        return Duration.ofSeconds(60);
    }

    @Override
    public Duration interval() {
        return Duration.ofSeconds(intervalSeconds);
    }

    @Override
    public void runOnce() {
        for (Change change : tracker.update(checks())) {
            LOG.warn("Health of " + change.name() + " changed: " + change.from() + " -> " + change.to() + ". " + change.description());
            if (smtpEnabled && !adminEmails.isEmpty()) {
                mail.sendTextInBackground(adminEmails, subject(change, environmentName), body(change), "Health notification for " + change.name());
            }
        }
    }

    private Map<String, Check> checks() {
        Map<String, Check> checks = new LinkedHashMap<>();
        checks.put("database", check(() -> jdbc.sql("SELECT 1").query(Integer.class).single() == 1, Status.Unhealthy,
            "Veritabanına bağlanılamıyor."));
        checks.put("redis", check(() -> redis.execute((RedisCallback<String>) connection -> connection.ping()) != null, Status.Degraded,
            "Redis'e ulaşılamıyor; cache devre dışı."));
        if (rabbitEnabled) {
            checks.put("rabbitmq", check(this::rabbitOpen, Status.Degraded,
                "RabbitMQ'ya ulaşılamıyor; tahminler doğrudan veritabanına yazılıyor."));
        }

        return checks;
    }

    private boolean rabbitOpen() {
        Connection connection = rabbit.createConnection();
        try {
            return connection.isOpen();
        } finally {
            // Paylaşılan bağlantı kapanmaz, yalnızca havuza bırakılır.
            connection.close();
        }
    }

    private static Check check(BooleanSupplier probe, Status failure, String description) {
        try {
            return probe.getAsBoolean() ? new Check(Status.Healthy, null) : new Check(failure, description);
        } catch (RuntimeException ex) {
            LOG.warn(description, ex);

            return new Check(failure, description);
        }
    }

    /**
     * @param change Değişiklik
     * @param environmentName Ortam adı
     * @return E-posta konusu
     */
    static String subject(Change change, String environmentName) {
        String prefix = "[MatchForecast][" + environmentName + "] ";
        if (change.to() == Status.Healthy) {
            return prefix + "Düzeldi: " + displayName(change.name());
        }

        return prefix + "Sorun: " + displayName(change.name()) + (change.to() == Status.Unhealthy ? " çalışmıyor" : " kısmen çalışıyor");
    }

    private String body(Change change) {
        StringBuilder text = new StringBuilder();
        text.append("Bileşen : ").append(displayName(change.name())).append('\n');
        text.append("Durum   : ").append(change.from()).append(" -> ").append(change.to()).append('\n');
        text.append("Zaman   : ").append(TIME.format(OffsetDateTime.now(clock.withZone(MatchProvider.ISTANBUL)))).append('\n');
        text.append("Sunucu  : ").append(hostName()).append('\n');
        if (change.description() != null) {
            text.append("Açıklama: ").append(change.description()).append('\n');
        }

        text.append('\n').append(change.to() == Status.Healthy
            ? "Bileşen yeniden sağlıklı."
            : "Ayrıntılar API loglarında. Bileşen düzelince ayrıca bilgi verilir; aynı sorun için tekrar mail gönderilmez.").append('\n');

        return text.toString();
    }

    private static String hostName() {
        try {
            return InetAddress.getLocalHost().getHostName();
        } catch (UnknownHostException ex) {
            return "?";
        }
    }

    private static String displayName(String name) {
        return switch (name) {
            case "database" -> "Veritabanı";
            case "redis" -> "Redis";
            case "rabbitmq" -> "RabbitMQ";
            default -> name;
        };
    }
}
