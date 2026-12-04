namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Хранилище <see cref="PinSignInSettings"/> между запусками.
/// </summary>
/// <remarks>
/// Чтение синхронное, как у <see cref="IQuickSignInSettingsStore"/>: настройки нужны
/// синхронным свойствам экрана (<c>IsEnabled</c>, <c>AttemptsLeft</c>), а <c>Preferences</c>
/// на обеих платформах читается из памяти без ввода-вывода.
/// </remarks>
public interface IPinSignInSettingsStore
{
    /// <summary>
    /// Читает настройки; повреждённая запись считается настройками по умолчанию.
    /// </summary>
    /// <returns>Настройки или значения по умолчанию.</returns>
    PinSignInSettings Read();

    /// <summary>
    /// Записывает настройки целиком.
    /// </summary>
    /// <param name="settings">Новые настройки.</param>
    void Write(PinSignInSettings settings);
}
