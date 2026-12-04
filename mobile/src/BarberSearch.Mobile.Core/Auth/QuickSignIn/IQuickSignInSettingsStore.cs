namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Хранилище <see cref="QuickSignInSettings"/> между запусками.
/// </summary>
/// <remarks>
/// Чтение синхронное: настройки нужны синхронным свойствам экрана
/// (<c>HasSealedSession</c>, <c>AttemptsLeft</c>), а <c>Preferences</c> на обеих платформах
/// читается из памяти без ввода-вывода.
/// </remarks>
public interface IQuickSignInSettingsStore
{
    /// <summary>
    /// Читает настройки; повреждённая запись считается «как есть».
    /// </summary>
    /// <returns>Настройки или значения по умолчанию.</returns>
    QuickSignInSettings Read();

    /// <summary>
    /// Записывает настройки целиком.
    /// </summary>
    /// <param name="settings">Новые настройки.</param>
    void Write(QuickSignInSettings settings);
}
