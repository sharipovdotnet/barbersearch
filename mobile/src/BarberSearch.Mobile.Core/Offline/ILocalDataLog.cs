namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Событие локальных данных, разрешённое к журналированию.
/// </summary>
/// <remarks>
/// В журнал попадают только имя события, состояние, исход, длительность, размер и количество.
/// Ключ, путь, содержимое базы, идентификаторы пользователя и операций сюда не входят.
/// </remarks>
public enum LocalDataLogEvent
{
    /// <summary>Проверка и подготовка трёх баз перед первым использованием.</summary>
    Prepare,

    /// <summary>Миграция конкретной незашифрованной базы.</summary>
    Migration,

    /// <summary>Отложенный сброс локальных данных.</summary>
    Reset,

    /// <summary>Создание или чтение ключа.</summary>
    Key,

    /// <summary>Вызов платформенной защиты файлов.</summary>
    Protection,
}

/// <summary>
/// Обезличенная запись о работе с локальными данными.
/// </summary>
/// <param name="Event">Событие.</param>
/// <param name="State">Состояние локальных данных, если оно относится к событию.</param>
/// <param name="Outcome">Короткий исход без пользовательских данных.</param>
/// <param name="DurationMs">Длительность операции в миллисекундах.</param>
/// <param name="Bytes">Размер файла или миграции в байтах.</param>
/// <param name="Count">Количество удалённых или перенесённых объектов.</param>
public sealed record LocalDataLogEntry(
    LocalDataLogEvent Event,
    LocalDataState? State = null,
    string? Outcome = null,
    long? DurationMs = null,
    long? Bytes = null,
    int? Count = null);

/// <summary>
/// Приёмник обезличенных событий локальных данных.
/// </summary>
/// <remarks>
/// Core не ссылается на <c>Microsoft.Extensions.Logging</c>: приложение подключает адаптер к
/// своему журналу или к локальной диагностике. Сбой приёмника не влияет на открытие баз.
/// </remarks>
public interface ILocalDataLog
{
    /// <summary>
    /// Записывает событие.
    /// </summary>
    /// <param name="entry">Обезличенное событие.</param>
    void Record(LocalDataLogEntry entry);
}

/// <summary>
/// Приёмник, который ничего не делает.
/// </summary>
public sealed class NullLocalDataLog : ILocalDataLog
{
    /// <summary>
    /// Единственный экземпляр заглушки.
    /// </summary>
    public static NullLocalDataLog Instance { get; } = new();

    /// <inheritdoc />
    public void Record(LocalDataLogEntry entry)
    {
    }
}
