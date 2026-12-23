using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Единственный владелец ключа и путей трёх локальных баз: проверяет, мигрирует и открывает
/// их через SQLCipher.
/// </summary>
/// <remarks>
/// <para>
/// Подготовка выполняется один раз на процесс и single-flight: все три файла проверяются
/// (незашифрованные мигрируют через <c>sqlcipher_export</c> с проверкой
/// <c>integrity_check</c>), и только после этого любое хранилище получает первое соединение.
/// Ключ применяется <c>PRAGMA key</c> до любого другого SQL, затем соединение проверяется
/// чтением <c>sqlite_master</c>.
/// </para>
/// <para>
/// При любой неизвестной ситуации фабрика закрывается (fail-closed): ключ не подходит, файл
/// повреждён или хранилище недоступно — состояние объясняет причину, а незашифрованная база не
/// создаётся и не открывается. Исходный файл при неудачной миграции остаётся на месте;
/// следующий вызов повторяет попытку. Временный <c>*.migrating</c> базой не считается и
/// удаляется перед новой попыткой.
/// </para>
/// <para>
/// Перед возвратом соединения фабрика переводит базу в режим WAL и только потом вызывает
/// платформенную защиту файлов: <c>-wal</c> и <c>-shm</c> должны существовать в момент хука,
/// иначе iOS file protection и исключение из backup не применятся к новым sidecar-файлам.
/// SQLite может удалять sidecar-файлы при закрытии последнего соединения, поэтому WAL и защита
/// повторяются при каждом <see cref="OpenAsync"/>, а не только при подготовке. Повторный
/// <c>PRAGMA journal_mode = WAL</c> в самих хранилищах идемпотентен и ничего не ломает.
/// </para>
/// <para>
/// Журнал получает только обезличенные события: состояние, исход, длительность и размеры. Ключ
/// и путь в него не попадают.
/// </para>
/// </remarks>
public sealed class SqliteConnectionFactory : ISqliteConnectionFactory, IDisposable
{
    private const string BusyTimeoutSql = "PRAGMA busy_timeout = 5000;";

    private readonly LocalDataPaths _paths;
    private readonly LocalDatabaseKeyProvider _keyProvider;
    private readonly LocalDataResetService? _resetService;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalDataFileProtection _fileProtection;
    private readonly ILocalDataLog? _log;
    private readonly IOfflineDiagnostics? _diagnostics;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private volatile LocalDataState _state = LocalDataState.Migrating;
    private LocalDatabaseKey? _key;

