namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальные данные недоступны: ключа нет, ключ не подходит, файлы повреждены или хранилище
/// недоступно.
/// </summary>
/// <remarks>
/// Исключение несёт состояние, которое нужно показать пользователю. Оно не содержит ключа,
/// пути и содержимого базы: текст рассчитан на журнал и диагностику без PII. Хранилища-
/// потребители по-прежнему превращают его в своё обычное поведение (пустое чтение или
/// ошибку записи), а фон — в <c>StorageUnavailable</c>.
/// </remarks>
public sealed class LocalDataUnavailableException : Exception
{
    /// <summary>
    /// Создаёт исключение с состоянием недоступности.
    /// </summary>
    /// <param name="state">Состояние, объясняющее причину.</param>
    /// <param name="message">Краткое описание без данных пользователя.</param>
    public LocalDataUnavailableException(LocalDataState state, string message)
        : base(message)
    {
        State = state;
    }

    /// <summary>
    /// Создаёт исключение с состоянием недоступности и исходной причиной.
    /// </summary>
    /// <param name="state">Состояние, объясняющее причину.</param>
    /// <param name="message">Краткое описание без данных пользователя.</param>
    /// <param name="innerException">Исходная ошибка платформы или SQLite.</param>
    public LocalDataUnavailableException(
        LocalDataState state,
        string message,
        Exception innerException)
        : base(message, innerException)
    {
        State = state;
    }

    /// <summary>
    /// Состояние локальных данных, в котором произошёл сбой.
    /// </summary>
    public LocalDataState State { get; }
}
