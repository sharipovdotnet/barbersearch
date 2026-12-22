namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Что запросило прогон синхронизации.
/// </summary>
/// <remarks>
/// Часть триггеров форсирует проверку: они игнорируют паузу <c>NextAttemptAt</c>. Таймеры
/// экранов и внутренний таймер приложения паузу уважают, чтобы не долбить сервер чаще
/// расписания повторов.
/// </remarks>
public enum OutboxSyncTrigger
{
    /// <summary>Старт приложения.</summary>
    AppStart,

    /// <summary>Возврат приложения на экран.</summary>
    AppResume,

    /// <summary>Появилась сеть.</summary>
    ConnectivityChanged,

    /// <summary>Постановка новой операции.</summary>
    Enqueue,

    /// <summary>Ручной повтор или удаление.</summary>
    ManualRetry,

    /// <summary>Обновление жестом pull-to-refresh.</summary>
    PullToRefresh,

    /// <summary>Таймер экрана.</summary>
    ScreenTimer,

    /// <summary>Внутренний таймер приложения на переднем плане.</summary>
    BackgroundTimer,
}
