namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Хранилище <see cref="QuickSignInIntent"/> между запусками и выходами.
/// </summary>
/// <remarks>
/// Чтение синхронное, как у настроек обоих режимов: решение «показать предложение» принимается
/// при раскладке уже загруженного профиля, а <c>Preferences</c> на обеих платформах читается
/// из памяти без ввода-вывода. Секретов здесь нет, поэтому порт не требует защищённого хранилища.
/// </remarks>
public interface IQuickSignInIntentStore
{
    /// <summary>
    /// Читает запомненный выбор; повреждённая запись считается отсутствующей.
    /// </summary>
    /// <returns>Намерение или <c>null</c>.</returns>
    QuickSignInIntent? Read();

    /// <summary>
    /// Записывает намерение целиком, заменяя прежнее.
    /// </summary>
    /// <param name="intent">Новый выбор.</param>
    void Write(QuickSignInIntent intent);

    /// <summary>
    /// Забывает выбор: человек выключил режим, отказался от предложения или сменил аккаунт.
    /// </summary>
    void Clear();
}
