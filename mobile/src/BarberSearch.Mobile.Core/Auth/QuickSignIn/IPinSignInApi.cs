namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Порт HTTP входа по коду: проверка кода и отзыв привязки.
/// </summary>
/// <remarks>
/// <para>
/// Вызовы идут на анонимном клиенте: <see cref="UnlockAsync"/> — потому что сессии ещё нет, а
/// <see cref="RevokeAsync"/> — потому что полномочие на отзыв даёт ключ устройства, и отзывать
/// привязку можно с карточки «Профиля», где сессии тоже нет. Регистрация устройства — на
/// авторизованном клиенте, см. <see cref="IPinDeviceApi"/>.
/// </para>
/// <para>
/// <see cref="RegisterAsync"/> объявлен здесь ради полноты порта и тестов сервиса; рабочий
/// сервис берёт его из <see cref="IPinDeviceApi"/>, чтобы запрос ушёл с Bearer.
/// </para>
/// </remarks>
public interface IPinSignInApi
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
    /// Проверяет код на сервере.
    /// </summary>
    /// <param name="device">Привязка устройства.</param>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Разобранный итог; сетевые сбои не бросают, а дают <see cref="PinUnlockResult.Unavailable"/>.</returns>
    Task<PinUnlockResult> UnlockAsync(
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
