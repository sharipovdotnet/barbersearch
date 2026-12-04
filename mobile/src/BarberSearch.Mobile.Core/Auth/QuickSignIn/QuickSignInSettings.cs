namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Настройки быстрого входа, переживающие перезапуск.
/// </summary>
/// <remarks>
/// <para>
/// Лежат в <c>Preferences</c> под ключом <c>barbersearch.quicksignin</c>, как язык и тема.
/// Секретов здесь нет: email и имя нужны карточке «Профиля» до разблокировки, когда сети ещё
/// нет, а счётчик неудач обязан пережить перезапуск — иначе правило трёх попыток обходилось бы
/// двумя касаниями по кнопке «домой».
/// </para>
/// <para>
/// <see cref="BlockedNotice"/> хранит причину «отключено после трёх попыток», чтобы форма входа
/// её показала; флаг снимается следующим успешным входом.
/// </para>
/// </remarks>
public sealed record QuickSignInSettings
{
    /// <summary>
    /// Быстрый вход включён человеком.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Email из аккаунта на момент включения — подставляется в форму входа.
    /// </summary>
    public string? Email { get; init; }

    /// <summary>
    /// Имя из аккаунта на момент включения — подпись «Вы вошли как …» на карточке.
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// Сколько подтверждений подряд не удалось; сбрасывается успехом.
    /// </summary>
    public int FailedAttempts { get; init; }

    /// <summary>
    /// Привязка уничтожена политикой трёх попыток: форма входа объясняет это человеку.
    /// </summary>
    public bool BlockedNotice { get; init; }
}