    /// <summary>
    /// Создаёт фабрику соединений.
    /// </summary>
    /// <param name="paths">Пути трёх баз.</param>
    /// <param name="keyProvider">Провайдер ключа.</param>
    /// <param name="timeProvider">Часы для длительности операций.</param>
    /// <param name="resetService">Отложенный сброс; без него флаг сброса не проверяется.</param>
    /// <param name="fileProtection">Платформенная защита файлов; по умолчанию no-op.</param>
    /// <param name="log">Обезличенный журнал; может отсутствовать.</param>
    /// <param name="diagnostics">Обезличенный приёмник событий подготовки; может отсутствовать.</param>
    public SqliteConnectionFactory(
        LocalDataPaths paths,
        LocalDatabaseKeyProvider keyProvider,
        TimeProvider timeProvider,
        LocalDataResetService? resetService = null,
        ILocalDataFileProtection? fileProtection = null,
        ILocalDataLog? log = null,
        IOfflineDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(keyProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _paths = paths;
        _keyProvider = keyProvider;
        _timeProvider = timeProvider;
        _resetService = resetService;
        _fileProtection = fileProtection ?? new NullLocalDataFileProtection();
        _log = log;
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Тестовый конструктор: временный каталог и заранее заданный ключ.
    /// </summary>
    /// <param name="directory">Каталог, в котором лежат три базы.</param>
    /// <param name="testKey">Ключ, который будет возвращать хранилище ключа.</param>
    /// <param name="timeProvider">Часы.</param>
    /// <param name="log">Обезличенный журнал; может отсутствовать.</param>
    /// <param name="fileProtection">Защита файлов; может отсутствовать.</param>
    /// <param name="diagnostics">Обезличенный приёмник событий подготовки; может отсутствовать.</param>
    /// <remarks>
    /// Нужен тестам хранилищ: они не должны трогать <c>SecureStorage</c> и настоящие данные
    /// устройства. Ключ при этом проходят по тому же пути проверки и применяется к базе, поэтому
    /// тесты работают с настоящим шифрованием, а не с его упрощённой копией.
    /// </remarks>
    public SqliteConnectionFactory(
        string directory,
        LocalDatabaseKey testKey,
        TimeProvider timeProvider,
        ILocalDataLog? log = null,
        ILocalDataFileProtection? fileProtection = null,
        IOfflineDiagnostics? diagnostics = null)
        : this(
            new LocalDataPaths(directory),
            CreateTestKeyProvider(directory, testKey, log),
            timeProvider,
            resetService: null,
            fileProtection,
            log,
            diagnostics)
    {
    }

    /// <summary>
    /// Текущее состояние локальных данных.
    /// </summary>
    public LocalDataState State => _state;

    /// <summary>
    /// Освобождает семафор подготовки.
    /// </summary>
    /// <remarks>
    /// Фабрика — singleton приложения; метод нужен контейнеру и тестам.
    /// </remarks>
    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// Проверяет и при необходимости мигрирует все три базы.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Состояние после подготовки.</returns>
    /// <remarks>
    /// Два одновременных вызова выполняют подготовку один раз: второй ждёт первого. Если
    /// подготовка не удалась, состояние не становится <see cref="LocalDataState.Ready"/>, и
    /// следующий вызов повторит проверку — исходные файлы к этому моменту не потеряны.
    /// </remarks>
    public async Task<LocalDataState> EnsureReadyAsync(CancellationToken ct = default)
    {
        if (_state == LocalDataState.Ready)
        {
            return LocalDataState.Ready;
        }

        ct.ThrowIfCancellationRequested();

        await _gate.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            if (_state == LocalDataState.Ready)
            {
                return LocalDataState.Ready;
            }

            return await PrepareCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<SqliteConnection> OpenAsync(
        LocalDatabase database,
        CancellationToken ct = default)
    {
        if (!Enum.IsDefined(database))
        {
            throw new ArgumentOutOfRangeException(
                nameof(database),
                database,
                "Неизвестная локальная база.");
        }

        ct.ThrowIfCancellationRequested();

        var state = await EnsureReadyAsync(ct).ConfigureAwait(false);

        if (state != LocalDataState.Ready)
        {
            throw new LocalDataUnavailableException(state, Describe(state));
        }

        var key = _key;

        if (key is null)
        {
            _state = LocalDataState.StorageUnavailable;

            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                Describe(LocalDataState.StorageUnavailable));
        }

        var path = _paths.For(database);
        SqliteConnection connection;

        try
        {
            connection = await OpenKeyedAsync(path, key, ct, ensureWal: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (LocalDataUnavailableException exception)
        {
            _state = exception.State;

            throw;
        }
        catch (Exception exception)
        {
            _state = LocalDataState.StorageUnavailable;

            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                Describe(LocalDataState.StorageUnavailable),
                exception);
        }

        await ProtectAsync(path, ct).ConfigureAwait(false);

        return connection;
    }

    /// <summary>
    /// Выполняет проверку сброса, ключа, провайдера SQLCipher и всех трёх баз.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Итоговое состояние.</returns>
    private async Task<LocalDataState> PrepareCoreAsync(CancellationToken ct)
    {
        _state = LocalDataState.Migrating;
        var started = _timeProvider.GetTimestamp();
        Log(LocalDataLogEvent.Prepare, LocalDataState.Migrating, "started");

        if (_resetService is not null)
        {
            bool pending;

            try
            {
                pending = await _resetService.IsPendingAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return FailPrepare(
                    LocalDataState.StorageUnavailable,
                    "resetFlagUnavailable",
                    started);
            }

            if (pending)
            {
                _state = LocalDataState.ResetPending;

                bool applied;

                try
                {
                    applied = await _resetService.ApplyPendingAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    applied = false;
                }

                if (!applied)
                {
                    return FailPrepare(
                        LocalDataState.ResetPending,
                        "resetPending",
                        started);
                }

                _state = LocalDataState.Migrating;
            }
        }

        try
        {
            SqlCipherInitializer.EnsureInitialized();
        }
        catch (Exception exception)
        {
            return FailPrepare(
                LocalDataState.StorageUnavailable,
                "providerUnavailable",
                started,
                exception);
        }

        LocalDatabaseKeyResolution resolution;

        try
        {
            if (!await IsCipherAvailableAsync(ct).ConfigureAwait(false))
            {
                return FailPrepare(
                    LocalDataState.StorageUnavailable,
                    "cipherMissing",
                    started);
            }

            resolution = await _keyProvider.ResolveAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return FailPrepare(
                LocalDataState.StorageUnavailable,
                "keyUnavailable",
                started,
                exception);
        }

        if (resolution.State != LocalDataState.Ready || resolution.Key is null)
        {
            _key = null;

            return FailPrepare(resolution.State, "key", started);
        }

        _key = resolution.Key;

        try
        {
            foreach (var database in LocalDataPaths.Databases)
            {
                await PrepareDatabaseAsync(database, resolution.Key, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (LocalDataUnavailableException exception)
        {
            _key = null;

            return FailPrepare(exception.State, "database", started, exception);
        }
        catch (Exception exception)
        {
            _key = null;

            return FailPrepare(
                LocalDataState.StorageUnavailable,
                "database",
                started,
                exception);
        }

        foreach (var database in LocalDataPaths.Databases)
        {
            await ProtectAsync(_paths.For(database), ct).ConfigureAwait(false);
        }

        _state = LocalDataState.Ready;
        Log(
            LocalDataLogEvent.Prepare,
            LocalDataState.Ready,
            "succeeded",
            ElapsedMs(started));

        return LocalDataState.Ready;
    }

    /// <summary>
    /// Готовит одну базу: удаляет временный файл, классифицирует и мигрирует либо проверяет.
    /// </summary>
    /// <param name="database">База.</param>
    /// <param name="key">Ключ.</param>
    /// <param name="ct">Токен отмены.</param>
    private async Task PrepareDatabaseAsync(
        LocalDatabase database,
        LocalDatabaseKey key,
        CancellationToken ct)
    {
        var path = _paths.For(database);
        var temporaryPath = TemporaryPath(path);

        DeleteTemporaryFiles(temporaryPath);

        var kind = LocalDataFileInspector.Classify(path);

        switch (kind)
        {
            case LocalDataFileKind.Missing:
                // Новая база: рядом не должно остаться WAL/SHM от удалённого или пустого файла,
                // иначе первое открытие применит чужие страницы журнала.
                DeleteOptionalFile(path + "-wal");
                DeleteOptionalFile(path + "-shm");
                DeleteOptionalFile(path + "-journal");

                return;

            case LocalDataFileKind.Plaintext:
                await MigratePlaintextAsync(path, temporaryPath, key, ct)
                    .ConfigureAwait(false);

                return;

            case LocalDataFileKind.Encrypted:
                await VerifyEncryptedAsync(path, key, ct).ConfigureAwait(false);

                return;

            default:
                throw new LocalDataUnavailableException(
                    LocalDataState.StorageUnavailable,
                    "Неизвестный вид файла локальной базы.");
        }
    }

    /// <summary>
    /// Мигрирует незашифрованную базу во временный файл и атомарно заменяет оригинал.
    /// </summary>
    /// <param name="path">Путь оригинала.</param>
    /// <param name="temporaryPath">Путь временного файла <c>*.migrating</c>.</param>
    /// <param name="key">Ключ.</param>
    /// <param name="ct">Токен отмены.</param>
    private async Task MigratePlaintextAsync(
        string path,
        string temporaryPath,
        LocalDatabaseKey key,
        CancellationToken ct)
    {
        var started = _timeProvider.GetTimestamp();
        long bytes = 0;

        try
        {
            // 1. Данные из WAL переносятся в основной файл; только после этого можно
            //    проверять и заменять оригинал.
            await CheckpointAsync(path, ct).ConfigureAwait(false);

            // 2. Экспорт в зашифрованный временный файл. Оригинал всё время остаётся на месте.
            await ExportToEncryptedAsync(path, temporaryPath, key, ct).ConfigureAwait(false);

            // 3. Проверка зашифрованного файла до замены оригинала.
            await VerifyIntegrityAsync(temporaryPath, key, ct).ConfigureAwait(false);

            bytes = new FileInfo(temporaryPath).Length;

            // 4. Старые sidecar-файлы относятся к незашифрованной базе и после замены
            //    применились бы к новому файлу. Их удаляем до атомарной замены.
            DeleteRequiredFile(path + "-wal");
            DeleteRequiredFile(path + "-shm");
            DeleteRequiredFile(path + "-journal");

            // 5. Один rename в том же каталоге: читатель видит либо старую, либо новую базу.
            File.Move(temporaryPath, path, overwrite: true);

            // 6. Временные sidecar-файлы после rename уже не нужны.
            DeleteOptionalFile(temporaryPath + "-wal");
            DeleteOptionalFile(temporaryPath + "-shm");
            DeleteOptionalFile(temporaryPath + "-journal");

            Log(
                LocalDataLogEvent.Migration,
                LocalDataState.Ready,
                "succeeded",
                ElapsedMs(started),
                bytes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            DeleteTemporaryFilesQuietly(temporaryPath);

            throw;
        }
        catch (LocalDataUnavailableException exception)
        {
            DeleteTemporaryFilesQuietly(temporaryPath);
            Log(
                LocalDataLogEvent.Migration,
                exception.State,
                "failed",
                ElapsedMs(started),
                bytes);

            throw;
        }
        catch (SqliteException exception)
        {
            DeleteTemporaryFilesQuietly(temporaryPath);

            var state = ClassifySqliteFailure(exception);

            Log(
                LocalDataLogEvent.Migration,
                state,
                "failed",
                ElapsedMs(started),
                bytes);

            throw new LocalDataUnavailableException(
                state,
                "Не удалось перенести локальную базу в зашифрованный вид.",
                exception);
        }
        catch (Exception exception)
        {
            DeleteTemporaryFilesQuietly(temporaryPath);
            Log(
                LocalDataLogEvent.Migration,
                LocalDataState.StorageUnavailable,
                "failed",
                ElapsedMs(started),
                bytes);

            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось перенести локальную базу в зашифрованный вид.",
                exception);
        }
    }

    /// <summary>
    /// Выполняет <c>PRAGMA wal_checkpoint(TRUNCATE)</c> на незашифрованной базе.
    /// </summary>
    /// <param name="path">Путь базы.</param>
    /// <param name="ct">Токен отмены.</param>
    private static async Task CheckpointAsync(string path, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(ConnectionString(path));
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Экспортирует незашифрованную базу в зашифрованный временный файл.
    /// </summary>
    /// <param name="path">Путь оригинала.</param>
    /// <param name="temporaryPath">Путь временного файла.</param>
    /// <param name="key">Ключ.</param>
    /// <param name="ct">Токен отмены.</param>
    private static async Task ExportToEncryptedAsync(
        string path,
        string temporaryPath,
        LocalDatabaseKey key,
        CancellationToken ct)
    {
        await using var connection = new SqliteConnection(ConnectionString(path));
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using (var attach = connection.CreateCommand())
        {
            // Ключ — raw hex в строковом литерале SQLCipher; путь передаётся параметром, чтобы
            // кавычки в имени каталога не превращались в SQL.
            attach.CommandText =
                $"ATTACH DATABASE $path AS migrated KEY \"x'{key.RawKeyHex}'\";";
            attach.Parameters.AddWithValue("$path", temporaryPath);
            await attach.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var export = connection.CreateCommand())
        {
            export.CommandText = "SELECT sqlcipher_export('migrated');";
            await export.ExecuteScalarAsync(ct).ConfigureAwait(false);
        }

        await using (var detach = connection.CreateCommand())
        {
            detach.CommandText = "DETACH DATABASE migrated;";
            await detach.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Проверяет целостность зашифрованной базы.
    /// </summary>
    /// <param name="path">Путь базы.</param>
    /// <param name="key">Ключ.</param>
    /// <param name="ct">Токен отмены.</param>
    private static async Task VerifyIntegrityAsync(
        string path,
        LocalDatabaseKey key,
        CancellationToken ct)
    {
        await using var connection = await OpenKeyedAsync(path, key, ct).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";

        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var text = Convert.ToString(result, CultureInfo.InvariantCulture);

        if (!string.Equals(text, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Проверка целостности локальной базы не прошла.");
        }
    }

    /// <summary>
    /// Открывает и проверяет существующую зашифрованную базу.
    /// </summary>
    /// <param name="path">Путь базы.</param>
    /// <param name="key">Ключ.</param>
    /// <param name="ct">Токен отмены.</param>
    private static async Task VerifyEncryptedAsync(
        string path,
        LocalDatabaseKey key,
        CancellationToken ct)
    {
        await using var connection = await OpenKeyedAsync(path, key, ct).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA integrity_check;";

        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var text = Convert.ToString(result, CultureInfo.InvariantCulture);

        if (!string.Equals(text, "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Локальная база повреждена.");
        }
    }

    /// <summary>
    /// Открывает соединение с базой, применяет ключ и проверяет доступ к <c>sqlite_master</c>.
    /// </summary>
    /// <param name="path">Путь базы.</param>
    /// <param name="key">Ключ.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <param name="ensureWal">
    /// Перевести базу в WAL до возврата соединения: нужно, чтобы <c>-wal</c>/<c>-shm</c>
    /// существовали до вызова платформенной защиты файлов.
    /// </param>
    /// <returns>Открытое соединение.</returns>
    /// <exception cref="LocalDataUnavailableException">
    /// Ключ не подходит или файл недоступен/повреждён.
    /// </exception>
    private static async Task<SqliteConnection> OpenKeyedAsync(
        string path,
        LocalDatabaseKey key,
        CancellationToken ct,
        bool ensureWal = false)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var connection = new SqliteConnection(ConnectionString(path));

            try
            {
                await connection.OpenAsync(ct).ConfigureAwait(false);

                // Ключ — до любого другого SQL: иначе SQLCipher успел бы прочитать заголовок
                // как незашифрованный и база открылась бы не с тем ключом.
                await using (var keyCommand = connection.CreateCommand())
                {
                    keyCommand.CommandText = $"PRAGMA key = \"x'{key.RawKeyHex}'\";";
                    await keyCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using (var verify = connection.CreateCommand())
                {
                    verify.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
                    await verify.ExecuteScalarAsync(ct).ConfigureAwait(false);
                }

                await using (var busy = connection.CreateCommand())
                {
                    busy.CommandText = BusyTimeoutSql;
                    await busy.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                if (ensureWal)
                {
                    await EnableWriteAheadLogAsync(connection, ct).ConfigureAwait(false);
                }

                return connection;
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);

                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (LocalDataUnavailableException)
        {
            throw;
        }
        catch (SqliteException exception)
        {
            throw new LocalDataUnavailableException(
                ClassifySqliteFailure(exception),
                "Не удалось открыть локальную базу.",
                exception);
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось открыть локальную базу.",
                exception);
        }
    }

    /// <summary>
    /// Переводит открытую базу в WAL и убеждается, что режим действительно применился.
    /// </summary>
    /// <param name="connection">Открытое соединение с применённым ключом.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <remarks>
    /// WAL включается до платформенной защиты: при режиме DELETE файл <c>-journal</c>
    /// создаётся и удаляется на каждой записи уже после хука, а при WAL sidecar-файлы создаются
    /// заранее и остаются открытыми вместе с соединением, поэтому хук видит и защищает их.
    /// Режим проверяется по результату PRAGMA: если переключение не произошло, соединение не
    /// отдаётся, чтобы не оставить незащищённые sidecar-файлы.
    /// </remarks>
    private static async Task EnableWriteAheadLogAsync(
        SqliteConnection connection,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode = WAL;";

        var mode = Convert.ToString(
            await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось включить WAL для локальной базы.");
        }

        // Переключение режима само по себе может не создать файлы WAL/SHM: SQLite откладывает
        // их до первого открытия WAL-индекса. Чтение после переключения заставляет открыть
        // индекс и создать sidecar-файлы до платформенной защиты.
        using var read = connection.CreateCommand();
        read.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
        await read.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Проверяет, что рантайм действительно является SQLCipher.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns><c>true</c>, если <c>PRAGMA cipher_version</c> непуст.</returns>
    private static async Task<bool> IsCipherAvailableAsync(CancellationToken ct)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = ":memory:",
            Mode = SqliteOpenMode.Memory,
            Pooling = false,
        }.ToString());

        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA cipher_version;";

        var version = Convert.ToString(
            await command.ExecuteScalarAsync(ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        return !string.IsNullOrWhiteSpace(version);
    }

    /// <summary>
    /// Применяет платформенную защиту файлов; ошибка только журналируется.
    /// </summary>
    /// <param name="path">Путь базы.</param>
    /// <param name="ct">Токен отмены.</param>
    private async Task ProtectAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            await _fileProtection.ProtectAsync(path, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Log(LocalDataLogEvent.Protection, _state, "failed");
        }
    }

    /// <summary>
    /// Записывает итог неудачной подготовки и возвращает состояние.
    /// </summary>
    /// <param name="state">Состояние.</param>
    /// <param name="outcome">Короткий исход.</param>
    /// <param name="started">Точка начала подготовки.</param>
    /// <param name="exception">Исходная ошибка, если была.</param>
    /// <returns>Состояние недоступности.</returns>
    private LocalDataState FailPrepare(
        LocalDataState state,
        string outcome,
        long started,
        Exception? exception = null)
    {
        _key = null;
        _state = state;
        Log(
            LocalDataLogEvent.Prepare,
            state,
            exception is null ? outcome : outcome + ":exception",
            ElapsedMs(started));

        return state;
    }

    /// <summary>
    /// Получает путь временного файла миграции в том же каталоге.
    /// </summary>
    /// <param name="path">Путь базы.</param>
    /// <returns>Путь <c>*.migrating</c>.</returns>
    private static string TemporaryPath(string path) => path + ".migrating";

    /// <summary>
    /// Создаёт провайдер ключа с заранее заданным тестовым ключом.
    /// </summary>
    /// <param name="directory">Каталог баз.</param>
    /// <param name="testKey">Тестовый ключ.</param>
    /// <param name="log">Журнал; может отсутствовать.</param>
    /// <returns>Провайдер, который всегда видит заданный ключ.</returns>
    private static LocalDatabaseKeyProvider CreateTestKeyProvider(
        string directory,
        LocalDatabaseKey testKey,
        ILocalDataLog? log)
    {
        ArgumentNullException.ThrowIfNull(testKey);

        return new LocalDatabaseKeyProvider(
            new LocalDataPaths(directory),
            new InMemoryLocalDataKeyStore(testKey.KeyBase64),
            log);
    }

    /// <summary>
    /// Удаляет временный файл и его sidecar-файлы; ошибка удаления — недоступность хранилища.
    /// </summary>
    /// <param name="temporaryPath">Путь временного файла.</param>
    private static void DeleteTemporaryFiles(string temporaryPath)
    {
        try
        {
            DeleteOptionalFile(temporaryPath);
            DeleteOptionalFile(temporaryPath + "-wal");
            DeleteOptionalFile(temporaryPath + "-shm");
            DeleteOptionalFile(temporaryPath + "-journal");
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось удалить временный файл локальной базы.",
                exception);
        }
    }

    /// <summary>
    /// Удаляет временные файлы, не бросая исключений.
    /// </summary>
    /// <param name="temporaryPath">Путь временного файла.</param>
    private static void DeleteTemporaryFilesQuietly(string temporaryPath)
    {
        try
        {
            DeleteTemporaryFiles(temporaryPath);
        }
        catch (Exception)
        {
            // Уборка после сбоя не должна подменять исходную ошибку миграции.
        }
    }

    /// <summary>
    /// Удаляет файл, если он существует; ошибку пробрасывает.
    /// </summary>
    /// <param name="path">Путь файла.</param>
    private static void DeleteRequiredFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Удаляет файл, если он существует; ошибку пробрасывает.
    /// </summary>
    /// <param name="path">Путь файла.</param>
    private static void DeleteOptionalFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Строка подключения к файлу SQLite: без пула, чтобы закрытое соединение не держало файл
    /// при миграции и сбросе.
    /// </summary>
    /// <param name="path">Путь файла.</param>
    /// <returns>Строка подключения.</returns>
    private static string ConnectionString(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        Pooling = false,
    }.ToString();

    /// <summary>
    /// Классифицирует ошибку SQLite как неверный ключ или недоступность хранилища.
    /// </summary>
    /// <param name="exception">Ошибка SQLite.</param>
    /// <returns>Состояние.</returns>
    private static LocalDataState ClassifySqliteFailure(SqliteException exception) =>
        exception.SqliteErrorCode == 26
            ? LocalDataState.KeyInvalid
            : LocalDataState.StorageUnavailable;

    /// <summary>
    /// Человекочитаемое описание состояния без ключа и пути.
    /// </summary>
    /// <param name="state">Состояние.</param>
    /// <returns>Описание.</returns>
    private static string Describe(LocalDataState state) => state switch
    {
        LocalDataState.KeyMissing => "Ключ локальных данных отсутствует.",
        LocalDataState.KeyInvalid => "Ключ не подходит к локальным данным.",
        LocalDataState.StorageUnavailable => "Локальные данные недоступны.",
        LocalDataState.ResetPending => "Ожидается сброс локальных данных.",
        LocalDataState.Migrating => "Локальные данные ещё готовятся.",
        LocalDataState.Ready => "Локальные данные готовы.",
        _ => "Локальные данные недоступны.",
    };

    /// <summary>
    /// Прошедшее время в миллисекундах по часам фабрики.
    /// </summary>
    /// <param name="started">Точка начала.</param>
    /// <returns>Длительность в миллисекундах.</returns>
    private long ElapsedMs(long started) =>
        (long)_timeProvider.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>
    /// Пишет обезличенное событие локальных данных.
    /// </summary>
    /// <param name="event">Событие.</param>
    /// <param name="state">Состояние.</param>
    /// <param name="outcome">Короткий исход.</param>
    /// <param name="durationMs">Длительность.</param>
    /// <param name="bytes">Размер в байтах.</param>
    private void Log(
        LocalDataLogEvent @event,
        LocalDataState state,
        string outcome,
        long? durationMs = null,
        long? bytes = null)
    {
        if (_log is not null)
        {
            try
            {
                _log.Record(new LocalDataLogEntry(
                    @event,
                    State: state,
                    Outcome: outcome,
                    DurationMs: durationMs,
                    Bytes: bytes));
            }
            catch (Exception)
            {
                // Журнал не влияет на открытие локальных данных.
            }
        }

        if (_diagnostics is null)
        {
            return;
        }

        var eventName = @event switch
        {
            LocalDataLogEvent.Prepare or LocalDataLogEvent.Migration => "LocalData.Migration",
            _ => null,
        };

        if (eventName is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.LocalData,
                eventName,
                Outcome: outcome,
                DurationMs: durationMs,
                Bytes: bytes));
        }
        catch (Exception)
        {
            // Диагностика не влияет на открытие локальных данных.
        }
    }
}
