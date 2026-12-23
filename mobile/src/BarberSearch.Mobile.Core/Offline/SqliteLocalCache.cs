using System.Globalization;
using System.Text.Json;
using BarberSearch.Mobile.Core.Api;
using Microsoft.Data.Sqlite;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Локальный кэш в файле SQLite в приватной папке приложения.
/// </summary>
/// <remarks>
/// <para>
/// Одна таблица <c>cache_entry</c>: ключ, JSON значения в настройках <see cref="ApiJson"/> и
/// момент записи UTC. Таблица создаётся лениво при первом обращении, поэтому недоступный
/// путь не роняет конструктор и старт приложения — он превращается в промахи чтения и
/// проигнорированные записи.
/// </para>
/// <para>
/// Все операции сериализованы семафором: чтения идут из UI и таймеров, а SQLite не любит
/// одновременные записи из одного процесса. Соединение открывается на операцию и закрывается
/// после неё; файл переживает перезапуск процесса.
/// </para>
/// </remarks>
public sealed class SqliteLocalCache : ILocalCache, IDisposable
{
    private const string CreateTableSql = """
        CREATE TABLE IF NOT EXISTS cache_entry (
            key      TEXT NOT NULL PRIMARY KEY,
            payload  TEXT NOT NULL,
            saved_at TEXT NOT NULL
        );
        """;

    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _initialized;

    /// <summary>
    /// Создаёт хранилище поверх фабрики зашифрованных соединений.
    /// </summary>
    /// <param name="connectionFactory">
    /// Фабрика, которая применяет ключ и отдаёт соединение с базой кэша.
    /// </param>
    /// <param name="timeProvider">Часы для момента сохранения записи.</param>
    public SqliteLocalCache(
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
    /// <remarks>
    /// Хранилище живёт столько же, сколько приложение (singleton в композиционном корне),
    /// поэтому метод нужен контейнеру и тестам, а не рабочему коду: держать семафор без
    /// владельца — утечка.
    /// </remarks>
    public void Dispose() => _gate.Dispose();

    /// <inheritdoc />
    public async Task<CacheEntry<T>?> ReadAsync<T>(
        string key,
        CancellationToken cancellationToken = default)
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

                var payload = string.Empty;
                var savedAtText = string.Empty;

                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT payload, saved_at FROM cache_entry WHERE key = $key;";
                    command.Parameters.AddWithValue("$key", key);

                    using var reader = await command
                        .ExecuteReaderAsync(cancellationToken)
                        .ConfigureAwait(false);

                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return null;
                    }

                    payload = reader.GetString(0);
                    savedAtText = reader.GetString(1);
                }

                if (!DateTimeOffset.TryParseExact(
                        savedAtText,
                        "O",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var savedAt))
                {
                    await DeleteAsync(connection, key, cancellationToken).ConfigureAwait(false);

                    return null;
                }

                try
                {
                    var value = JsonSerializer.Deserialize<T>(payload, ApiJson.Options);

                    return new CacheEntry<T>(value!, savedAt);
                }
                catch (JsonException)
                {
                    // Битый JSON — не ошибка экрана, а промах; запись больше не пригодится.
                    await DeleteAsync(connection, key, cancellationToken).ConfigureAwait(false);

                    return null;
                }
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
            // Недоступная база или диск — промах чтения; следующий вызов попробует снова.
            _initialized = false;

            return null;
        }
    }

    /// <inheritdoc />
    public async Task WriteAsync<T>(
        string key,
        T value,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var payload = JsonSerializer.Serialize(value, ApiJson.Options);
            var savedAt = _timeProvider.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO cache_entry (key, payload, saved_at)
                    VALUES ($key, $payload, $savedAt)
                    ON CONFLICT(key) DO UPDATE SET
                        payload = excluded.payload,
                        saved_at = excluded.saved_at;
                    """;
                command.Parameters.AddWithValue("$key", key);
                command.Parameters.AddWithValue("$payload", payload);
                command.Parameters.AddWithValue("$savedAt", savedAt);

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
            // Запись — необязательная: сбой сериализации или диска не ломает чтение.
            _initialized = false;
        }
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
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

                await DeleteAsync(connection, key, cancellationToken).ConfigureAwait(false);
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
        }
    }

    /// <inheritdoc />
    public async Task ClearUserDataAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                using var command = connection.CreateCommand();
                command.CommandText =
                    "DELETE FROM cache_entry WHERE substr(key, 1, length($prefix)) = $prefix;";
                command.Parameters.AddWithValue("$prefix", CacheKeys.UserPrefix);

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
        }
    }

    /// <inheritdoc />
    public async Task<int> RemoveOlderThanAsync(
        string? keyPrefix,
        TimeSpan maxAge,
        CancellationToken cancellationToken = default)
    {
        if (maxAge < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxAge),
                maxAge,
                "Возраст удаляемых записей не может быть отрицательным.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var cutoff = _timeProvider.GetUtcNow() - maxAge;

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await using var connection = await OpenInitializedAsync(cancellationToken)
                    .ConfigureAwait(false);

                using var command = connection.CreateCommand();
                command.CommandText = """
                    DELETE FROM cache_entry
                    WHERE saved_at < $cutoff
                      AND ($prefix IS NULL
                           OR substr(key, 1, length($prefix)) = $prefix);
                    """;
                command.Parameters.AddWithValue(
                    "$cutoff",
                    cutoff.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue(
                    "$prefix",
                    keyPrefix is null ? DBNull.Value : keyPrefix);

                return await command
                    .ExecuteNonQueryAsync(cancellationToken)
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
            // Очистка — необязательная: недоступная база даёт ноль удалённых записей.
            _initialized = false;

            return 0;
        }
    }

    /// <summary>
    /// Открывает соединение и при первом обращении создаёт таблицу.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Открытое соединение.</returns>
    private async Task<SqliteConnection> OpenInitializedAsync(CancellationToken cancellationToken)
    {
        var connection = await _connectionFactory
            .OpenAsync(LocalDatabase.Cache, cancellationToken)
            .ConfigureAwait(false);
        var keep = false;

        try
        {
            if (!_initialized)
            {
                using var command = connection.CreateCommand();
                command.CommandText = CreateTableSql;

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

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
    /// Удаляет запись по ключу.
    /// </summary>
    /// <param name="connection">Открытое соединение.</param>
    /// <param name="key">Ключ записи.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private static async Task DeleteAsync(
        SqliteConnection connection,
        string key,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cache_entry WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
