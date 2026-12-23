using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит ключ локальных баз в <see cref="SecureStorage"/> под отдельным именем.
/// </summary>
/// <remarks>
/// <para>
/// Ключ лежит в том же защищённом хранилище, что и пара токенов, но принадлежит локальным
/// данным: очистка сессии и выход не должны его удалять. Поэтому у него собственное имя
/// <c>offline.dataKey.v1</c>, а <see cref="SecureStorageTokenStore"/> удаляет только
/// <c>auth.tokens</c> и больше не вызывает <c>RemoveAll</c>.
/// </para>
/// <para>
/// Ошибка платформенного хранилища не всплывает в UI: она превращается в
/// <see cref="LocalDataUnavailableException"/> со состоянием
/// <see cref="LocalDataState.StorageUnavailable"/>. Иначе отсутствие ключа выглядело бы как
/// «ключа нет», и провайдер перегенерировал бы его поверх существующих баз.
/// </para>
/// </remarks>
public sealed class SecureStorageLocalDataKeyStore : ILocalDataKeyStore
{
    /// <summary>
    /// Имя записи ключа в защищённом хранилище.
    /// </summary>
    public const string StorageKey = "offline.dataKey.v1";

    /// <inheritdoc />
    public async Task<string?> TryReadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            var value = await SecureStorage.Default.GetAsync(StorageKey).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Защищённое хранилище ключа локальных данных недоступно.",
                exception);
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(string keyBase64, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyBase64);
        ct.ThrowIfCancellationRequested();

        try
        {
            await SecureStorage.Default
                .SetAsync(StorageKey, keyBase64)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Ключ не сохранён: продолжать нельзя, иначе после перезапуска базы останутся без
            // ключа. Провайдер превратит это в StorageUnavailable и не откроет базу.
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось сохранить ключ локальных данных.",
                exception);
        }
    }

    /// <inheritdoc />
    public Task RemoveAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            SecureStorage.Default.Remove(StorageKey);
        }
        catch (Exception exception)
        {
            throw new LocalDataUnavailableException(
                LocalDataState.StorageUnavailable,
                "Не удалось удалить ключ локальных данных.",
                exception);
        }

        return Task.CompletedTask;
    }
}
