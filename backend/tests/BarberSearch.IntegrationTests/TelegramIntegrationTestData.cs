using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Domain.TelegramNotifications;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Web.Telegram;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Сидирование и чтение Telegram-настроек и очереди через реальный
/// <see cref="ApplicationDbContext"/>, а также ожидание стартового тика Telegram-воркера.
/// </summary>
/// <remarks>
/// <c>TestApp.cs</c> — чужой staged-файл и не ждёт Telegram-воркер, поэтому новый helper
/// сам дожидается <see cref="TelegramDispatchService.InitialTickCompleted"/>: иначе
/// стартовый тик мог бы гоняться со строками, которые тест сидит сразу после старта хоста.
/// </remarks>
internal sealed class TelegramIntegrationTestData
{
    private readonly TestApp _app;

    public TelegramIntegrationTestData(TestApp app)
    {
        ArgumentNullException.ThrowIfNull(app);

        _app = app;
    }

    /// <summary>
    /// Ждёт первый тик Telegram-воркера, запущенный при старте хоста.
    /// </summary>
    public async Task WaitForStartupAsync()
    {
        var worker = _app.Services.GetRequiredService<TelegramDispatchService>();

        await worker.InitialTickCompleted.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Прогоняет один тик Telegram-воркера без ожидания таймера.
    /// </summary>
    public async Task<TelegramTickResult> RunTickAsync()
    {
        var worker = _app.Services.GetRequiredService<TelegramDispatchService>();

        return await worker.RunTickAsync(CancellationToken.None);
    }

    /// <summary>
    /// Создаёт настройки клиентского Telegram-канала; с <paramref name="chatId"/> сразу
    /// привязывает чат.
    /// </summary>
    public async Task SeedClientSettingsAsync(Guid userId, long? chatId = null)
    {
        var settings = Require(ClientTelegramSettings.CreateDefault(userId));

        if (chatId is { } linkedChatId)
        {
            Require(settings.LinkTelegram(linkedChatId, DateTimeOffset.UtcNow));
        }

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        db.ClientTelegramSettings.Add(settings);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Создаёт настройки клиента с выданным кодом привязки (без привязанного чата).
    /// </summary>
    public async Task SeedClientLinkCodeAsync(
        Guid userId,
        string code,
        DateTimeOffset expiresAt)
    {
        var settings = Require(ClientTelegramSettings.CreateDefault(userId));
        Require(settings.IssueTelegramCode(TelegramClientLinkCode.Hash(code), expiresAt));

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        db.ClientTelegramSettings.Add(settings);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Читает настройки клиента без кэша контекста.
    /// </summary>
    public async Task<ClientTelegramSettings?> FindClientSettingsAsync(Guid userId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.ClientTelegramSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(settings => settings.UserId == userId);
    }

    /// <summary>
    /// Добавляет строку очереди напрямую доменной фабрикой.
    /// </summary>
    public async Task AddNotificationAsync(TelegramNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        db.TelegramNotifications.Add(notification);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Все уведомления пользователя в порядке создания.
    /// </summary>
    public async Task<IReadOnlyList<TelegramNotification>> GetNotificationsAsync(Guid userId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.TelegramNotifications
            .AsNoTracking()
            .Where(notification => notification.UserId == userId)
            .OrderBy(notification => notification.CreatedAt)
            .ThenBy(notification => notification.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Все строки очереди: нужно сценариям, где получателя нет или проверяется «ни одной строки».
    /// </summary>
    public async Task<IReadOnlyList<TelegramNotification>> GetAllNotificationsAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.TelegramNotifications
            .AsNoTracking()
            .OrderBy(notification => notification.CreatedAt)
            .ThenBy(notification => notification.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Сдвигает <c>created_at</c> строки очереди — для проверки ретенции и уборки.
    /// </summary>
    public async Task SetNotificationCreatedAtAsync(Guid notificationId, DateTimeOffset createdAt)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE telegram_notifications
            SET created_at = {createdAt}, updated_at = {createdAt}
            WHERE id = {notificationId}
            """);
    }

    private static T Require<T>(Result<T, Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }

        return result.Value;
    }

    private static void Require(UnitResult<Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }
    }
}
