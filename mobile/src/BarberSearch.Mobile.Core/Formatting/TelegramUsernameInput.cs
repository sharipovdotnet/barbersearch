using BarberSearch.Domain.Common.ValueObjects;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Имя пользователя Telegram в формах: канонический вид и проверка те же, что у домена.
/// </summary>
/// <remarks>
/// <para>
/// Правило одно на сервер и приложение: <see cref="TelegramUsername"/> срезает пробелы по
/// краям, снимает один ведущий <c>@</c> и переводит в нижний регистр, а длина и алфавит
/// проверяются по каноническому значению — 5..32 латинские буквы, цифры или подчёркивание.
/// Клиент повторяет правило до отправки, чтобы ошибка встала под полем, а не общей строкой.
/// </para>
/// <para>
/// Пустое и пробельное значение — «имени нет», а не ошибка: поле необязательно во всех
/// формах. Создание получает <c>null</c>, правка — пустую строку: там <c>null</c> значит
/// «не менять», а снять сохранённое имя можно только явной пустой строкой.
/// </para>
/// </remarks>
public static class TelegramUsernameInput
{
    /// <summary>
    /// Канонический вид введённого значения: без пробелов по краям, ведущего <c>@</c>
    /// и в нижнем регистре; пустая строка означает отсутствие имени.
    /// </summary>
    /// <param name="value">Текст поля.</param>
    /// <returns>Каноническая строка либо пустая.</returns>
    public static string Normalize(string? value) => TelegramUsername.Normalize(value);

    /// <summary>
    /// Значение для запроса создания: пустое поле уходит как <c>null</c>.
    /// </summary>
    /// <param name="value">Текст поля.</param>
    /// <returns>Каноническое имя либо <c>null</c>.</returns>
    public static string? ToCreateValue(string? value) =>
        Normalize(value) is { Length: > 0 } normalized ? normalized : null;

    /// <summary>
    /// Значение для запроса правки: пустое поле уходит как пустая строка, которая снимает имя.
    /// </summary>
    /// <param name="value">Текст поля.</param>
    /// <returns>Каноническое имя либо пустая строка.</returns>
    public static string ToUpdateValue(string? value) => Normalize(value);

    /// <summary>
    /// Проверяет значение по правилу домена; пустое поле допустимо.
    /// </summary>
    /// <param name="value">Текст поля.</param>
    /// <returns><c>true</c>, если значение пустое или корректное имя Telegram.</returns>
    public static bool IsValid(string? value)
    {
        var normalized = Normalize(value);

        return normalized.Length == 0 || TelegramUsername.IsValid(normalized);
    }
}
