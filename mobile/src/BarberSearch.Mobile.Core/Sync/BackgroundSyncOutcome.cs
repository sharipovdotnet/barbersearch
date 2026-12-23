namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Итог фонового запуска для платформенного воркера.
/// </summary>
/// <remarks>
/// Платформа не должна превращать повторяемые ошибки в тесный retry: они уже учтены
/// собственным backoff'ом движков и периодической работой. Поэтому <see cref="Deferred"/>,
/// <see cref="NoSession"/>, <see cref="Offline"/>, <see cref="PausedForSession"/> и
/// <see cref="Busy"/> считаются успешным завершением работы, а retry запрашивают только
/// <see cref="Failed"/> и <see cref="TimedOut"/>.
/// </remarks>
public enum BackgroundSyncOutcome
{
    /// <summary>Оба движка отработали без оставшихся повторяемых ошибок.</summary>
    Completed,

    /// <summary>Остались повторяемые ошибки или паузы; повтор произойдёт по расписанию движка.</summary>
    Deferred,

    /// <summary>Сессии нет, HTTP не выполнялся.</summary>
    NoSession,

    /// <summary>Сети нет по подсказке платформы.</summary>
    Offline,

    /// <summary>Сессия завершилась или сменился владелец посреди работы.</summary>
    PausedForSession,

    /// <summary>Движок уже занят другим прогоном.</summary>
    Busy,

    /// <summary>Фоновая работа не уложилась в отведённый бюджет.</summary>
    TimedOut,

    /// <summary>Неожиданный сбой, не поддающийся классификации.</summary>
    Failed,
}
