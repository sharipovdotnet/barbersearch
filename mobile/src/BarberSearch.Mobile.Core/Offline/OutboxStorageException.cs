namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Хранилище outbox недоступно или несовместимо.
/// </summary>
/// <remarks>
/// В отличие от кэша чтения, сбой записи в очередь не проглатывается: операция не считается
/// поставленной, и экран обязан сказать человеку, что изменение не сохранено. Текст
/// исключения содержит только техническую причину без payload, ключей и пользовательских
/// данных.
/// </remarks>
public sealed class OutboxStorageException : Exception
{
    /// <summary>
    /// Создаёт исключение с технической причиной.
    /// </summary>
    /// <param name="message">Причина без пользовательских данных.</param>
    public OutboxStorageException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Создаёт исключение с технической причиной и внутренней ошибкой.
    /// </summary>
    /// <param name="message">Причина без пользовательских данных.</param>
    /// <param name="innerException">Исходная ошибка хранилища.</param>
    public OutboxStorageException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
