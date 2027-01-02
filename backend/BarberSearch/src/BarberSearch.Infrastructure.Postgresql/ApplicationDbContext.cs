using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Domain.BarberSalons;
using BarberSearch.Domain.BarberServices;
using BarberSearch.Domain.BarberSpecializations;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.EmailChanges;
using BarberSearch.Domain.EmailOutbox;
using BarberSearch.Domain.EmailVerifications;
using BarberSearch.Domain.FavoriteBarbers;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Notifications;
using BarberSearch.Domain.PasswordResets;
using BarberSearch.Domain.PortfolioPhotos;
using BarberSearch.Domain.Push;
using BarberSearch.Domain.QuickSignIn;
using BarberSearch.Domain.RefreshTokens;
using BarberSearch.Domain.Reviews;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Specializations;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Domain.TimeOffs;
using BarberSearch.Domain.Users;
using BarberSearch.Domain.WorkingSchedules;
using BarberSearch.Infrastructure.Postgresql.Audit;
using BarberSearch.Infrastructure.Postgresql.Sync;
using BarberSearch.Infrastructure.Postgresql.Telegram;
using Microsoft.EntityFrameworkCore;

namespace BarberSearch.Infrastructure.Postgresql;

/// <summary>
/// Контекст базы данных BarberSearch (PostgreSQL).
/// </summary>
/// <remarks>
/// Провайдер подключается снаружи — при регистрации в DI:
/// <c>options.UseNpgsql(connectionString)</c>. Здесь его нет сознательно: строка подключения
/// не должна попадать в код инфраструктуры.
/// Конфигурации таблиц лежат в папке <c>Configurations</c> и подключаются целиком —
/// добавлять новую сущность достаточно вместе с её <c>IEntityTypeConfiguration</c>.
/// </remarks>
public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
        : base(options)
    {
    }

    // Агрегатные корни
    public DbSet<User> Users => Set<User>();
    public DbSet<BarberProfile> BarberProfiles => Set<BarberProfile>();
    public DbSet<Salon> Salons => Set<Salon>();
    public DbSet<HairService> HairServices => Set<HairService>();
    public DbSet<Specialization> Specializations => Set<Specialization>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<BarberRequest> BarberRequests => Set<BarberRequest>();
    public DbSet<SupportRequest> SupportRequests => Set<SupportRequest>();
    public DbSet<SupportMessage> SupportMessages => Set<SupportMessage>();

    // Аутентификация
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    // Подтверждение адреса электронной почты
    public DbSet<EmailVerificationToken> EmailVerificationTokens => Set<EmailVerificationToken>();

    // Сброс забытого пароля
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();

    // Смена адреса электронной почты с подтверждением
    public DbSet<EmailChangeToken> EmailChangeTokens => Set<EmailChangeToken>();

    // Очередь исходящих писем (transactional outbox)
    public DbSet<EmailOutboxMessage> EmailOutbox => Set<EmailOutboxMessage>();

    // Уведомления барберу
    public DbSet<BarberNotification> BarberNotifications => Set<BarberNotification>();
    public DbSet<BarberNotificationSettings> BarberNotificationSettings =>
        Set<BarberNotificationSettings>();

    // Push-напоминания клиенту и токены его устройств
    public DbSet<PushNotification> PushNotifications => Set<PushNotification>();
    public DbSet<PushDeviceToken> PushDeviceTokens => Set<PushDeviceToken>();

    // Telegram-уведомления клиенту и мастеру и настройки клиентского чата
    public DbSet<TelegramNotification> TelegramNotifications => Set<TelegramNotification>();
    public DbSet<ClientTelegramSettings> ClientTelegramSettings => Set<ClientTelegramSettings>();

    // Вход по 4-значному коду: привязки устройств
    public DbSet<QuickSignInDevice> QuickSignInDevices => Set<QuickSignInDevice>();

    // Идемпотентность вебхука Telegram (инфраструктурная таблица)
    public DbSet<TelegramUpdate> TelegramUpdates => Set<TelegramUpdate>();

    // Tombstone-удаления для delta-синхронизации (инфраструктурная таблица)
    public DbSet<SyncTombstone> SyncTombstones => Set<SyncTombstone>();

    // Аудит
    public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();

    // Дочерние сущности агрегатов
    public DbSet<PortfolioPhoto> PortfolioPhotos => Set<PortfolioPhoto>();
    public DbSet<TimeOff> TimeOffs => Set<TimeOff>();
    public DbSet<FavoriteBarber> FavoriteBarbers => Set<FavoriteBarber>();
    public DbSet<BarberSalon> BarberSalons => Set<BarberSalon>();
    public DbSet<WorkingSchedule> WorkingSchedules => Set<WorkingSchedule>();
    public DbSet<SalonWorkingHours> SalonWorkingHours => Set<SalonWorkingHours>();
    public DbSet<ScheduleOverride> ScheduleOverrides => Set<ScheduleOverride>();
    public DbSet<BarberService> BarberServices => Set<BarberService>();
    public DbSet<BarberSpecialization> BarberSpecializations => Set<BarberSpecialization>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // citext нужен имени специализации: уникальность без учёта регистра
        // («Стрижка» / «стрижка» — один и тот же тег справочника).
        modelBuilder.HasPostgresExtension("citext");

        // btree_gist нужен exclusion-ограничению броней: равенство barber_profile_id
        // должно стоять в одном GiST-индексе с пересечением интервалов.
        modelBuilder.HasPostgresExtension("btree_gist");

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
