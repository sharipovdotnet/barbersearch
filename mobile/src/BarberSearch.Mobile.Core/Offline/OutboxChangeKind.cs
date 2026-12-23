namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Что случилось с очередью — по этому экран пересчитывает неподтверждённое состояние.
/// </summary>
public enum OutboxChangeKind
{
    /// <summary>Операция поставлена в очередь или слита с ожидающей.</summary>
    Enqueued,

    /// <summary>Ожидающая или неуспешная операция возвращена в <c>Pending</c> вручную.</summary>
    Retrying,

    /// <summary>Операция удалена пользователем или очисткой владельца.</summary>
    Deleted,

    /// <summary>Сервер подтвердил операцию; строка удалена.</summary>
    Completed,

    /// <summary>Операция получила окончательный отказ.</summary>
    Failed,

    /// <summary>
    /// Операция переведена в <c>Conflict</c>: человек должен выбрать серверное или своё.
    /// </summary>
    Conflict,
}
