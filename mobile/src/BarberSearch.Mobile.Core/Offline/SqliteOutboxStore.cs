using System.Globalization;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Очередь исходящих операций в отдельном файле SQLite <c>offline-outbox.db</c>.
/// </summary>
/// <remarks>
/// <para>
/// Файл отдельный от кэша чтения: у очереди своя схема, своё время жизни и свои блокировки,
/// и сбой записи очереди не должен трогать подтверждённые данные этапа 1. Соединение
/// открывается на операцию и закрывается после неё; все операции сериализованы семафором,
/// потому что SQLite не любит одновременные записи из одного процесса.
/// </para>
/// <para>
/// Инициализация ленивая: недоступный путь не роняет конструктор и старт, а превращается в
/// пустое чтение. Запись при этом не проглатывается — <see cref="OutboxStorageException"/>
/// означает, что операция не поставлена. Чтения при сбое базы или неподдерживаемой
/// <c>schema_version</c> возвращают пустой список: чужие, более новые строки не отправляются
/// и не удаляются автоматически.
/// </para>
/// <para>
/// В лог и текст ошибок не попадают payload, ключи и пользовательские тексты.
/// </para>
/// </remarks>
public sealed class SqliteOutboxStore : IOutboxStore, IDisposable
{
    /// <summary>
    /// Версия схемы, которую понимает этот код.
    /// </summary>
    private const int SupportedSchemaVersion = 3;

    /// <summary>
    /// Имя ключа версии схемы в <c>outbox_meta</c>.
    /// </summary>
    public const string SchemaVersionMetaKey = "schema_version";

    /// <summary>
    /// Имя ключа последнего разрешённого владельца в <c>outbox_meta</c>.
    /// </summary>
    public const string OwnerIdMetaKey = "owner_id";

    /// <summary>
    /// Схема очереди и индексы; имена и типы — контракт файла.
    /// </summary>
    /// <summary>
    /// Определение таблицы очереди версии 2 — одно на свежую схему и миграцию.
    /// </summary>
    /// <remarks>
    /// <c>conflict_json</c> хранит серверный снимок <c>Conflict</c>; <c>CHECK</c> допускает
    /// новый статус. Порядок колонок совпадает с <see cref="SelectColumns"/> и копией при
    /// миграции, чтобы чтение не зависело от номера схемы.
    /// </remarks>
    private const string TableDefinitionSql = """
        (
            seq               INTEGER PRIMARY KEY AUTOINCREMENT,
            id                TEXT NOT NULL UNIQUE,
            owner_id          TEXT NOT NULL,
            kind              TEXT NOT NULL,
            entity_key        TEXT NOT NULL,
            payload           TEXT NOT NULL,
            payload_version   INTEGER NOT NULL DEFAULT 1,
            idempotency_key   TEXT NOT NULL,
            status            TEXT NOT NULL,
            attempts          INTEGER NOT NULL DEFAULT 0,
            created_at        TEXT NOT NULL,
            updated_at        TEXT NOT NULL,
            next_attempt_at   TEXT NULL,
            locked_at         TEXT NULL,
            last_http_status  INTEGER NULL,
            last_error_code   TEXT NULL,
            last_error_codes  TEXT NULL,
            conflict_json     TEXT NULL,
            CHECK (status IN ('Pending', 'InFlight', 'Failed', 'Conflict')),
            CHECK (attempts >= 0),
            CHECK (payload_version >= 1)
        )
        """;

    /// <summary>
    /// Индексы очереди; имена — контракт файла и пересоздаются при миграции.
    /// </summary>
    private const string CreateIndexesSql = """
        CREATE UNIQUE INDEX IF NOT EXISTS ux_outbox_owner_idempotency
            ON outbox_operation(owner_id, idempotency_key);
        CREATE INDEX IF NOT EXISTS ix_outbox_owner_entity_seq
            ON outbox_operation(owner_id, entity_key, seq);
        CREATE INDEX IF NOT EXISTS ix_outbox_owner_status_seq
            ON outbox_operation(owner_id, status, seq);
        """;

    /// <summary>
    /// Таблица квитанций версии 3: одна строка на подтверждённую бронь.
    /// </summary>
    /// <remarks>
    /// <c>id</c> — идентификатор операции outbox, а не отдельный ключ: повторная квитанция по
    /// той же операции невозможна. <c>seq</c> задаёт порядок показа, <c>seen_at</c> — момент
    /// просмотра для очистки прочитанных квитанций.
    /// </remarks>
    private const string ReceiptTableDefinitionSql = """
        (
            seq          INTEGER PRIMARY KEY AUTOINCREMENT,
            id           TEXT NOT NULL UNIQUE,
            owner_id     TEXT NOT NULL,
            kind         TEXT NOT NULL,
            entity_key   TEXT NOT NULL,
            booking_id   TEXT NULL,
            completed_at TEXT NOT NULL,
            seen_at      TEXT NULL
        )
        """;

    /// <summary>
    /// Создаёт таблицу квитанций и индекс владельца; используется и свежей схемой, и миграцией.
    /// </summary>
    private const string CreateReceiptSchemaSql =
        "CREATE TABLE IF NOT EXISTS outbox_receipt " + ReceiptTableDefinitionSql + ";\n"
        + """
        CREATE INDEX IF NOT EXISTS ix_outbox_receipt_owner_seen
            ON outbox_receipt(owner_id, seen_at, seq);
        """;

