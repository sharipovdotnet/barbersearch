using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Подписи кнопки-глаза в полях пароля.
/// </summary>
/// <remarks>
/// <para>
/// Строки взяты из словаря входа и смены пароля веба и живут в английском каталоге
/// (<c>Localization/messages/en.json</c>): ключ — русский исходный текст, как у остальных
/// подписей. Контрол <c>Controls/PasswordEntry</c> не хранит русский текст у себя.
/// </para>
/// <para>
/// Подпись называет действие, а не состояние: пока пароль скрыт, кнопка обещает «Показать
/// пароль», после нажатия — «Скрыть пароль». Так её читает скринридер, и так человек понимает,
/// что произойдёт по нажатию.
/// </para>
/// </remarks>
public static class PasswordVisibilityText
{
    /// <summary>
    /// Подпись кнопки, когда пароль скрыт.
    /// </summary>
    public static string Show => Loc.T("Показать пароль");

    /// <summary>
    /// Подпись кнопки, когда пароль виден.
    /// </summary>
    public static string Hide => Loc.T("Скрыть пароль");

    /// <summary>
    /// Подпись кнопки для текущего состояния поля.
    /// </summary>
    /// <param name="isPasswordVisible"><c>true</c> — символы пароля видны.</param>
    /// <returns>Локализованная подпись действия.</returns>
    public static string Description(bool isPasswordVisible) =>
        isPasswordVisible ? Hide : Show;
}
