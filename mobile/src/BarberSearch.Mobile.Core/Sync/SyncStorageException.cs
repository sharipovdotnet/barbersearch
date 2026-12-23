namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Хранилище синхронизации недоступно, несовместимо или операция отклонена из-за
/// очистки владельца.
/// </summary>
/// <remarks>
/// В отличие от чтения состояния, сбой записи не проглатывается: движок обязан узнать,
/// что страница не сохранена, и не сдвигать курсор. Текст исключения содержит только
/// техническую причину без payload, ключей и пользовательских данных. Этим же
/// исключением отклоняется страница, пришедшая после удаления состояния владельца:
/// так выход во время запроса не воскрешает данные.
/// </remarks>
public sealed class SyncStorageException : Exception
{
    /// <summary>
    /// Создаёт исключение с технической причиной.
    /// </summary>
    /// <param name="message">Причина без пользовательских данных.</param>
    /// <param name="innerException">Исходная ошибка хранилища, если есть.</param>
    public SyncStorageException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
