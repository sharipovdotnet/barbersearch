namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Пути трёх локальных баз в приватной папке приложения.
/// </summary>
/// <remarks>
/// Имена файлов — часть дискового контракта: старые сборки этапов 1–3 уже создали
/// <c>offline-cache.db</c>, <c>offline-outbox.db</c> и <c>offline-sync.db</c>, и миграция должна
/// найти именно их. Один экземпляр путей передаётся и фабрике, и провайдеру ключа, и сбросу,
/// чтобы проверка существования базы и её открытие смотрели на один и тот же каталог.
/// </remarks>
public sealed class LocalDataPaths
{
    /// <summary>
    /// Создаёт пути в заданном каталоге.
    /// </summary>
    /// <param name="directory">Приватный каталог данных приложения.</param>
    /// <exception cref="ArgumentException">Каталог пуст или состоит из пробелов.</exception>
    public LocalDataPaths(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        Directory = directory;
        Cache = Path.Combine(directory, "offline-cache.db");
        Outbox = Path.Combine(directory, "offline-outbox.db");
        Sync = Path.Combine(directory, "offline-sync.db");
    }

    /// <summary>
    /// Каталог, в котором лежат базы.
    /// </summary>
    public string Directory { get; }

    /// <summary>
    /// Путь базы кэша чтения.
    /// </summary>
    public string Cache { get; }

    /// <summary>
    /// Путь базы очереди исходящих операций.
    /// </summary>
    public string Outbox { get; }

    /// <summary>
    /// Путь базы канонического слоя синхронизации.
    /// </summary>
    public string Sync { get; }

    /// <summary>
    /// Все три базы в порядке, в котором их готовит фабрика.
    /// </summary>
    public static IReadOnlyList<LocalDatabase> Databases { get; } =
    [
        LocalDatabase.Cache,
        LocalDatabase.Outbox,
        LocalDatabase.Sync,
    ];

    /// <summary>
    /// Возвращает путь выбранной базы.
    /// </summary>
    /// <param name="database">База.</param>
    /// <returns>Полный путь к файлу.</returns>
    /// <exception cref="ArgumentOutOfRangeException">База не из перечисления.</exception>
    public string For(LocalDatabase database) => database switch
    {
        LocalDatabase.Cache => Cache,
        LocalDatabase.Outbox => Outbox,
        LocalDatabase.Sync => Sync,
        _ => throw new ArgumentOutOfRangeException(
            nameof(database),
            database,
            "Неизвестная локальная база."),
    };
}
