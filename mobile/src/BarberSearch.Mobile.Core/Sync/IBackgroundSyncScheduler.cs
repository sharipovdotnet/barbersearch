namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Планировщик фоновой синхронизации средствами ОС (WorkManager/BGTaskScheduler).
/// </summary>
/// <remarks>
/// Core не содержит платформенного кода и не запускает воркеры сам: он лишь просит
/// запланировать периодическую или немедленную работу и отменить её при выходе. Реализация
/// по умолчанию — <see cref="NullBackgroundSyncScheduler"/>; платформенные блоки заменяют её
/// своей реализацией через DI. Реализация должна быть потокобезопасной: вызовы приходят и из
/// переднего плана, и из событий сети/сессии.
/// </remarks>
public interface IBackgroundSyncScheduler
{
    /// <summary>
    /// Идемпотентно ставит периодическую фоновую работу.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task EnsurePeriodicAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Просит немедленную/ускоренную фоновую работу.
    /// </summary>
    /// <param name="reason">Почему запрошена работа.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task RequestImmediateAsync(
        BackgroundSyncReason reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отменяет запланированную периодическую и немедленную работу.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task CancelAsync(CancellationToken cancellationToken = default);
}
