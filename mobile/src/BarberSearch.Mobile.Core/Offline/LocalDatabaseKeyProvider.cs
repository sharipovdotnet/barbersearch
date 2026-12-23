using System.Security.Cryptography;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Разрешает ключ локальных баз, создавая его только на чистой установке или при миграции
/// незашифрованных баз.
/// </summary>
/// <remarks>
/// <para>
/// Ключ — 32 случайных байта из <see cref="RandomNumberGenerator"/>, а не пароль и не вывод из
/// идентификатора устройства. В <c>SecureStorage</c> он хранится в base64, SQLCipher получает
/// его как raw hex.
/// </para>
/// <para>
/// Ключ создаётся только если его нет и ни одна существующая база не зашифрована. Если
/// зашифрованная база есть, а ключа нет, возвращается <see cref="LocalDataState.KeyMissing"/>:
/// новый ключ поверх старых данных сделал бы их вечно нечитаемыми. При наличии только
/// незашифрованных баз ключ создаётся — без него миграция невозможна.
/// </para>
/// <para>
/// Провайдер не логирует и не возвращает ключ в тексте ошибок; наружу выходят только
/// состояние и сам ключ для фабрики.
/// </para>
/// </remarks>
public sealed class LocalDatabaseKeyProvider : IDisposable
{
    private const int KeyLength = 32;

    private readonly LocalDataPaths _paths;
    private readonly ILocalDataKeyStore _keyStore;
    private readonly ILocalDataLog? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Создаёт провайдер ключа.
    /// </summary>
    /// <param name="paths">Пути трёх баз: по ним проверяется наличие зашифрованной базы.</param>
    /// <param name="keyStore">Хранилище ключа.</param>
    /// <param name="log">Обезличенный журнал; может отсутствовать.</param>
    public LocalDatabaseKeyProvider(
        LocalDataPaths paths,
        ILocalDataKeyStore keyStore,
        ILocalDataLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(keyStore);

        _paths = paths;
        _keyStore = keyStore;
        _log = log;
    }

    /// <summary>
    /// Возвращает ключ, создавая его при необходимости, либо состояние, объясняющее отказ.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Состояние и ключ, если он готов.</returns>
    /// <remarks>
    /// Метод single-flight: два одновременных вызова не создадут два разных ключа. Сбой
    /// платформенного хранилища не пробрасывается как исключение платформы, а превращается в
    /// <see cref="LocalDataState.StorageUnavailable"/>.
    /// </remarks>
    public async Task<LocalDatabaseKeyResolution> ResolveAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        await _gate.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            string? stored;

            try
            {
                stored = await _keyStore.TryReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                Log(LocalDataState.StorageUnavailable, "storageUnavailable");

                return new LocalDatabaseKeyResolution(
                    LocalDataState.StorageUnavailable,
                    Key: null);
            }

            if (!string.IsNullOrEmpty(stored))
            {
                if (!TryDecode(stored, out var existing))
                {
                    Log(LocalDataState.KeyInvalid, "invalidFormat");

                    return new LocalDatabaseKeyResolution(LocalDataState.KeyInvalid, Key: null);
                }

                Log(LocalDataState.Ready, "existing");

                return new LocalDatabaseKeyResolution(LocalDataState.Ready, existing);
            }

            bool encryptedExists;

            try
            {
                encryptedExists = LocalDataPaths.Databases.Any(database =>
                    LocalDataFileInspector.Classify(_paths.For(database))
                        == LocalDataFileKind.Encrypted);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                Log(LocalDataState.StorageUnavailable, "inspectFailed");

                return new LocalDatabaseKeyResolution(
                    LocalDataState.StorageUnavailable,
                    Key: null);
            }

            if (encryptedExists)
            {
                // Зашифрованная база без ключа: новый ключ её не откроет, поэтому не создаём.
                Log(LocalDataState.KeyMissing, "missing");

                return new LocalDatabaseKeyResolution(LocalDataState.KeyMissing, Key: null);
            }

            var bytes = new byte[KeyLength];
            RandomNumberGenerator.Fill(bytes);
            var base64 = Convert.ToBase64String(bytes);

            try
            {
                await _keyStore.SaveAsync(base64, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Ключ не сохранён: продолжать нельзя, иначе база останется без ключа после
                // перезапуска. Новая попытка создаст ключ заново, старых шифрованных баз нет.
                Log(LocalDataState.StorageUnavailable, "saveFailed");

                return new LocalDatabaseKeyResolution(
                    LocalDataState.StorageUnavailable,
                    Key: null);
            }

            Log(LocalDataState.Ready, "created");

            return new LocalDatabaseKeyResolution(
                LocalDataState.Ready,
                new LocalDatabaseKey(base64, bytes));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Декодирует сохранённую base64-строку в ключ нужной длины.
    /// </summary>
    /// <param name="keyBase64">Сохранённое значение.</param>
    /// <param name="key">Декодированный ключ.</param>
    /// <returns><c>true</c>, если строка — корректный ключ из 32 байт.</returns>
    private static bool TryDecode(string keyBase64, out LocalDatabaseKey key)
    {
        try
        {
            var bytes = Convert.FromBase64String(keyBase64.Trim());

            if (bytes.Length != KeyLength)
            {
                key = null!;

                return false;
            }

            key = new LocalDatabaseKey(Convert.ToBase64String(bytes), bytes);

            return true;
        }
        catch (FormatException)
        {
            key = null!;

            return false;
        }
    }

    /// <summary>
    /// Освобождает семафор провайдера.
    /// </summary>
    /// <remarks>
    /// Провайдер — singleton приложения, поэтому метод нужен контейнеру и тестам.
    /// </remarks>
    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// Пишет обезличенное событие о ключе.
    /// </summary>
    /// <param name="state">Состояние.</param>
    /// <param name="outcome">Короткий исход.</param>
    private void Log(LocalDataState state, string outcome)
    {
        if (_log is null)
        {
            return;
        }

        try
        {
            _log.Record(new LocalDataLogEntry(
                LocalDataLogEvent.Key,
                State: state,
                Outcome: outcome));
        }
        catch (Exception)
        {
            // Журнал не влияет на разрешение ключа.
        }
    }
}
