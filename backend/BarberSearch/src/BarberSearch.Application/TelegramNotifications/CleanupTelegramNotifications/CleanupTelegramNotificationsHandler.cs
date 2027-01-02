using BarberSearch.Application.Abstractions;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications.CleanupTelegramNotifications;

/// <summary>
/// Обработчик уборки строк <c>telegram_notifications</c> старше ретенции.
/// </summary>
/// <remarks>
/// Клиентские настройки не удаляются: они хранят привязку чата, а не историю доставки.
/// Возвращаемое число — для счётчика воркера и тестов; поля очереди вне ретенции не нужны.
/// </remarks>
public sealed class CleanupTelegramNotificationsHandler
    : ICommandHandler<CleanupTelegramNotificationsResult, CleanupTelegramNotificationsCommand>
{
    private readonly ITelegramNotificationRepository _notifications;
    private readonly TelegramNotificationsOptions _options;
    private readonly TimeProvider _timeProvider;

    public CleanupTelegramNotificationsHandler(
        ITelegramNotificationRepository notifications,
        TelegramNotificationsOptions options,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _notifications = notifications;
        _options = options;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Удаляет строки, созданные раньше <c>now − RetentionDays</c>.
    /// </summary>
    public async Task<Result<CleanupTelegramNotificationsResult, Failure>> Handle(
        CleanupTelegramNotificationsCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var retentionDays = _options.RetentionDays > 0
            ? _options.RetentionDays
            : TelegramNotificationsOptions.DEFAULT_RETENTION_DAYS;
        var cutoff = _timeProvider.GetUtcNow().AddDays(-retentionDays);

        var deleted = await _notifications.DeleteOlderThanAsync(cutoff, cancellationToken);
        if (deleted.IsFailure)
        {
            return deleted.Error;
        }

        return new CleanupTelegramNotificationsResult(deleted.Value);
    }
}
