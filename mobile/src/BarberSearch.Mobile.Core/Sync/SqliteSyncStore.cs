using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Канонический слой синхронизации в отдельном файле SQLite <c>offline-sync.db</c>.
/// </summary>
/// <remarks>
/// <para>
/// Файл отдельный от кэша чтения и очереди: у канонического слоя своя схема, своё время
/// жизни и своя очистка. Соединение открывается на операцию и закрывается после неё, все
/// операции сериализуются семафором. Страница и курсор пишутся одной транзакцией, поэтому
/// сбой не оставляет строки без курсора и не двигает курсор без строк.
/// </para>
/// <para>
/// Полная синхронизация живёт в отдельном поколении: строки пишутся в него, а старые
/// удаляются только при завершении. Прерванная полная синхронизация сохраняет
/// <c>full_generation</c>/<c>full_cursor</c> и старые данные, поэтому продолжается с
/// сохранённого курсора, а убийство процесса не стирает офлайн-данные.
/// </para>
/// <para>
/// Запись проверяет внутри транзакции, что состояние владельца ещё существует. Если
/// <see cref="ClearOwnerAsync"/> успел его удалить, страница отклоняется
/// <see cref="SyncStorageException"/>, а не воскрешает данные. Чтения best-effort:
/// недоступная база или неподдерживаемая версия схемы дают пустое состояние, но записи
/// при этом не проглатываются и за схему не поддерживаемую версию не выходят.
/// </para>
/// <para>
/// В лог и текст ошибок не попадают payload, ключи и пользовательские тексты.
/// </para>
/// </remarks>
public sealed class SqliteSyncStore : ISyncStore, IDisposable
{
    /// <summary>
    /// Версия схемы, которую понимает этот код.
    /// </summary>
    private const int SupportedSchemaVersion = 1;

    /// <summary>
    /// Имя ключа версии схемы в <c>sync_meta</c>.
    /// </summary>
    public const string SchemaVersionMetaKey = "schema_version";

    /// <summary>
    /// Пустое состояние: строки владельца/ресурса ещё нет.
    /// </summary>
    private static readonly SyncState EmptyState = new(null, null, null, null);

    /// <summary>
    /// Схема канонического слоя; имена, типы и индекс — контракт файла.
    /// </summary>
    private const string CreateSchemaSql = """
        CREATE TABLE IF NOT EXISTS sync_state (
            owner_id          TEXT NOT NULL,
            resource          TEXT NOT NULL,
            cursor            TEXT NULL,
            generation        TEXT NULL,
            full_generation   TEXT NULL,
            full_cursor       TEXT NULL,
            updated_at        TEXT NOT NULL,
            PRIMARY KEY (owner_id, resource)
        );

        CREATE TABLE IF NOT EXISTS sync_entity (
            owner_id          TEXT NOT NULL,
            resource          TEXT NOT NULL,
            entity_id         TEXT NOT NULL,
            updated_at        TEXT NULL,
            deleted_at        TEXT NULL,
            is_deleted        INTEGER NOT NULL,
            payload           TEXT NULL,
            generation        TEXT NOT NULL,
            stored_at         TEXT NOT NULL,
            PRIMARY KEY (owner_id, resource, entity_id)
        );

        CREATE INDEX IF NOT EXISTS ix_sync_entity_owner_resource_updated
            ON sync_entity(owner_id, resource, updated_at, entity_id);

        CREATE TABLE IF NOT EXISTS sync_meta (
            key        TEXT NOT NULL PRIMARY KEY,
            value      TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        """;

    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;
    private bool _schemaSupported;

    /// <summary>
    /// Создаёт хранилище на файле.
    /// </summary>
    /// <param name="databasePath">Полный путь к файлу базы.</param>
    /// <param name="timeProvider">Часы для служебных меток.</param>
    public SqliteSyncStore(string databasePath, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _databasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
        }.ToString();
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Освобождает семафор, которым сериализованы операции с базой.
    /// </summary>
    public void Dispose() => _gate.Dispose();

    /// <inheritdoc />
    public async Task<SyncState> GetStateAsync(
        Guid ownerId,
        SyncResource resource,
        CancellationToken ct = default)
    {
        var resourceName = SyncResourceNames.Name(resource);
        ct.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(ct).ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return EmptyState;
                }

                var state = await SelectStateAsync(
                        connection,
                        transaction: null,
                        ownerId,
                        resourceName,
                        ct)
                    .ConfigureAwait(false);

                return state ?? EmptyState;
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            _initialized = false;

