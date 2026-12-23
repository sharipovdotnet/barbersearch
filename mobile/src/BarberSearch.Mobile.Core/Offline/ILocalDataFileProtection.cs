namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Платформенная защита файлов локальных баз и их sidecar-файлов.
/// </summary>
/// <remarks>
/// Core не знает про iOS file protection и Android backup-правила, поэтому оставляет
/// платформенный хук. Фабрика вызывает его при каждом открытии базы: сначала переводит базу в
/// WAL, поэтому к моменту вызова <c>-wal</c> и <c>-shm</c> уже существуют, а соединение ещё
/// открыто и sidecar-файлы не удалены. Ошибка хука только журналируется: защита файла не должна
/// ломать открытие офлайн-данных. Реализация должна покрыть саму базу и все существующие
/// sidecar-файлы. По умолчанию хук ничего не делает; iOS и Android подключают свою реализацию
/// в блоках платформы.
/// </remarks>
public interface ILocalDataFileProtection
{
    /// <summary>
    /// Применяет платформенную защиту к базе и её sidecar-файлам (<c>-wal</c>, <c>-shm</c>).
    /// </summary>
    /// <remarks>
    /// К моменту вызова файл базы и его существующие sidecar-файлы уже созданы: фабрика
    /// переводит базу в WAL до вызова хука. Реализация обходит <paramref name="databasePath"/>
    /// и существующие <c>-wal</c>/<c>-shm</c>; отсутствующие файлы пропускаются.
    /// </remarks>
    /// <param name="databasePath">Полный путь к файлу базы.</param>
    /// <param name="ct">Токен отмены.</param>
    Task ProtectAsync(string databasePath, CancellationToken ct = default);
}

/// <summary>
/// Защита файлов по умолчанию: ничего не делает.
/// </summary>
public sealed class NullLocalDataFileProtection : ILocalDataFileProtection
{
    /// <inheritdoc />
    public Task ProtectAsync(string databasePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ct.ThrowIfCancellationRequested();

        return Task.CompletedTask;
    }
}
