namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Порт HTTP регистрации привязки устройства.
/// </summary>
/// <remarks>
/// Отдельный порт, потому что клиент другой: <c>POST api/auth/quick-sign-in/devices</c> требует
/// Bearer, а проверка кода и отзыв — анонимные. Один класс реализует оба порта, но DI даёт ему
/// два разных <c>HttpClient</c>, поэтому сервис не выбирает заголовок вручную.
/// </remarks>
public interface IPinDeviceApi
{
    /// <summary>
    /// Регистрирует новую привязку: приложение само генерирует идентификатор и ключ устройства.
    /// </summary>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сгенерированная привязка.</returns>
    /// <exception cref="Api.BarberSearchApiException">Сервер отказал.</exception>
    Task<PinDevice> RegisterAsync(string pin, CancellationToken cancellationToken = default);

    /// <summary>
    /// Регистрирует код заново на существующей привязке: идентификатор и ключ устройства
    /// остаются прежними, сервер заменяет хеш кода.
    /// </summary>
    /// <param name="device">Существующая привязка.</param>
    /// <param name="pin">Новый код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Та же привязка с новым кодом на сервере.</returns>
    /// <exception cref="Api.BarberSearchApiException">Сервер отказал.</exception>
    Task<PinDevice> RegisterAsync(
        PinDevice device,
        string pin,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отзывает привязку по ключу устройства; идемпотентно.
    /// </summary>
    /// <param name="device">Привязка устройства.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="Api.BarberSearchApiException">Сервер отказал.</exception>
    Task RevokeAsync(PinDevice device, CancellationToken cancellationToken = default);
}