            return EmptyState;
        }
    }

    /// <inheritdoc />
    public Task ApplyIncrementalPageAsync(
        Guid ownerId,
        SyncResource resource,
        string? cursor,
        IReadOnlyList<SyncEntityChange> changes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var resourceName = SyncResourceNames.Name(resource);

        return WriteAsync(
            async (connection, token) =>
            {
                using var transaction = connection.BeginTransaction();

                var state = await SelectStateAsync(
                        connection,
                        transaction,
                        ownerId,
                        resourceName,
                        token)
                    .ConfigureAwait(false);

                if (state is null)
                {
                    throw new SyncStorageException(
                        "Состояние синхронизации удалено: страница не записана.");
                }

                // Поколение могло быть пустым до первой полной синхронизации: движок
                // получает поколение вместе с первой же строкой, иначе строки не к чему
                // привязать.
                var generation = string.IsNullOrEmpty(state.Generation)
                    ? NewGeneration()
                    : state.Generation;

                var now = _timeProvider.GetUtcNow();

                foreach (var change in changes)
                {
                    await UpsertEntityAsync(
                            connection,
                            transaction,
                            ownerId,
                            resourceName,
                            change,
                            generation,
                            now,
                            token)
                        .ConfigureAwait(false);
                }

                // Курсор null не стирает сохранённый: сервер не должен двигать инкремент
                // назад. Пустой список изменений при этом допустим и курсор сохраняет.
                var nextCursor = cursor ?? state.Cursor;

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE sync_state
                        SET cursor = $cursor, generation = $generation, updated_at = $now
                        WHERE owner_id = $owner AND resource = $resource;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$cursor", SqlValue(nextCursor));
                            command.Parameters.AddWithValue("$generation", generation);
                            command.Parameters.AddWithValue("$now", Moment(now));
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$resource", resourceName);
                        },
                        token)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    throw new SyncStorageException(
                        "Состояние синхронизации удалено: страница не записана.");
                }

                transaction.Commit();

                return true;
            },
            ct);
    }

    /// <inheritdoc />
    public Task<string> BeginFullSyncAsync(
        Guid ownerId,
        SyncResource resource,
        CancellationToken ct = default)
    {
        var resourceName = SyncResourceNames.Name(resource);
        var fullGeneration = NewGeneration();

        return WriteAsync(
            async (connection, token) =>
            {
                var now = _timeProvider.GetUtcNow();

                using var transaction = connection.BeginTransaction();

                // Состояние создаётся, если его ещё нет; у существующего меняются только
                // поля полной синхронизации, чтобы старые строки и курсор остались
                // доступны до её завершения.
                await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        INSERT INTO sync_state (
                            owner_id, resource, cursor, generation, full_generation, full_cursor,
                            updated_at)
                        VALUES (
                            $owner, $resource, NULL, NULL, $fullGeneration, NULL, $now)
                        ON CONFLICT(owner_id, resource) DO UPDATE SET
                            full_generation = excluded.full_generation,
                            full_cursor = NULL,
                            updated_at = excluded.updated_at;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$resource", resourceName);
                            command.Parameters.AddWithValue("$fullGeneration", fullGeneration);
                            command.Parameters.AddWithValue("$now", Moment(now));
                        },
                        token)
                    .ConfigureAwait(false);

                transaction.Commit();

                return fullGeneration;
            },
            ct);
    }

    /// <inheritdoc />
    public Task ApplyFullPageAsync(
        Guid ownerId,
        SyncResource resource,
        string generation,
        string? nextCursor,
        IReadOnlyList<SyncEntityChange> changes,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        ArgumentNullException.ThrowIfNull(changes);
        var resourceName = SyncResourceNames.Name(resource);

        return WriteAsync(
            async (connection, token) =>
            {
                using var transaction = connection.BeginTransaction();

                var state = await SelectStateAsync(
                        connection,
                        transaction,
                        ownerId,
                        resourceName,
                        token)
                    .ConfigureAwait(false);

                if (state is null
                    || !string.Equals(state.FullGeneration, generation, StringComparison.Ordinal))
                {
                    throw new SyncStorageException(
                        "Поколение полной синхронизации не совпадает: страница не записана.");
                }

                var now = _timeProvider.GetUtcNow();

                foreach (var change in changes)
                {
                    await UpsertEntityAsync(
                            connection,
                            transaction,
                            ownerId,
                            resourceName,
                            change,
                            generation,
                            now,
                            token)
                        .ConfigureAwait(false);
                }

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE sync_state
                        SET full_cursor = $cursor, updated_at = $now
                        WHERE owner_id = $owner
                          AND resource = $resource
                          AND full_generation = $generation;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$cursor", SqlValue(nextCursor));
                            command.Parameters.AddWithValue("$now", Moment(now));
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$resource", resourceName);
                            command.Parameters.AddWithValue("$generation", generation);
                        },
                        token)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    throw new SyncStorageException(
                        "Поколение полной синхронизации не совпадает: страница не записана.");
                }

                transaction.Commit();

                return true;
            },
            ct);
    }

    /// <inheritdoc />
    public Task CompleteFullSyncAsync(
        Guid ownerId,
        SyncResource resource,
        string generation,
        string? cursor,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        var resourceName = SyncResourceNames.Name(resource);

        return WriteAsync(
            async (connection, token) =>
            {
                using var transaction = connection.BeginTransaction();

                var state = await SelectStateAsync(
                        connection,
                        transaction,
                        ownerId,
                        resourceName,
                        token)
                    .ConfigureAwait(false);

                if (state is null
                    || !string.Equals(state.FullGeneration, generation, StringComparison.Ordinal))
                {
                    throw new SyncStorageException(
                        "Поколение полной синхронизации не совпадает: завершение отклонено.");
                }

                // Строки, не попавшие в текущее поколение, — остатки прежней полной
                // синхронизации; удаляются только они, и только у этого владельца/ресурса.
                await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        DELETE FROM sync_entity
                        WHERE owner_id = $owner
                          AND resource = $resource
                          AND generation <> $generation;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$resource", resourceName);
                            command.Parameters.AddWithValue("$generation", generation);
                        },
                        token)
                    .ConfigureAwait(false);

                var now = _timeProvider.GetUtcNow();

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE sync_state
                        SET generation = $generation,
                            cursor = $cursor,
                            full_generation = NULL,
                            full_cursor = NULL,
                            updated_at = $now
                        WHERE owner_id = $owner
                          AND resource = $resource
                          AND full_generation = $generation;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$generation", generation);
                            command.Parameters.AddWithValue("$cursor", SqlValue(cursor));
                            command.Parameters.AddWithValue("$now", Moment(now));
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$resource", resourceName);
                        },
                        token)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    throw new SyncStorageException(
                        "Поколение полной синхронизации не совпадает: завершение отклонено.");
                }

                transaction.Commit();

                return true;
            },
            ct);
    }

    /// <inheritdoc />
    public Task ClearOwnerAsync(Guid ownerId, CancellationToken ct = default) =>
        WriteAsync(
            async (connection, token) =>
            {
                using var transaction = connection.BeginTransaction();

                // Состояние и строки удаляются вместе: если выход случился между ними,
                // пользователь увидел бы строки без курсора или курсор без строк.
                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM sync_entity WHERE owner_id = $owner;",
                        command => command.Parameters.AddWithValue("$owner", Owner(ownerId)),
                        token)
                    .ConfigureAwait(false);

                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM sync_state WHERE owner_id = $owner;",
                        command => command.Parameters.AddWithValue("$owner", Owner(ownerId)),
                        token)
                    .ConfigureAwait(false);

                transaction.Commit();

                return true;
            },
            ct);

    /// <summary>
    /// Выполняет запись: семафор, соединение, проверка схемы и единая обработка сбоев.
    /// </summary>
    /// <remarks>
    /// Сбой схемы или базы сбрасывает флаг инициализации, чтобы следующая операция заново
    /// проверила <c>schema_version</c>, а не работала с уже изменившимся файлом.
    /// </remarks>
    private async Task<T> WriteAsync<T>(
        Func<SqliteConnection, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                return await action(connection, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SyncStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;

            throw new SyncStorageException("Хранилище синхронизации недоступно.", exception);
        }
    }

    /// <summary>
    /// Вставляет или заменяет строку канонического слоя.
    /// </summary>
    /// <remarks>
    /// Повторная страница идемпотентна благодаря upsert по ключу владельца, ресурса и
    /// сущности. У tombstone payload принудительно пуст, даже если вызывающий его прислал.
    /// </remarks>
    private static async Task UpsertEntityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid ownerId,
        string resourceName,
        SyncEntityChange change,
        string generation,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var payload = change.IsDeleted ? null : change.PayloadJson;

        await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO sync_entity (
                    owner_id, resource, entity_id, updated_at, deleted_at, is_deleted,
                    payload, generation, stored_at)
                VALUES (
                    $owner, $resource, $entity, $updated, $deleted, $isDeleted,
                    $payload, $generation, $stored)
                ON CONFLICT(owner_id, resource, entity_id) DO UPDATE SET
                    updated_at = excluded.updated_at,
                    deleted_at = excluded.deleted_at,
                    is_deleted = excluded.is_deleted,
                    payload = excluded.payload,
                    generation = excluded.generation,
                    stored_at = excluded.stored_at;
                """,
                command =>
                {
                    command.Parameters.AddWithValue("$owner", Owner(ownerId));
                    command.Parameters.AddWithValue("$resource", resourceName);
                    command.Parameters.AddWithValue("$entity", Entity(change.Id));
                    command.Parameters.AddWithValue(
                        "$updated",
                        change.UpdatedAt.HasValue
                            ? Moment(change.UpdatedAt.Value)
                            : DBNull.Value);
                    command.Parameters.AddWithValue(
                        "$deleted",
                        change.DeletedAt.HasValue
                            ? Moment(change.DeletedAt.Value)
                            : DBNull.Value);
                    command.Parameters.AddWithValue("$isDeleted", change.IsDeleted ? 1 : 0);
                    command.Parameters.AddWithValue("$payload", SqlValue(payload));
                    command.Parameters.AddWithValue("$generation", generation);
                    command.Parameters.AddWithValue("$stored", Moment(now));
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Читает состояние одной строкой либо возвращает <c>null</c>, если строки нет.
    /// </summary>
    private static async Task<SyncState?> SelectStateAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid ownerId,
        string resourceName,
        CancellationToken cancellationToken)
    {
        using var command = CreateCommand(
            connection,
            transaction,
            """
            SELECT cursor, generation, full_generation, full_cursor
            FROM sync_state
            WHERE owner_id = $owner AND resource = $resource;
            """,
            bind =>
            {
                bind.Parameters.AddWithValue("$owner", Owner(ownerId));
                bind.Parameters.AddWithValue("$resource", resourceName);
            });

        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new SyncState(
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    /// <summary>
    /// Открывает соединение и при первом обращении готовит схему.
    /// </summary>
    private async Task<SqliteConnection> OpenInitializedAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_databasePath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = new SqliteConnection(_connectionString);
        var keep = false;

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            using (var busy = connection.CreateCommand())
            {
                busy.CommandText = "PRAGMA busy_timeout = 5000;";
                await busy.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!_initialized)
            {
                await EnsureSchemaAsync(connection, cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }

            keep = true;

            return connection;
        }
        finally
        {
            if (!keep)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Проверяет <c>schema_version</c>, создаёт отсутствующую схему и запоминает,
    /// можно ли работать с базой.
    /// </summary>
    /// <remarks>
    /// Таблицы не создаются поверх неизвестной версии: чужая, более новая схема не должна
    /// дополняться нашими объектами и тем более очищаться. Fail closed распространяется и
    /// на удаление владельца: без поддержки схемы не удаляется ничего.
    /// </remarks>
    private async Task EnsureSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var version = await ReadSchemaVersionAsync(connection, cancellationToken).ConfigureAwait(false);

        if (version is not null)
        {
            if (!int.TryParse(
                    version,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsed)
                || parsed != SupportedSchemaVersion)
            {
                _schemaSupported = false;
                return;
            }
        }

        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            await wal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = CreateSchemaSql;
            await schema.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (version is null)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText =
                "INSERT OR IGNORE INTO sync_meta (key, value, updated_at) "
                + "VALUES ($key, $value, $now);";
            insert.Parameters.AddWithValue("$key", SchemaVersionMetaKey);
            insert.Parameters.AddWithValue(
                "$value",
                SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$now", Moment(_timeProvider.GetUtcNow()));

            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        _schemaSupported = true;
    }

    /// <summary>
    /// Читает <c>schema_version</c>, если таблица метаданных уже существует.
    /// </summary>
    private static async Task<string?> ReadSchemaVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using (var check = connection.CreateCommand())
        {
            check.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sync_meta';";

            var exists = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            if (Convert.ToInt32(exists, CultureInfo.InvariantCulture) == 0)
            {
                return null;
            }
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM sync_meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", SchemaVersionMetaKey);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Бросает <see cref="SyncStorageException"/>, если схема не поддерживается.
    /// </summary>
    private void EnsureSupported()
    {
        if (!_schemaSupported)
        {
            throw new SyncStorageException(
                "Схема хранилища синхронизации не поддерживается этой версией приложения.");
        }
    }

    /// <summary>
    /// Создаёт команду с необязательной привязкой параметров.
    /// </summary>
    private static SqliteCommand CreateCommand(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        Action<SqliteCommand>? bind)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        bind?.Invoke(command);

        return command;
    }

    /// <summary>
    /// Выполняет команду и возвращает число изменённых строк.
    /// </summary>
    private static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        Action<SqliteCommand> bind,
        CancellationToken cancellationToken)
    {
        using var command = CreateCommand(connection, transaction, sql, bind);

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Строковое представление владельца в базе.
    /// </summary>
    private static string Owner(Guid ownerId) =>
        ownerId.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Строковое представление сущности в базе.
    /// </summary>
    private static string Entity(Guid entityId) =>
        entityId.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Новое поколение в том же текстовом виде, что принимают вызывающие.
    /// </summary>
    private static string NewGeneration() =>
        Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Момент в UTC в формате <c>O</c> для точного круга и сравнения строк.
    /// </summary>
    private static string Moment(DateTimeOffset moment) =>
        moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Превращает необязательную строку в значение параметра SQLite.
    /// </summary>
    private static object SqlValue(string? value) => value is null ? DBNull.Value : value;
}