    /// <summary>
    /// Схема свежего файла: таблица версии 2, индексы и метаданные.
    /// </summary>
    private const string CreateSchemaSql =
        "CREATE TABLE IF NOT EXISTS outbox_operation " + TableDefinitionSql + ";\n"
        + CreateIndexesSql + "\n"
        + CreateReceiptSchemaSql + "\n"
        + """
        CREATE TABLE IF NOT EXISTS outbox_meta (
            key        TEXT NOT NULL PRIMARY KEY,
            value      TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );
        """;

    /// <summary>
    /// Создаёт временную таблицу версии 2 для миграции v1 → v2.
    /// </summary>
    private const string CreateV2TableSql =
        "DROP TABLE IF EXISTS outbox_operation_v2;\n"
        + "CREATE TABLE outbox_operation_v2 " + TableDefinitionSql + ";";

    /// <summary>
    /// Копирует строки версии 1 с прежними <c>seq</c>; порядок FIFO не теряется.
    /// </summary>
    private const string CopyV1ToV2Sql = """
        INSERT INTO outbox_operation_v2 (
            seq, id, owner_id, kind, entity_key, payload, payload_version,
            idempotency_key, status, attempts, created_at, updated_at, next_attempt_at,
            locked_at, last_http_status, last_error_code, last_error_codes, conflict_json)
        SELECT seq, id, owner_id, kind, entity_key, payload, payload_version,
            idempotency_key, status, attempts, created_at, updated_at, next_attempt_at,
            locked_at, last_http_status, last_error_code, last_error_codes, NULL
        FROM outbox_operation;
        """;

    /// <summary>
    /// Колонки строки в едином порядке чтения.
    /// </summary>
    private const string SelectColumns =
        "id, owner_id, kind, entity_key, payload, payload_version, idempotency_key, "
        + "status, attempts, created_at, updated_at, next_attempt_at, locked_at, "
        + "last_http_status, last_error_code, last_error_codes, conflict_json";

    /// <summary>
    /// Список известных видов для захвата: строки с чужим видом не отправляются.
    /// </summary>
    private const string KnownKindsSql =
        "'FavoriteSet', 'BookingCancel', 'ReviewCreate', 'ReviewUpdate', 'ReviewDelete', "
        + "'SupportMessageSend', 'SupportRequestCreate', 'ProfileUpdate', "
        + "'CreateBooking', 'RescheduleBooking'";

    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;
    private bool _schemaSupported;

    /// <summary>
    /// Создаёт хранилище поверх фабрики зашифрованных соединений.
    /// </summary>
    /// <param name="connectionFactory">
    /// Фабрика, которая применяет ключ и отдаёт соединение с базой очереди.
    /// </param>
    /// <param name="timeProvider">Часы для служебных меток.</param>
    public SqliteOutboxStore(
        ISqliteConnectionFactory connectionFactory,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _connectionFactory = connectionFactory;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Освобождает семафор, которым сериализованы операции с базой.
    /// </summary>
    public void Dispose() => _gate.Dispose();

    /// <inheritdoc />
    public async Task<OutboxOperation> EnqueueAsync(
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.EntityKey);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            throw new ArgumentException("Ключ идемпотентности обязателен.", nameof(request));
        }

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                using var transaction = connection.BeginTransaction();

                var byKey = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND idempotency_key = $key",
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$key", request.IdempotencyKey);
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                if (byKey is not null)
                {
                    transaction.Commit();
                    return byKey;
                }

                OutboxOperation operation;

