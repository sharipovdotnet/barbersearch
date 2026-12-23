namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Что запросило прогон delta-синхронизации.
/// </summary>
/// <remarks>
/// Триггер нужен для диагностики и будущего решения о паузах; он не является частью
/// серверного контракта. Фоновый раннер использует <see cref="Background"/>, координатор
/// переднего плана — остальные значения.
/// </remarks>
public enum DeltaSyncTrigger
{
    /// <summary>Старт приложения.</summary>
    AppStart,

    /// <summary>Возврат приложения на экран.</summary>
    AppResume,

    /// <summary>Появилась сеть.</summary>
    ConnectivityChanged,

    /// <summary>Outbox завершил операцию и поднял событие <c>Completed</c>.</summary>
    OutboxCompleted,

    /// <summary>Внутренний таймер приложения на переднем плане.</summary>
    ForegroundTimer,

    /// <summary>Пользователь разрешил конфликт outbox.</summary>
    ConflictResolved,

    /// <summary>Фоновый запуск средствами ОС.</summary>
    Background,

    /// <summary>Явный ручной запрос.</summary>
    Manual,
}
