namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Порт хранилища ключа локальных баз.
/// </summary>
/// <remarks>
/// Приложение хранит ключ в <c>SecureStorage</c> под отдельным именем, а Core не знает о
/// платформе. Сбой платформенного хранилища реализация превращает в
/// <see cref="LocalDataUnavailableException"/> со состоянием
/// <see cref="LocalDataState.StorageUnavailable"/>: иначе исключение платформы всплыло бы в
/// UI-поток или было принято за отсутствие ключа и привело к его перегенерации поверх
/// существующих баз.
/// </remarks>
public interface ILocalDataKeyStore
{
    /// <summary>
    /// Читает сохранённый ключ.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Base64-строка ключа либо <c>null</c>, если ключа нет.</returns>
    Task<string?> TryReadAsync(CancellationToken ct = default);

    /// <summary>
    /// Сохраняет ключ.
    /// </summary>
    /// <param name="keyBase64">Base64-строка ключа.</param>
    /// <param name="ct">Токен отмены.</param>
    Task SaveAsync(string keyBase64, CancellationToken ct = default);

    /// <summary>
    /// Удаляет ключ.
    /// </summary>
    /// <remarks>
    /// Вызывается только подтверждённым сбросом локальных данных, а не выходом из аккаунта и не
    /// истечением сессии.
    /// </remarks>
    /// <param name="ct">Токен отмены.</param>
    Task RemoveAsync(CancellationToken ct = default);
}