                switch (request.Kind)
                {
                    case OutboxOperationKind.FavoriteSet:
                    case OutboxOperationKind.ReviewUpdate:
                    case OutboxOperationKind.ProfileUpdate:
                        operation = await EnqueueCoalescedAsync(
                                connection,
                                transaction,
                                ownerId,
                                request,
                                now,
                                cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    case OutboxOperationKind.BookingCancel:
                    case OutboxOperationKind.ReviewCreate:
                    case OutboxOperationKind.SupportRequestCreate:
                        operation = await EnqueueSingleActiveAsync(
                                connection,
                                transaction,
                                ownerId,
                                request,
                                now,
                                cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    case OutboxOperationKind.ReviewDelete:
                        operation = await EnqueueReviewDeleteAsync(
                                connection,
                                transaction,
                                ownerId,
                                request,
                                now,
                                cancellationToken)
                            .ConfigureAwait(false);
                        break;

                    default:
                        operation = await InsertAsync(
                                connection,
                                transaction,
                                ownerId,
                                request,
                                now,
                                cancellationToken)
                            .ConfigureAwait(false);
                        break;
                }

                transaction.Commit();

                return operation;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return [];
                }

                return await SelectOperationsAsync(
                        connection,
                        transaction: null,
                        "WHERE owner_id = $owner",
                        command => command.Parameters.AddWithValue("$owner", Owner(ownerId)),
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (Exception)
        {
            _initialized = false;

            return [];
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        Guid ownerId,
        OutboxOperationKind kind,
        string? entityKey = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return [];
                }

                var where = entityKey is null
                    ? "WHERE owner_id = $owner AND kind = $kind"
                    : "WHERE owner_id = $owner AND kind = $kind AND entity_key = $entity";

                return await SelectOperationsAsync(
                        connection,
                        transaction: null,
                        where,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$kind", kind.ToString());

                            if (entityKey is not null)
                            {
                                command.Parameters.AddWithValue("$entity", entityKey);
                            }
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (Exception)
        {
            _initialized = false;

            return [];
        }
    }

    /// <inheritdoc />
    public async Task<OutboxOperation?> GetOperationAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return null;
                }

                return await SelectOneAsync(
                        connection,
                        transaction: null,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (Exception)
        {
            _initialized = false;

            return null;
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> RetryAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        MutateAndReadAsync(
            ownerId,
            operationId,
            now,
            """
            UPDATE outbox_operation
            SET status = 'Pending',
                next_attempt_at = $now,
                last_http_status = NULL,
                last_error_code = NULL,
                last_error_codes = NULL,
                locked_at = NULL,
                updated_at = $now
            WHERE owner_id = $owner AND id = $id AND status IN ('Pending', 'Failed');
            """,
            cancellationToken);

    /// <inheritdoc />
    public async Task<OutboxOperation?> DeleteAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default)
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

                using var transaction = connection.BeginTransaction();

                var snapshot = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                if (snapshot is null || snapshot.Status == OutboxOperationStatus.InFlight)
                {
                    transaction.Commit();
                    return null;
                }

                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM outbox_operation WHERE owner_id = $owner AND id = $id;",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return snapshot;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxOperation>> ClearOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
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

                using var transaction = connection.BeginTransaction();

                Action<SqliteCommand> bind = command =>
                    command.Parameters.AddWithValue("$owner", Owner(ownerId));

                var removed = await SelectOperationsAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner",
                        bind,
                        cancellationToken)
                    .ConfigureAwait(false);

                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM outbox_operation WHERE owner_id = $owner;",
                        bind,
                        cancellationToken)
                    .ConfigureAwait(false);

                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM outbox_receipt WHERE owner_id = $owner;",
                        bind,
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return removed;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<int> CountUnsentAsync(Guid ownerId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return 0;
                }

                using var command = CreateCommand(
                    connection,
                    transaction: null,
                    "SELECT COUNT(*) FROM outbox_operation WHERE owner_id = $owner;",
                    bind => bind.Parameters.AddWithValue("$owner", Owner(ownerId)));

                var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

