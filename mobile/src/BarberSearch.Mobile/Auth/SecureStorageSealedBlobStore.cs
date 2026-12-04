using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Хранит запечатанный блоб в <see cref="SecureStorage"/>.
/// </summary>
/// <remarks>
/// Блоб — уже шифротекст, поэтому отдельного подтверждения ему не нужно: диалог открывает ключ
/// данных, а не читает эту запись. <c>SecureStorage</c> выбран потому, что правила
/// <c>backup_rules.xml</c> уже исключают его из резервных копий, и потому, что здесь же раньше
/// лежала пара — отдельного хранилища ради одного значения не появляется. Повреждённая запись
/// считается отсутствием блоба, как и в <see cref="SecureStorageTokenStore"/>.
/// </remarks>
public sealed class SecureStorageSealedBlobStore : ISealedBlobStore
{
    /// <summary>
    /// Ключ записи; префикс отделяет блоб от пары и настроек уведомлений.
    /// </summary>
    private const string StorageKey = "auth.quick.sealed";

    /// <inheritdoc />
    public async Task<string?> GetAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await SecureStorage.Default.GetAsync(StorageKey).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Значение повреждено или ключ шифрования потерян: блоба нет, мусор убираем.
            Remove();

            return null;
        }
    }

    /// <inheritdoc />
    public async Task SetAsync(string blob, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(blob);

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await SecureStorage.Default.SetAsync(StorageKey, blob).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Сбой записи не должен ронять экран: пара всё равно живёт в памяти до перезапуска,
            // а на следующем старте человек войдёт по паролю.
        }
    }

    /// <inheritdoc />
    public Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Remove();

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrEmpty(await GetAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Удаляет запись, не трогая остальное содержимое хранилища.
    /// </summary>
    private static void Remove()
    {
        try
        {
            SecureStorage.Default.Remove(StorageKey);
        }
        catch (Exception)
        {
            // Устройство без рабочего хранилища: удалять нечего.
        }
    }
}
