using BarberSearch.Mobile.Core.Offline;
using Foundation;
using Microsoft.Extensions.Logging;

namespace BarberSearch.Mobile.Offline;

/// <summary>
/// iOS-защита файлов локальных баз: file protection и исключение из iCloud backup.
/// </summary>
/// <remarks>
/// <para>
/// Для файла базы и его sidecar-файлов (<c>-wal</c>, <c>-shm</c>, <c>-journal</c>) выставляется
/// <see cref="NSFileProtection.CompleteUntilFirstUserAuthentication"/>: после первой разблокировки
/// устройства данные доступны фоновому воркеру, а до неё — нет. Более слабый уровень
/// <see cref="NSFileProtection.None"/> не используется.
/// </para>
/// <para>
/// Те же файлы и приватный каталог медиа-кэша исключаются из iCloud backup через
/// <see cref="NSUrl.IsExcludedFromBackupKey"/>. Медиа-кэш не шифруется: это публичные
/// изображения, а каталог лежит в <c>Library/Caches</c>; исключение задаётся явно. Пути и имена
/// файлов в журнал не попадают — только количество неудач.
/// </para>
/// <para>
/// Фабрика соединений вызывает метод после открытия/создания базы; ошибки не должны ломать
/// открытие. Штатный <c>SecureStorage</c> MAUI 10.0.110 на iOS хранит элементы Keychain с
/// <c>SecAccessible.AfterFirstUnlock</c>, поэтому ключ локальных баз уже доступен после первой
/// разблокировки; отдельная iOS-реализация <see cref="ILocalDataKeyStore"/> не нужна.
/// </para>
/// </remarks>
public sealed partial class IosLocalDataFileProtection : ILocalDataFileProtection
{
    /// <summary>
    /// Категория журнала платформенной защиты локальных файлов.
    /// </summary>
    private const string Category = "BarberSearch.LocalData.iOS";

    /// <summary>
    /// Суффиксы sidecar-файлов SQLite, которые нужно защищать вместе с базой.
    /// </summary>
    private static readonly string[] SidecarSuffixes =
    [
        "-wal",
        "-shm",
        "-journal",
    ];

    private readonly ILogger _logger;
    private readonly string _mediaCacheDirectory;

    /// <summary>
    /// Создаёт защиту и сразу исключает каталог медиа-кэша из iCloud backup.
    /// </summary>
    /// <param name="loggerFactory">Фабрика журнала приложения.</param>
    public IosLocalDataFileProtection(ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _logger = loggerFactory.CreateLogger(Category);
        _mediaCacheDirectory = Path.Combine(FileSystem.CacheDirectory, "media-cache");

        // Каталог создаётся штатно при первой загрузке медиа; создаём его заранее, чтобы
        // исключение из backup применилось к существующему каталогу, даже если кэш ещё пуст.
        if (!EnsureMediaCacheDirectoryExcluded())
        {
            LogProtectionFailure(_logger, 0, 1);
        }
    }

    /// <inheritdoc />
    public Task ProtectAsync(string databasePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ct.ThrowIfCancellationRequested();

        try
        {
            var failedFiles = 0;
            var failedBackupExclusions = 0;

            foreach (var path in EnumerateTargets(databasePath))
            {
                ct.ThrowIfCancellationRequested();

                if (!TrySetFileProtection(path))
                {
                    failedFiles++;
                }

                if (!TryExcludeFromBackup(path))
                {
                    failedBackupExclusions++;
                }
            }

            if (!EnsureMediaCacheDirectoryExcluded())
            {
                failedBackupExclusions++;
            }

            if (failedFiles > 0 || failedBackupExclusions > 0)
            {
                LogProtectionFailure(_logger, failedFiles, failedBackupExclusions);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            LogProtectionFailure(_logger, 1, 0);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Перечисляет файл базы и его sidecar-файлы.
    /// </summary>
    /// <param name="databasePath">Полный путь к файлу базы.</param>
    /// <returns>Пути, которые нужно защитить.</returns>
    private static IEnumerable<string> EnumerateTargets(string databasePath)
    {
        yield return databasePath;

        foreach (var suffix in SidecarSuffixes)
        {
            yield return databasePath + suffix;
        }
    }

    /// <summary>
    /// Выставляет файлу защиту до первой разблокировки; отсутствующий файл — не ошибка.
    /// </summary>
    /// <param name="path">Путь к файлу.</param>
    /// <returns><c>true</c>, если защита применена или файла нет.</returns>
    private static bool TrySetFileProtection(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return true;
            }

            var attributes = new NSFileAttributes
            {
                ProtectionKey = NSFileProtection.CompleteUntilFirstUserAuthentication,
            };

            return NSFileManager.DefaultManager.SetAttributes(attributes, path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Исключает файл или каталог из iCloud backup; отсутствующий путь — не ошибка.
    /// </summary>
    /// <param name="path">Путь к файлу или каталогу.</param>
    /// <returns><c>true</c>, если исключение применено или пути нет.</returns>
    private static bool TryExcludeFromBackup(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return true;
            }

            using var url = NSUrl.FromFilename(path);
            using var excluded = NSNumber.FromBoolean(true);

            return url.SetResource(NSUrl.IsExcludedFromBackupKey, excluded);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Создаёт приватный каталог медиа-кэша при необходимости и исключает его из backup.
    /// </summary>
    /// <returns><c>true</c>, если каталог исключён.</returns>
    private bool EnsureMediaCacheDirectoryExcluded()
    {
        try
        {
            Directory.CreateDirectory(_mediaCacheDirectory);

            return TryExcludeFromBackup(_mediaCacheDirectory);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Пишет в журнал только количество неудач, без путей и имён файлов.
    /// </summary>
    /// <param name="logger">Логгер категории локальных данных.</param>
    /// <param name="failedFiles">Сколько файлов не удалось защитить.</param>
    /// <param name="failedBackupExclusions">Сколько путей не удалось исключить из backup.</param>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "iOS local data protection failed files={FailedFiles} backupExclusions={FailedBackupExclusions}")]
    private static partial void LogProtectionFailure(
        ILogger logger,
        int failedFiles,
        int failedBackupExclusions);
}