                return Convert.ToInt32(result, CultureInfo.InvariantCulture);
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
        catch (Exception)
        {
            _initialized = false;

            return 0;
        }
    }

    /// <inheritdoc />
    public async Task<int> RecoverInFlightAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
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

                return await ExecuteAsync(
                        connection,
                        transaction: null,
                        """
                        UPDATE outbox_operation
                        SET status = 'Pending', locked_at = NULL, updated_at = $now
                        WHERE status = 'InFlight';
                        """,
                        command => command.Parameters.AddWithValue("$now", Moment(now)),
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<int> DeleteExpiredFailedAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default)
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

                return await ExecuteAsync(
                        connection,
                        transaction: null,
                        "DELETE FROM outbox_operation WHERE status = 'Failed' AND updated_at < $cutoff;",
                        command => command.Parameters.AddWithValue("$cutoff", Moment(olderThan)),
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<int> DeleteExpiredReceiptsAsync(
        Guid ownerId,
        DateTimeOffset seenCutoff,
        DateTimeOffset anyCutoff,
        CancellationToken cancellationToken = default)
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

                return await ExecuteAsync(
                        connection,
                        transaction: null,
                        """
                        DELETE FROM outbox_receipt
                        WHERE owner_id = $owner
                          AND ((seen_at IS NOT NULL AND seen_at < $seen)
                               OR completed_at < $any);
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$seen", Moment(seenCutoff));
                            command.Parameters.AddWithValue("$any", Moment(anyCutoff));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public Task<OutboxOperation?> ClaimAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        MutateAndReadAsync(
            ownerId,
            operationId,
            now,
            $"""
            UPDATE outbox_operation
            SET status = 'InFlight',
                attempts = attempts + 1,
                locked_at = $now,
                updated_at = $now
            WHERE owner_id = $owner
              AND id = $id
              AND status = 'Pending'
              AND payload_version = 1
              AND kind IN ({KnownKindsSql});
            """,
            cancellationToken);

    /// <inheritdoc />
    public async Task<OutboxOperation?> CompleteAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default)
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

                using var transaction = connection.BeginTransaction();

                var snapshot = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                if (snapshot is null)
                {
                    transaction.Commit();
                    return null;
                }

                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM outbox_operation WHERE owner_id = $owner AND id = $id;",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return snapshot;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<OutboxOperation?> CompleteWithReceiptAsync(
        Guid ownerId,
        Guid operationId,
        OutboxOperationKind kind,
        string entityKey,
        Guid? bookingId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityKey);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                using var transaction = connection.BeginTransaction();

                var snapshot = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                if (snapshot is null
                    || snapshot.Status == OutboxOperationStatus.Conflict
                    || snapshot.Kind != kind
                    || snapshot.EntityKey != entityKey)
                {
                    transaction.Commit();
                    return null;
                }

                await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        INSERT INTO outbox_receipt (
                            id, owner_id, kind, entity_key, booking_id, completed_at, seen_at)
                        VALUES ($id, $owner, $kind, $entity, $booking, $completed, NULL);
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$id", Operation(operationId));
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$kind", kind.ToString());
                            command.Parameters.AddWithValue("$entity", entityKey);
                            command.Parameters.AddWithValue(
                                "$booking",
                                bookingId.HasValue
                                    ? bookingId.Value.ToString("D", CultureInfo.InvariantCulture)
                                    : DBNull.Value);
                            command.Parameters.AddWithValue("$completed", Moment(completedAt));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                await ExecuteAsync(
                        connection,
                        transaction,
                        "DELETE FROM outbox_operation WHERE owner_id = $owner AND id = $id;",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return snapshot;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OutboxReceipt>> GetReceiptsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return [];
                }

                using var command = CreateCommand(
                    connection,
                    transaction: null,
                    """
                    SELECT id, kind, entity_key, booking_id, completed_at, seen_at
                    FROM outbox_receipt
                    WHERE owner_id = $owner
                    ORDER BY seq;
                    """,
                    bind => bind.Parameters.AddWithValue("$owner", Owner(ownerId)));
                using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);

                var receipts = new List<OutboxReceipt>();

                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var receipt = ReadReceipt(reader);

                    if (receipt is not null)
                    {
                        receipts.Add(receipt);
                    }
                }

                return receipts;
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
        catch (Exception)
        {
            _initialized = false;

            return [];
        }
    }

    /// <inheritdoc />
    public async Task<bool> MarkReceiptSeenAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken = default)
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

                var rows = await ExecuteAsync(
                        connection,
                        transaction: null,
                        """
                        UPDATE outbox_receipt
                        SET seen_at = $seen
                        WHERE owner_id = $owner AND id = $id AND seen_at IS NULL;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$id", Operation(operationId));
                            command.Parameters.AddWithValue("$seen", Moment(seenAt));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                return rows > 0;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<int> ClearReceiptsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default)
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

                return await ExecuteAsync(
                        connection,
                        transaction: null,
                        "DELETE FROM outbox_receipt WHERE owner_id = $owner;",
                        command => command.Parameters.AddWithValue("$owner", Owner(ownerId)),
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<OutboxOperation?> MarkAsync(
        Guid ownerId,
        Guid operationId,
        OutboxOperationStatus status,
        int? httpStatus,
        string? errorCode,
        IReadOnlyList<string> errorCodes,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(errorCodes);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                using var transaction = connection.BeginTransaction();

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE outbox_operation
                        SET status = $status,
                            last_http_status = $http,
                            last_error_code = $code,
                            last_error_codes = $codes,
                            next_attempt_at = $next,
                            locked_at = NULL,
                            updated_at = $now
                        WHERE owner_id = $owner AND id = $id;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$id", Operation(operationId));
                            command.Parameters.AddWithValue("$status", status.ToString());
                            command.Parameters.AddWithValue(
                                "$http",
                                httpStatus.HasValue ? httpStatus.Value : DBNull.Value);
                            command.Parameters.AddWithValue(
                                "$code",
                                errorCode is null ? DBNull.Value : errorCode);
                            command.Parameters.AddWithValue(
                                "$codes",
                                errorCodes.Count == 0
                                    ? DBNull.Value
                                    : JsonSerializer.Serialize(errorCodes, ApiJson.Options));
                            command.Parameters.AddWithValue(
                                "$next",
                                nextAttemptAt.HasValue
                                    ? Moment(nextAttemptAt.Value)
                                    : DBNull.Value);
                            command.Parameters.AddWithValue("$now", Moment(now));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    transaction.Commit();
                    return null;
                }

                var operation = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return operation;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<OutboxOperation?> MarkConflictAsync(
        Guid ownerId,
        Guid operationId,
        OutboxConflict conflict,
        int? httpStatus,
        string? errorCode,
        IReadOnlyList<string> errorCodes,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(errorCodes);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                using var transaction = connection.BeginTransaction();

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE outbox_operation
                        SET status = 'Conflict',
                            conflict_json = $conflict,
                            last_http_status = $http,
                            last_error_code = $code,
                            last_error_codes = $codes,
                            next_attempt_at = NULL,
                            locked_at = NULL,
                            updated_at = $now
                        WHERE owner_id = $owner AND id = $id AND status = 'InFlight';
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$id", Operation(operationId));
                            command.Parameters.AddWithValue(
                                "$conflict",
                                JsonSerializer.Serialize(conflict, ApiJson.Options));
                            command.Parameters.AddWithValue(
                                "$http",
                                httpStatus.HasValue ? httpStatus.Value : DBNull.Value);
                            command.Parameters.AddWithValue(
                                "$code",
                                errorCode is null ? DBNull.Value : errorCode);
                            command.Parameters.AddWithValue(
                                "$codes",
                                errorCodes.Count == 0
                                    ? DBNull.Value
                                    : JsonSerializer.Serialize(errorCodes, ApiJson.Options));
                            command.Parameters.AddWithValue("$now", Moment(now));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    transaction.Commit();
                    return null;
                }

                var operation = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return operation;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<OutboxOperation?> ResolveConflictAsync(
        Guid ownerId,
        Guid operationId,
        string payloadJson,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                using var transaction = connection.BeginTransaction();

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        """
                        UPDATE outbox_operation
                        SET payload = $payload,
                            status = 'Pending',
                            next_attempt_at = NULL,
                            locked_at = NULL,
                            conflict_json = NULL,
                            last_http_status = NULL,
                            last_error_code = NULL,
                            last_error_codes = NULL,
                            updated_at = $now
                        WHERE owner_id = $owner AND id = $id AND status = 'Conflict';
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$id", Operation(operationId));
                            command.Parameters.AddWithValue("$payload", payloadJson);
                            command.Parameters.AddWithValue("$now", Moment(now));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    transaction.Commit();
                    return null;
                }

                var operation = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return operation;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task SetMetaAsync(
        string key,
        string value,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                EnsureSupported();

                await ExecuteAsync(
                        connection,
                        transaction: null,
                        """
                        INSERT INTO outbox_meta (key, value, updated_at)
                        VALUES ($key, $value, $now)
                        ON CONFLICT(key) DO UPDATE SET
                            value = excluded.value,
                            updated_at = excluded.updated_at;
                        """,
                        command =>
                        {
                            command.Parameters.AddWithValue("$key", key);
                            command.Parameters.AddWithValue("$value", value);
                            command.Parameters.AddWithValue("$now", Moment(now));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetMetaAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!_schemaSupported)
                {
                    return null;
                }

                using var command = CreateCommand(
                    connection,
                    transaction: null,
                    "SELECT value FROM outbox_meta WHERE key = $key;",
                    bind => bind.Parameters.AddWithValue("$key", key));

                var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

                return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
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
        catch (Exception)
        {
            _initialized = false;

            return null;
        }
    }

    /// <summary>
    /// Выполняет UPDATE и читает строку после него; ноль изменённых строк — <c>null</c>.
    /// </summary>
    private async Task<OutboxOperation?> MutateAndReadAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        string sql,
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

                using var transaction = connection.BeginTransaction();

                var rows = await ExecuteAsync(
                        connection,
                        transaction,
                        sql,
                        command =>
                        {
                            command.Parameters.AddWithValue("$owner", Owner(ownerId));
                            command.Parameters.AddWithValue("$id", Operation(operationId));
                            command.Parameters.AddWithValue("$now", Moment(now));
                        },
                        cancellationToken)
                    .ConfigureAwait(false);

                if (rows == 0)
                {
                    transaction.Commit();
                    return null;
                }

                var operation = await SelectOneAsync(
                        connection,
                        transaction,
                        "WHERE owner_id = $owner AND id = $id",
                        BindId(ownerId, operationId),
                        cancellationToken)
                    .ConfigureAwait(false);

                transaction.Commit();

                return operation;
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
        catch (OutboxStorageException)
        {
            _initialized = false;
            throw;
        }
        catch (Exception exception)
        {
            _initialized = false;
            throw new OutboxStorageException("Хранилище outbox недоступно.", exception);
        }
    }

    /// <summary>
    /// Постановка «последняя запись пользователя»: заменяет ожидающую без попыток,
    /// удаляет только неуспешные, иначе добавляет строку в конец.
    /// </summary>
    private static async Task<OutboxOperation> EnqueueCoalescedAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (request.Kind == OutboxOperationKind.ReviewUpdate)
        {
            var existingDelete = await SelectOneAsync(
                    connection,
                    transaction,
                    "WHERE owner_id = $owner AND kind = 'ReviewDelete' AND entity_key = $entity",
                    command =>
                    {
                        command.Parameters.AddWithValue("$owner", Owner(ownerId));
                        command.Parameters.AddWithValue("$entity", request.EntityKey);
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            if (existingDelete is not null)
            {
                return existingDelete;
            }
        }

        Action<SqliteCommand> bindSame = command =>
        {
            command.Parameters.AddWithValue("$owner", Owner(ownerId));
            command.Parameters.AddWithValue("$kind", request.Kind.ToString());
            command.Parameters.AddWithValue("$entity", request.EntityKey);
        };

        var same = await SelectOperationsAsync(
                connection,
                transaction,
                "WHERE owner_id = $owner AND kind = $kind AND entity_key = $entity",
                bindSame,
                cancellationToken)
            .ConfigureAwait(false);

        var latest = same.Count == 0 ? null : same[^1];

        // Конфликт не сливается с новым вводом и не заменяется: пока человек не решил,
        // повторное действие возвращает ту же строку и не создаёт вторую.
        var conflict = same.FirstOrDefault(row =>
            row.Status == OutboxOperationStatus.Conflict);

        if (conflict is not null)
        {
            return conflict;
        }

        if (latest is not null
            && latest.Status == OutboxOperationStatus.Pending
            && latest.Attempts == 0)
        {
            var mergedPayload = OutboxPayloadVersion.PreserveExpectedVersion(
                latest.PayloadJson,
                request.PayloadJson);

            await ExecuteAsync(
                    connection,
                    transaction,
                    "UPDATE outbox_operation SET payload = $payload, updated_at = $now "
                    + "WHERE owner_id = $owner AND id = $id;",
                    command =>
                    {
                        command.Parameters.AddWithValue("$owner", Owner(ownerId));
                        command.Parameters.AddWithValue("$id", Operation(latest.Id));
                        command.Parameters.AddWithValue("$payload", mergedPayload);
                        command.Parameters.AddWithValue("$now", Moment(now));
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            return latest with { PayloadJson = mergedPayload, UpdatedAt = now };
        }

        if (same.Count > 0 && same.All(row => row.Status == OutboxOperationStatus.Failed))
        {
            await ExecuteAsync(
                    connection,
                    transaction,
                    "DELETE FROM outbox_operation "
                    + "WHERE owner_id = $owner AND kind = $kind AND entity_key = $entity "
                    + "AND status = 'Failed';",
                    bindSame,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return await InsertAsync(
                connection,
                transaction,
                ownerId,
                request,
                now,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Постановка операции, у которой на сущность разрешена одна активная строка.
    /// </summary>
    private static async Task<OutboxOperation> EnqueueSingleActiveAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await SelectOneAsync(
                connection,
                transaction,
                "WHERE owner_id = $owner AND kind = $kind AND entity_key = $entity",
                command =>
                {
                    command.Parameters.AddWithValue("$owner", Owner(ownerId));
                    command.Parameters.AddWithValue("$kind", request.Kind.ToString());
                    command.Parameters.AddWithValue("$entity", request.EntityKey);
                },
                cancellationToken)
            .ConfigureAwait(false);

        return existing ?? await InsertAsync(
                connection,
                transaction,
                ownerId,
                request,
                now,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Постановка удаления отзыва: вытесняет ожидающие и неуспешные правки той же сущности.
    /// </summary>
    private static async Task<OutboxOperation> EnqueueReviewDeleteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existingDelete = await SelectOneAsync(
                connection,
                transaction,
                "WHERE owner_id = $owner AND kind = 'ReviewDelete' AND entity_key = $entity",
                command =>
                {
                    command.Parameters.AddWithValue("$owner", Owner(ownerId));
                    command.Parameters.AddWithValue("$entity", request.EntityKey);
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (existingDelete is not null)
        {
            return existingDelete;
        }

        await ExecuteAsync(
                connection,
                transaction,
                "DELETE FROM outbox_operation "
                + "WHERE owner_id = $owner AND kind = 'ReviewUpdate' AND entity_key = $entity "
                + "AND status IN ('Pending', 'Failed');",
                command =>
                {
                    command.Parameters.AddWithValue("$owner", Owner(ownerId));
                    command.Parameters.AddWithValue("$entity", request.EntityKey);
                },
                cancellationToken)
            .ConfigureAwait(false);

        return await InsertAsync(
                connection,
                transaction,
                ownerId,
                request,
                now,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Вставляет новую строку в конец очереди.
    /// </summary>
    private static async Task<OutboxOperation> InsertAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();

        await ExecuteAsync(
                connection,
                transaction,
                """
                INSERT INTO outbox_operation (
                    id, owner_id, kind, entity_key, payload, payload_version,
                    idempotency_key, status, attempts, created_at, updated_at, conflict_json)
                VALUES (
                    $id, $owner, $kind, $entity, $payload, 1,
                    $key, 'Pending', 0, $now, $now, NULL);
                """,
                command =>
                {
                    command.Parameters.AddWithValue("$id", Operation(id));
                    command.Parameters.AddWithValue("$owner", Owner(ownerId));
                    command.Parameters.AddWithValue("$kind", request.Kind.ToString());
                    command.Parameters.AddWithValue("$entity", request.EntityKey);
                    command.Parameters.AddWithValue("$payload", request.PayloadJson);
                    command.Parameters.AddWithValue("$key", request.IdempotencyKey);
                    command.Parameters.AddWithValue("$now", Moment(now));
                },
                cancellationToken)
            .ConfigureAwait(false);

        return new OutboxOperation(
            id,
            ownerId,
            request.Kind,
            request.EntityKey,
            request.PayloadJson,
            request.IdempotencyKey!,
            OutboxOperationStatus.Pending,
            0,
            now,
            now,
            null,
            null,
            null,
            []);
    }

    /// <summary>
    /// Открывает соединение и при первом обращении готовит схему.
    /// </summary>
    private async Task<SqliteConnection> OpenInitializedAsync(CancellationToken cancellationToken)
    {
        var connection = await _connectionFactory
            .OpenAsync(LocalDatabase.Outbox, cancellationToken)
            .ConfigureAwait(false);
        var keep = false;

        try
        {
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
    /// дополняться нашими объектами и тем более очищаться.
    /// </remarks>
    private async Task EnsureSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var version = await ReadSchemaVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        var parsed = 0;

        if (version is not null)
        {
            if (!int.TryParse(
                    version,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out parsed)
                || parsed < 1
                || parsed > SupportedSchemaVersion)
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

        if (parsed == 1)
        {
            // Прежние строки и их seq сохраняются; ошибка любой команды откатывает всё,
            // и файл остаётся версией 1, которую старая сборка ещё может прочитать.
            await MigrateV1ToV2Async(connection, cancellationToken).ConfigureAwait(false);
            parsed = 2;
        }

        if (parsed == 2)
        {
            // Вторая миграция — отдельная транзакция: при её сбое файл остаётся версией 2,
            // которую приложение этого этапа ещё умеет открыть и дочинить при следующем старте.
            await MigrateV2ToV3Async(connection, cancellationToken).ConfigureAwait(false);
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
                "INSERT OR IGNORE INTO outbox_meta (key, value, updated_at) "
                + "VALUES ($key, $value, $now);";
            insert.Parameters.AddWithValue("$key", SchemaVersionMetaKey);
            insert.Parameters.AddWithValue(
                "$value",
                SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue(
                "$now",
                Moment(_timeProvider.GetUtcNow()));

            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        _schemaSupported = true;
    }

    /// <summary>
    /// Переводит схему 1 в схему 2 одной транзакцией: новая таблица, копия строк, индексы,
    /// версия в <c>outbox_meta</c> и <c>sqlite_sequence</c>.
    /// </summary>
    /// <remarks>
    /// Явный <c>seq</c> при копировании сохраняет FIFO. При любой ошибке транзакция
    /// откатывается, поэтому приложение не увидит полумигрированную очередь и не отправит
    /// строки повторно.
    /// </remarks>
    private async Task MigrateV1ToV2Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();

        try
        {
            await ExecuteAsync(
                    connection,
                    transaction,
                    CreateV2TableSql,
                    static _ => { },
                    cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(
                    connection,
                    transaction,
                    CopyV1ToV2Sql,
                    static _ => { },
                    cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    DROP TABLE outbox_operation;
                    ALTER TABLE outbox_operation_v2 RENAME TO outbox_operation;
                    """,
                    static _ => { },
                    cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(
                    connection,
                    transaction,
                    CreateIndexesSql,
                    static _ => { },
                    cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    DELETE FROM sqlite_sequence WHERE name = 'outbox_operation_v2';
                    UPDATE sqlite_sequence
                    SET seq = COALESCE((SELECT MAX(seq) FROM outbox_operation), 0)
                    WHERE name = 'outbox_operation';
                    INSERT INTO sqlite_sequence (name, seq)
                    SELECT 'outbox_operation', COALESCE((SELECT MAX(seq) FROM outbox_operation), 0)
                    WHERE NOT EXISTS (
                        SELECT 1 FROM sqlite_sequence WHERE name = 'outbox_operation');
                    """,
                    static _ => { },
                    cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO outbox_meta (key, value, updated_at)
                    VALUES ($key, $value, $now)
                    ON CONFLICT(key) DO UPDATE SET
                        value = excluded.value,
                        updated_at = excluded.updated_at;
                    """,
                    command =>
                    {
                        command.Parameters.AddWithValue("$key", SchemaVersionMetaKey);
                        command.Parameters.AddWithValue(
                            "$value",
                            "2");
                        command.Parameters.AddWithValue("$now", Moment(_timeProvider.GetUtcNow()));
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    /// <summary>
    /// Переводит схему 2 в схему 3 одной транзакцией: таблица квитанций, индекс и версия.
    /// </summary>
    /// <remarks>
    /// Таблица операций и её индексы не меняются, поэтому <c>seq</c> и FIFO сохраняются сами
    /// собой. При ошибке транзакция откатывается, и файл остаётся версией 2.
    /// </remarks>
    private async Task MigrateV2ToV3Async(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        using var transaction = connection.BeginTransaction();

        try
        {
            await ExecuteAsync(
                    connection,
                    transaction,
                    CreateReceiptSchemaSql,
                    static _ => { },
                    cancellationToken)
                .ConfigureAwait(false);

            await ExecuteAsync(
                    connection,
                    transaction,
                    """
                    INSERT INTO outbox_meta (key, value, updated_at)
                    VALUES ($key, $value, $now)
                    ON CONFLICT(key) DO UPDATE SET
                        value = excluded.value,
                        updated_at = excluded.updated_at;
                    """,
                    command =>
                    {
                        command.Parameters.AddWithValue("$key", SchemaVersionMetaKey);
                        command.Parameters.AddWithValue(
                            "$value",
                            SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture));
                        command.Parameters.AddWithValue("$now", Moment(_timeProvider.GetUtcNow()));
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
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
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'outbox_meta';";

            var exists = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

            if (Convert.ToInt32(exists, CultureInfo.InvariantCulture) == 0)
            {
                return null;
            }
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM outbox_meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", SchemaVersionMetaKey);

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Бросает <see cref="OutboxStorageException"/>, если схема не поддерживается.
    /// </summary>
    private void EnsureSupported()
    {
        if (!_schemaSupported)
        {
            throw new OutboxStorageException(
                "Схема хранилища outbox не поддерживается этой версией приложения.");
        }
    }

    /// <summary>
    /// Читает все подходящие строки в порядке <c>seq</c>.
    /// </summary>
    private static async Task<List<OutboxOperation>> SelectOperationsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string whereSql,
        Action<SqliteCommand> bind,
        CancellationToken cancellationToken)
    {
        var sql = "SELECT " + SelectColumns + " FROM outbox_operation " + whereSql + " ORDER BY seq;";

        using var command = CreateCommand(connection, transaction, sql, bind);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var operations = new List<OutboxOperation>();

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var operation = ReadOperation(reader);

            if (operation is not null)
            {
                operations.Add(operation);
            }
        }

        return operations;
    }

    /// <summary>
    /// Читает первую подходящую строку.
    /// </summary>
    private static async Task<OutboxOperation?> SelectOneAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string whereSql,
        Action<SqliteCommand> bind,
        CancellationToken cancellationToken)
    {
        var sql = "SELECT " + SelectColumns + " FROM outbox_operation " + whereSql + " ORDER BY seq LIMIT 1;";

        using var command = CreateCommand(connection, transaction, sql, bind);
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return ReadOperation(reader);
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
    /// Превращает прочитанную строку в снимок; неизвестные вид, статус или версия payload
    /// дают <c>Failed</c> с кодом, чтобы операция не ушла на сервер.
    /// </summary>
    private static OutboxOperation? ReadOperation(SqliteDataReader reader)
    {
        if (!Guid.TryParse(reader.GetString(0), out var id)
            || !Guid.TryParse(reader.GetString(1), out var ownerId)
            || !TryParseMoment(reader.GetString(9), out var createdAt)
            || !TryParseMoment(reader.GetString(10), out var updatedAt))
        {
            return null;
        }

        var kind = default(OutboxOperationKind);
        string? incompatible = null;

        if (!Enum.TryParse(reader.GetString(2), ignoreCase: false, out kind)
            || !Enum.IsDefined(kind))
        {
            kind = default;
            incompatible = "outbox.unsupportedKind";
        }

        var status = OutboxOperationStatus.Pending;

        if (!Enum.TryParse(reader.GetString(7), ignoreCase: false, out status)
            || !Enum.IsDefined(status))
        {
            status = OutboxOperationStatus.Failed;
            incompatible ??= "outbox.unsupportedStatus";
        }

        if (reader.GetInt32(5) != 1)
        {
            status = OutboxOperationStatus.Failed;
            incompatible ??= "outbox.unsupportedPayloadVersion";
        }

        var lastHttpStatus = reader.IsDBNull(13) ? (int?)null : reader.GetInt32(13);
        var lastErrorCode = reader.IsDBNull(14) ? null : reader.GetString(14);
        var lastErrorCodes = ParseCodes(reader.IsDBNull(15) ? null : reader.GetString(15));
        var conflict = ParseConflict(reader.IsDBNull(16) ? null : reader.GetString(16));

        if (incompatible is not null)
        {
            status = OutboxOperationStatus.Failed;
            lastErrorCode = incompatible;
            lastErrorCodes = [incompatible];
        }

        DateTimeOffset? nextAttemptAt = null;

        if (!reader.IsDBNull(11) && TryParseMoment(reader.GetString(11), out var next))
        {
            nextAttemptAt = next;
        }

        return new OutboxOperation(
            id,
            ownerId,
            kind,
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(6),
            status,
            reader.GetInt32(8),
            createdAt,
            updatedAt,
            nextAttemptAt,
            lastHttpStatus,
            lastErrorCode,
            lastErrorCodes,
            conflict);
    }

    /// <summary>
    /// Превращает прочитанную строку квитанции в снимок; битые идентификатор, вид или время
    /// дают <c>null</c>, чтобы одна повреждённая строка не ломала список остальных.
    /// </summary>
    private static OutboxReceipt? ReadReceipt(SqliteDataReader reader)
    {
        if (!Guid.TryParse(reader.GetString(0), out var operationId)
            || !Enum.TryParse<OutboxOperationKind>(reader.GetString(1), ignoreCase: false, out var kind)
            || !Enum.IsDefined(kind)
            || !TryParseMoment(reader.GetString(4), out var completedAt))
        {
            return null;
        }

        Guid? bookingId = null;

        if (!reader.IsDBNull(3)
            && Guid.TryParse(reader.GetString(3), out var parsedBookingId))
        {
            bookingId = parsedBookingId;
        }

        DateTimeOffset? seenAt = null;

        if (!reader.IsDBNull(5) && TryParseMoment(reader.GetString(5), out var seen))
        {
            seenAt = seen;
        }

        return new OutboxReceipt(
            operationId,
            kind,
            reader.GetString(2),
            bookingId,
            completedAt,
            seenAt);
    }

    /// <summary>
    /// Разбирает <c>conflict_json</c>; битый снимок не роняет чтение остальных строк.
    /// </summary>
    /// <remarks>
    /// Строка остаётся <c>Conflict</c> и не отправляется, но без снимка резолвер вернёт
    /// <c>false</c>: решение человека требует понятного серверного состояния, а не догадки.
    /// </remarks>
    private static OutboxConflict? ParseConflict(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<OutboxConflict>(json, ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Разбирает JSON-массив публичных кодов; битый массив — пустой список.
    /// </summary>
    private static List<string> ParseCodes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, ApiJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Привязывает владельца и операцию.
    /// </summary>
    private static Action<SqliteCommand> BindId(Guid ownerId, Guid operationId) => command =>
    {
        command.Parameters.AddWithValue("$owner", Owner(ownerId));
        command.Parameters.AddWithValue("$id", Operation(operationId));
    };

    /// <summary>
    /// Строковое представление владельца в базе.
    /// </summary>
    private static string Owner(Guid ownerId) =>
        ownerId.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Строковое представление операции в базе.
    /// </summary>
    private static string Operation(Guid operationId) =>
        operationId.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>
    /// Момент в UTC в формате <c>O</c> для сравнения строк и точного круга.
    /// </summary>
    private static string Moment(DateTimeOffset moment) =>
        moment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Разбирает момент формата <c>O</c>.
    /// </summary>
    private static bool TryParseMoment(string text, out DateTimeOffset moment) =>
        DateTimeOffset.TryParseExact(
            text,
            "O",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out moment);
}
