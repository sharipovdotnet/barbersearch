namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Что произошло с попыткой поставить операцию в очередь.
/// </summary>
public enum OutboxOperationOutcome
{
    /// <summary>Операция сохранена (или найдена уже сохранённая с тем же ключом).</summary>
    Enqueued = 0,

    /// <summary>Нет сессии: писать в очередь не от кого.</summary>
    NoSession = 1,

    /// <summary>Хранилище недоступно: операция не считается поставленной.</summary>
    StorageUnavailable = 2,
}
