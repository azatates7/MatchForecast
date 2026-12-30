using MatchForecast.Data.Entity;
using MatchForecast.Data.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MatchForecast.Common.Enums;

namespace MatchForecast.Data.Configuration;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    /*
     * Supabase "public" şemasını Data API (REST) ile dışarı açar; RLS kapalı bir tabloya anon key ile erişilebilir.
     * Tablolar ayrı şemada tutulur, böylece yalnızca bu API (connection string) üzerinden erişilir.
     */
    public const string Schema = "matchforecast";

    private static readonly TimeZoneInfo Istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    // DB'de UTC (timestamptz) kalır; entity'de İstanbul saati. Yazarken UTC'ye, okurken İstanbul'a çevrilir.
    private static readonly ValueConverter<DateTime, DateTime> IstanbulTime = new(
        v => TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(v, DateTimeKind.Unspecified), Istanbul),
        v => TimeZoneInfo.ConvertTimeFromUtc(v, Istanbul));

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Group> Groups => Set<Group>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserGroup> UserGroups => Set<UserGroup>();
    public DbSet<GroupRole> GroupRoles => Set<GroupRole>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserLogin> UserLogins => Set<UserLogin>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<UserFavoriteLeague> UserFavoriteLeagues => Set<UserFavoriteLeague>();
    public DbSet<MatchFavorite> MatchFavorites => Set<MatchFavorite>();
    public DbSet<UserPushSubscription> PushSubscriptions => Set<UserPushSubscription>();
    public DbSet<ForecastRecord> Forecasts => Set<ForecastRecord>();
    public DbSet<AiUsage> AiUsages => Set<AiUsage>();
    public DbSet<ApiFootballRequest> ApiFootballRequests => Set<ApiFootballRequest>();
    public DbSet<MatchResult> MatchResults => Set<MatchResult>();
    public DbSet<JobRunDetails> JobRunDetails => Set<JobRunDetails>();
    public DbSet<TransfermarktLink> TransfermarktLinks => Set<TransfermarktLink>();
    public DbSet<ForecastRequest> ForecastRequests => Set<ForecastRequest>();
    public DbSet<PopularTeam> PopularTeams => Set<PopularTeam>();
    public DbSet<FootballLink> FootballLinks => Set<FootballLink>();
    public DbSet<MatchOverride> MatchOverrides => Set<MatchOverride>();
    public DbSet<LockEntry> Locks => Set<LockEntry>();
    public DbSet<PendingRegistration> PendingRegistrations => Set<PendingRegistration>();
    public DbSet<PhoneVerification> PhoneVerifications => Set<PhoneVerification>();

    // Program.cs (DI kaydı) ve açılıştaki ayar yükleyici aynı Npgsql ayarlarını kullansın.
    public static void UseDatabase(DbContextOptionsBuilder options, string? connectionString) =>
        options.UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", Schema));

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Migrate()/MigrateAsync() sonunda çalışır. Seed bağlantısı Data projesinde kalsın, Program.cs bilmesin.
        optionsBuilder
            .UseSeeding((context, performed) =>
            {
                RoleSeed.Seed(context, performed);
                PermissionSeed.Seed(context, performed);
            })
            .UseAsyncSeeding(async (context, performed, cancellationToken) =>
            {
                await RoleSeed.SeedAsync(context, performed, cancellationToken);
                await PermissionSeed.SeedAsync(context, performed, cancellationToken);
            });
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("users");
            e.Property(x => x.UserName).HasMaxLength(50).IsRequired();
            e.Property(x => x.Email).HasMaxLength(256).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.PasswordHash).HasMaxLength(500);
            e.Property(x => x.TwoFactorSecret).HasMaxLength(200);
            e.Property(x => x.TwoFactorRecoveryCodes).HasMaxLength(1000);
            e.Property(x => x.Telephone).HasMaxLength(64);
            e.Property(x => x.TelephoneHint).HasMaxLength(32);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.FirstCreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.UserName).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<Role>(e =>
        {
            e.ToTable("roles");
            e.Property(x => x.Name).HasMaxLength(50).IsRequired();
            e.Property(x => x.Description).HasMaxLength(250);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Group>(e =>
        {
            e.ToTable("groups");
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Description).HasMaxLength(250);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Name).IsUnique();
        });

        // Ara tablolar: bileşik PK aynı atamanın iki kez yapılmasını engeller; kullanıcı/rol/grup silinince atamalar da silinir.
        modelBuilder.Entity<UserRole>(e =>
        {
            e.ToTable("user_roles");
            e.HasKey(x => new { x.UserId, x.RoleId });
            e.Property(x => x.AssignedAt).HasDefaultValueSql("now()");
            e.HasOne(x => x.User).WithMany(x => x.UserRoles).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany(x => x.UserRoles).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserGroup>(e =>
        {
            e.ToTable("user_groups");
            e.HasKey(x => new { x.UserId, x.GroupId });
            e.Property(x => x.AssignedAt).HasDefaultValueSql("now()");
            e.HasOne(x => x.User).WithMany(x => x.UserGroups).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Group).WithMany(x => x.UserGroups).HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GroupRole>(e =>
        {
            e.ToTable("group_roles");
            e.HasKey(x => new { x.GroupId, x.RoleId });
            e.Property(x => x.AssignedAt).HasDefaultValueSql("now()");
            e.HasOne(x => x.Group).WithMany(x => x.GroupRoles).HasForeignKey(x => x.GroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany(x => x.GroupRoles).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        // Yetki anahtarı benzersiz; uygulama küçük harfe çevirerek yazar (unique index büyük/küçük harf duyarlı).
        modelBuilder.Entity<Permission>(e =>
        {
            e.ToTable("permissions");
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.NameEn).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Key).IsUnique();
        });

        // Rol veya yetki silinince atamaları da silinir.
        modelBuilder.Entity<RolePermission>(e =>
        {
            e.ToTable("role_permissions");
            e.HasKey(x => new { x.RoleId, x.PermissionId });
            e.Property(x => x.AssignedAt).HasDefaultValueSql("now()");
            e.HasOne(x => x.Role).WithMany(x => x.RolePermissions).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Permission).WithMany(x => x.RolePermissions).HasForeignKey(x => x.PermissionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserLogin>(e =>
        {
            e.ToTable("user_logins");
            e.Property(x => x.Provider).HasMaxLength(50).IsRequired();
            e.Property(x => x.ProviderKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.ProviderDisplayName).HasMaxLength(100);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            // Aynı Google/GitHub hesabı yalnızca bir kullanıcıya bağlanabilir.
            e.HasIndex(x => new { x.Provider, x.ProviderKey }).IsUnique();
            e.HasOne(x => x.User).WithMany(x => x.Logins).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens");
            // SHA-256 hex = 64 karakter. Refresh isteğinde token bu kolondan aranır, bu yüzden unique index.
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.ReplacedByTokenHash).HasMaxLength(64);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne(x => x.User).WithMany(x => x.RefreshTokens).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PasswordResetToken>(e =>
        {
            e.ToTable("password_reset_tokens");
            e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne(x => x.User).WithMany(x => x.PasswordResetTokens).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // Bileşik PK aynı ligin iki kez favorilenmesini engeller; kullanıcı silinince favorileri de silinir.
        modelBuilder.Entity<UserFavoriteLeague>(e =>
        {
            e.ToTable("user_favorite_leagues");
            e.HasKey(x => new { x.UserId, x.League });
            e.Property(x => x.League).HasMaxLength(200);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasOne(x => x.User).WithMany(x => x.FavoriteLeagues).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // Favori maç: kullanıcı başına maç bir kez; Kickoff index'i dakikalık bildirim taraması için.
        modelBuilder.Entity<MatchFavorite>(e =>
        {
            e.ToTable("match_favorites");
            e.HasKey(x => new { x.UserId, x.FixtureId });
            e.Property(x => x.HomeTeam).HasMaxLength(200);
            e.Property(x => x.AwayTeam).HasMaxLength(200);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Kickoff);
            e.HasOne(x => x.User).WithMany(x => x.FavoriteMatches).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // Web Push aboneliği: tarayıcı başına tek satır (unique Endpoint); kullanıcı silinince abonelikleri de silinir.
        modelBuilder.Entity<UserPushSubscription>(e =>
        {
            e.ToTable("push_subscriptions");
            e.Property(x => x.Endpoint).HasMaxLength(1000).IsRequired();
            e.Property(x => x.P256dh).HasMaxLength(200).IsRequired();
            e.Property(x => x.Auth).HasMaxLength(100).IsRequired();
            e.Property(x => x.Language).HasMaxLength(5).IsRequired();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne(x => x.User).WithMany(x => x.PushSubscriptions).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // Maç başına tek tahmin (unique FixtureId); Kickoff index'i tarih bazlı sorgular (isabet oranı) için.
        modelBuilder.Entity<ForecastRecord>(e =>
        {
            e.ToTable("forecasts");
            e.Property(x => x.Country).HasMaxLength(200);
            e.Property(x => x.League).HasMaxLength(200);
            e.Property(x => x.HomeTeam).HasMaxLength(200);
            e.Property(x => x.AwayTeam).HasMaxLength(200);
            e.Property(x => x.AiProvider).HasMaxLength(50);
            e.Property(x => x.AiModel).HasMaxLength(100);
            e.Property(x => x.ResultJson).HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.FixtureId).IsUnique();
            e.HasIndex(x => x.Kickoff);
        });

        // AI çağrı kaydı; rapor tarih aralığıyla sorgulandığı için CreatedAt index'li.
        modelBuilder.Entity<ForecastRequest>(e =>
        {
            e.ToTable("forecast_requests");
            // 1'den başlayan artan numara: identity (Postgres sequence). Paralel eklemelerde kilitsiz, tekil.
            e.HasKey(x => x.UniqueNumber);
            e.Property(x => x.UniqueNumber).UseIdentityAlwaysColumn();
            e.HasIndex(x => x.UniqueId).IsUnique();
            e.HasIndex(x => x.FixtureId);
            e.HasIndex(x => x.RequestedAt);
            e.Property(x => x.InitiatedBy).HasMaxLength(100);
            e.Property(x => x.MatchResultScore).HasMaxLength(10);
            // Enum adıyla tutulur ("Generated" / "View"): ayrı tablo yok, SQL'de okunur. Sütun sonradan eklenirse eski satırlar üretim sayılır (o zamana kadar yalnızca üretim kaydediliyordu).
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).HasDefaultValue(ForecastRequestKind.Generated);
        });

        modelBuilder.Entity<TransfermarktLink>(e =>
        {
            e.ToTable("transfermarkt_links");
            e.Property(x => x.Kind).HasMaxLength(10);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.NameKey).HasMaxLength(200);
            // Bağlantı tıklandığında önce (tür, API-Football numarası), eşleşme yoksa kulüpte (tür, ad anahtarı) okunur.
            // Numarası bilinmeyen kulüpler 0 ile tutulduğu için ilk indeks tekil değildir (tekillik içe aktarmada sağlanır).
            e.HasIndex(x => new { x.Kind, x.ApiFootballId });
            e.HasIndex(x => new { x.Kind, x.NameKey });
        });

        modelBuilder.Entity<MatchOverride>(e =>
        {
            e.ToTable("match_overrides");
            e.HasKey(x => x.FixtureId);
            e.Property(x => x.FixtureId).ValueGeneratedNever(); // API-Football fikstür numarası
            e.Property(x => x.MatchLabel).HasMaxLength(150);
            e.Property(x => x.League).HasMaxLength(100);
            e.Property(x => x.Broadcast).HasMaxLength(100);
            e.Property(x => x.UpdatedBy).HasMaxLength(50);
        });

        modelBuilder.Entity<PopularTeam>(e =>
        {
            e.ToTable("popular_teams");
            e.HasKey(x => x.TeamId);
            e.Property(x => x.TeamId).ValueGeneratedNever(); // API-Football numarası
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.CreatedBy).HasMaxLength(50);
            // İlk liste (migration ile eklenir). Sonrası admin panelinden yönetilir; silinen satırı migration geri eklemez.
            var seeded = new DateTime(2026, 12, 4, 12, 0, 0);
            e.HasData(
                new PopularTeam { TeamId = 541, Name = "Real Madrid", CreatedAt = seeded },
                new PopularTeam { TeamId = 529, Name = "Barcelona", CreatedAt = seeded },
                new PopularTeam { TeamId = 530, Name = "Atletico Madrid", CreatedAt = seeded },
                new PopularTeam { TeamId = 50, Name = "Manchester City", CreatedAt = seeded },
                new PopularTeam { TeamId = 40, Name = "Liverpool", CreatedAt = seeded },
                new PopularTeam { TeamId = 42, Name = "Arsenal", CreatedAt = seeded },
                new PopularTeam { TeamId = 33, Name = "Manchester United", CreatedAt = seeded },
                new PopularTeam { TeamId = 49, Name = "Chelsea", CreatedAt = seeded },
                new PopularTeam { TeamId = 157, Name = "Bayern München", CreatedAt = seeded },
                new PopularTeam { TeamId = 165, Name = "Borussia Dortmund", CreatedAt = seeded },
                new PopularTeam { TeamId = 85, Name = "Paris Saint Germain", CreatedAt = seeded },
                new PopularTeam { TeamId = 505, Name = "Inter", CreatedAt = seeded },
                new PopularTeam { TeamId = 496, Name = "Juventus", CreatedAt = seeded },
                new PopularTeam { TeamId = 489, Name = "AC Milan", CreatedAt = seeded },
                new PopularTeam { TeamId = 492, Name = "Napoli", CreatedAt = seeded });
        });

        // Redis yokken kullanılan yedek kilit (DistributedLock).
        modelBuilder.Entity<LockEntry>(e =>
        {
            e.ToTable("distributed_locks");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(200);
            e.Property(x => x.Token).HasMaxLength(64).IsConcurrencyToken();
            e.HasIndex(x => x.ExpiresAt);
        });

        // Bekleyen SMS doğrulamaları (PhoneVerificationService): kullanıcı ve amaç başına tek satır; amaç adıyla tutulur.
        modelBuilder.Entity<PhoneVerification>(e =>
        {
            e.ToTable("phone_verifications");
            e.HasKey(x => new { x.UserId, x.Purpose });
            e.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.PhoneHash).HasMaxLength(64);
            e.Property(x => x.PhoneHint).HasMaxLength(32);
            e.Property(x => x.CodeHash).HasMaxLength(64);
            e.HasIndex(x => x.ExpiresAt);
            e.HasOne(x => x.User).WithMany(x => x.PhoneVerifications).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        // E-posta doğrulaması bekleyen kayıtlar (AuthService).
        modelBuilder.Entity<PendingRegistration>(e =>
        {
            e.ToTable("pending_registrations");
            e.HasKey(x => x.Email);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.UserName).HasMaxLength(50);
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.CodeHash).HasMaxLength(128);
            e.HasIndex(x => x.ExpiresAt);
        });

        modelBuilder.Entity<JobRunDetails>(e =>
        {
            e.ToTable("job_run_details");
            e.Property(x => x.Job).HasMaxLength(50);
            e.Property(x => x.TriggeredBy).HasMaxLength(50);
            // Panel her işin son çalışmalarını ister: (iş, başlangıç) sırasıyla okunur.
            e.HasIndex(x => new { x.Job, x.StartedAt });

            e.Property(x => x.Failed).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.FixtureIds).HasDefaultValueSql("'{}'::integer[]");
        });

        // API-Football istek kaydı (ApiFootballRequestLog); panel dönem ve uç noktaya göre okur.
        modelBuilder.Entity<FootballLink>(e =>
        {
            e.ToTable("football_links");
            e.HasKey(x => new { x.Kind, x.BzzoiroId });
            e.Property(x => x.Name).HasMaxLength(150);
            e.Property(x => x.AwayName).HasMaxLength(150);
            e.Property(x => x.Country).HasMaxLength(100);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.Kind, x.CanonicalId }).IsUnique();
            e.HasIndex(x => new { x.Kind, x.ApiFootballId });
        });

        modelBuilder.Entity<ApiFootballRequest>(e =>
        {
            e.ToTable("api_football_requests");
            e.Property(x => x.Source).HasMaxLength(20).HasDefaultValue(ApiFootballRequest.ApiFootball);
            e.Property(x => x.Endpoint).HasMaxLength(50);
            e.Property(x => x.Query).HasMaxLength(300);
            e.Property(x => x.Error).HasMaxLength(300);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<AiUsage>(e =>
        {
            e.ToTable("ai_usages");
            e.Property(x => x.Provider).HasMaxLength(50);
            e.Property(x => x.Model).HasMaxLength(100);
            // Mevcut satırlar tahmin çağrısıdır; migration onları "Forecast" ile doldurur.
            e.Property(x => x.Purpose).HasMaxLength(20).HasDefaultValue(AiUsagePurpose.Forecast);
            e.Property(x => x.EstimatedCostUsd).HasPrecision(12, 6);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.CreatedAt);
        });

        // Tahmin edilen maçların kesin sonucu (isabet takibi); maç başına tek satır.
        modelBuilder.Entity<MatchResult>(e =>
        {
            e.ToTable("match_results");
            e.Property(x => x.Status).HasMaxLength(10);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.FixtureId).IsUnique();
        });

        modelBuilder.Entity<AppSetting>(e =>
        {
            e.ToTable("app_settings");
            e.Property(x => x.Key).HasMaxLength(200).IsRequired();
            e.Property(x => x.Value).IsRequired(); // Şifreli değerler uzun olabilir; uzunluk sınırı yok (text).
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.TargetProject).HasMaxLength(100).IsRequired();
            e.Property(x => x.Environment).HasMaxLength(50).IsRequired();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.Environment, x.TargetProject, x.Key }).IsUnique();
        });

        /*
         * Tüm entity'ler için ortak kurallar; her property'ye ayrı ayrı yazılmasın diye en sonda uygulanır:
         * - Kolon adları snake_case (CreatedAt -> created_at). HasColumnName ile özel ad verilmiş kolonlara dokunulmaz.
         * - DateTime / DateTime? alanları İstanbul saatine çevrilir (DB'de UTC kalır).
         */
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(t => t.GetProperties()))
        {
            if (property.GetColumnName() == property.Name)
                property.SetColumnName(ToSnakeCase(property.Name));

            if (property.ClrType == typeof(DateTime) || property.ClrType == typeof(DateTime?))
                property.SetValueConverter(IstanbulTime);
        }
    }

    private static string ToSnakeCase(string name) =>
        string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c)
            ? "_" + char.ToLowerInvariant(c)
            : char.ToLowerInvariant(c).ToString()));
}