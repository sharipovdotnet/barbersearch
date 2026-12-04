namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Хранилище привязки устройства между запусками.
/// </summary>
/// <remarks>
/// Реализация в приложении лежит поверх <c>SecureStorage</c>: <see cref="PinDevice.DeviceKey"/>
/// — секрет, и в <c>Preferences</c> ему места нет. Повреждённая запись считается отсутствием
/// привязки, как и у пары токенов, — приложение не должно падать на старте после
/// восстановления из резервной копии.
/// </remarks>
public interface IPinDeviceStore
{
    /// <summary>
    /// Читает привязку.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Привязка или <c>null</c>, если её нет.</returns>
    Task<PinDevice?> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает привязку, заменяя прежнюю.
    /// </summary>
    /// <param name="device">Привязка устройства.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task SaveAsync(PinDevice device, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет привязку, не трогая ни настройки, ни сессию в памяти.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task ClearAsync(CancellationToken cancellationToken = default);
}
