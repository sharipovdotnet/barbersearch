namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Результат нормализации телефона: текст поля и позиция курсора в нём.
/// </summary>
/// <param name="Text">Текст, который должен стоять в поле.</param>
/// <param name="CaretPosition">Позиция курсора сразу после нормализованного текста.</param>
public readonly record struct PhoneInputEdit(string Text, int CaretPosition);

/// <summary>
/// Ввод телефона в формах: дописывает код страны, пока человек набирает номер.
/// </summary>
/// <remarks>
/// <para>
/// Правило одно и то же для любой привычной записи российского мобильного: набранное
/// <c>9991234567</c> превращается в <c>+79991234567</c>, локальная <c>8 (999) 123-45-67</c>
/// — в <c>+7 (999) 123-45-67</c>, а <c>7 999 123-45-67</c> получает недостающий <c>+</c>.
/// Уже начатая запись с <c>+</c> не меняется: человек мог вставить номер из буфера или
/// стереть цифру в середине, и переформатирование переставило бы курсор.
/// </para>
/// <para>
/// Пустая строка и строка из пробелов нормализуются в одно начало <c>+7</c>: «номера ещё
/// нет» — это состояние формы, а не номер, и обязательность решает вызывающий код.
/// Разделители внутри номера сохраняются, поэтому <c>+7 (999) 123-45-67</c> остаётся
/// читаемым.
/// </para>
/// </remarks>
public static class PhoneInput
{
    /// <summary>
    /// Код страны, который дописывается к номеру без него.
    /// </summary>
    public const string CountryCode = "+7";

    /// <summary>
    /// Нестираемое начало поля «Телефон»: только код страны. Девятку первой цифры
    /// мобильного человек набирает сам, поэтому <c>+79</c> здесь уже не стоит.
    /// </summary>
    public const string MobilePrefix = "+7";

    /// <summary>
    /// Длина <see cref="MobilePrefix"/> в символах: столько же занимает нестираемое начало поля.
    /// </summary>
    public const int MobilePrefixLength = 2;

    /// <summary>
    /// Сколько цифр национальной части помещается в номер: одна из одиннадцати уже занята
    /// кодом страны, остальные десять начинаются с девятки.
    /// </summary>
    private const int NationalDigitsLength = 10;

    /// <summary>
    /// Дописывает <c>+7</c>, если человек начал номер с национальной части.
    /// </summary>
    /// <param name="value">Текст поля телефона.</param>
    /// <returns>Текст с кодом страны либо исходное значение, если оно пустое.</returns>
    public static string EnsureCountryCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value ?? string.Empty;
        }

        // Ведущие пробелы ничего не значат для номера и только мешают распознать первую
        // цифру; хвостовые остаются, чтобы набор с разделителем не дёргал курсор.
        var number = value.TrimStart();

        if (number.StartsWith('+'))
        {
            return number;
        }

        return number[0] switch
        {
            // «8 (999) …» — та же национальная запись, только с местной восьмёркой.
            '8' => string.Concat(CountryCode, number[1..]),

            // «7 999 …» — код страны без плюса.
            '7' => string.Concat('+', number),

            // «9991234567» — самая частая запись: дописываем код страны и получаем +7999…
            _ => string.Concat(CountryCode, number),
        };
    }

    /// <summary>
    /// Приводит мобильный номер к скелету <c>+7XXXXXXXXXX</c> и возвращает позицию курсора.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Поле «Телефон» на телефоне — обычный <c>Entry</c> с телефонной клавиатурой, без маски:
    /// разделители только мешали бы курсору, поэтому из значения берутся одни цифры.
    /// Национальная часть — десять цифр, начинающихся с девятки. Без начала <c>+7</c> ведущая
    /// <c>7</c> или <c>8</c> — это код страны или местная восьмёрка, поэтому она отбрасывается
    /// и у неполной записи: <c>8</c> и <c>7</c> остаются пустым полем. Если цифр после этого
    /// больше десяти, снимается ещё одна ведущая <c>7</c>/<c>8</c> или <c>9</c> перед ними:
    /// так сворачиваются вставленный целиком номер в уже начатое поле и девятка, набранная
    /// человеком перед вставкой.
    /// </para>
    /// <para>
    /// В поле всегда стоит начало настоящего номера, поэтому <c>+7</c> нельзя стереть:
    /// пустое значение нормализуется в него же. Курсор пересчитывается по числу цифр слева
    /// от него, а не по длине строки: после подстановки начала или отбрасывания разделителей
    /// старый индекс указывал бы в другое место. Если текст уже нормализован, курсор не
    /// трогается — иначе набор в конце номера дёргался бы.
    /// </para>
    /// </remarks>
    /// <param name="value">Текст поля; <c>null</c> считается пустым.</param>
    /// <param name="caretPosition">Позиция курсора в исходном тексте.</param>
    /// <returns>Нормализованный текст и позиция курсора в нём.</returns>
    public static PhoneInputEdit NormalizeMobile(string? value, int caretPosition)
    {
        var raw = value ?? string.Empty;
        var rest = ReadNationalDigits(raw, out var dropped);
        var normalized = string.Concat(MobilePrefix, rest);

        if (string.Equals(normalized, raw, StringComparison.Ordinal))
        {
            return new PhoneInputEdit(raw, caretPosition);
        }

        var caret = Math.Clamp(caretPosition, 0, raw.Length);
        var digitsBefore = 0;

        for (var index = 0; index < caret; index++)
        {
            if (IsAsciiDigit(raw[index]))
            {
                digitsBefore++;
            }
        }

        var restBefore = Math.Clamp(digitsBefore - dropped, 0, rest.Length);

        return new PhoneInputEdit(normalized, MobilePrefixLength + restBefore);
    }

    /// <summary>
    /// В значении есть цифры национальной части, а не только начало <c>+7</c>.
    /// </summary>
    /// <remarks>
    /// Проверка идёт по цифрам, а не по префиксу строки: значение могло прийти из модели без
    /// <c>+</c> («9991234567») или с местной восьмёркой. <c>+7</c> — это ещё пустое поле, а
    /// <c>+79</c> уже содержит первую цифру национальной части, которую человек набрал сам.
    /// </remarks>
    /// <param name="value">Текст поля; <c>null</c> считается пустым.</param>
    /// <returns><c>true</c>, если после начала осталась хотя бы одна цифра.</returns>
    public static bool HasNationalDigits(string? value) =>
        ReadNationalDigits(value ?? string.Empty, out _).Length > 0;

    /// <summary>
    /// Оставляет цифры национальной части: отбрасывает начало <c>+7</c>, вставленный целиком
    /// номер или местную восьмёрку и обрезает остаток до десяти цифр.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Правило повторяет веб (<c>frontend/src/lib/phone.ts</c>): код страны уже стоит в поле
    /// префиксом, поэтому из него вычитается ровно одна цифра. Начало <c>+7</c> снимается
    /// первым, поэтому его <c>7</c> не путается с кодом страны внутри вставленного номера:
    /// <c>+7+7999…</c> сворачивается в один номер. Без начала первая <c>7</c>/<c>8</c> — это
    /// код страны или местная восьмёрка, и она отбрасывается даже у короткой записи:
    /// <c>8</c> и <c>7</c> остаются пустым полем.
    /// </para>
    /// <para>
    /// Если цифр всё ещё больше десяти, повторно снимается ведущая <c>7</c>/<c>8</c>
    /// (вставленный номер в уже начатое поле) либо пара <c>9</c> + <c>7</c>/<c>8</c> — это
    /// набранная вручную девятка плюс вставленный целиком номер. Каждая пропущенная цифра
    /// считается отброшенной: по ней пересчитывается курсор.
    /// </para>
    /// </remarks>
    /// <param name="raw">Исходный текст поля.</param>
    /// <param name="dropped">Сколько ведущих цифр отброшено как начало поля и код страны.</param>
    /// <returns>До десяти цифр национальной части.</returns>
    private static string ReadNationalDigits(string raw, out int dropped)
    {
        var prefixLength = 0;

        if (raw.StartsWith(MobilePrefix, StringComparison.Ordinal))
        {
            // Семёрка начала поля — такая же служебная цифра, как код страны во вставленном
            // номере: в национальную часть она не входит и в пересчёте курсора считается
            // отброшенной.
            prefixLength = MobilePrefix.Length;
        }

        var digits = new char[raw.Length - prefixLength];
        var count = 0;

        for (var index = prefixLength; index < raw.Length; index++)
        {
            if (IsAsciiDigit(raw[index]))
            {
                digits[count++] = raw[index];
            }
        }

        var start = 0;

        // Значение без префикса могло прийти из модели: «8…» — местная запись, «7…» —
        // код страны без плюса. Национальная часть начинается с девятки, поэтому такие
        // ведущие цифры — не её первая цифра.
        if (prefixLength == 0 && count > 0 && digits[0] is '7' or '8')
        {
            start = 1;
        }

        while (count - start > NationalDigitsLength)
        {
            if (digits[start] is '7' or '8')
            {
                // Вставленный целиком номер в уже начатое поле: +7 + 7999… .
                start++;
                continue;
            }

            if (digits[start] == '9'
                && start + 1 < count
                && digits[start + 1] is '7' or '8')
            {
                // Набранная вручную девятка перед вставленным номером: 9 + 7999… .
                // Пара отбрасывается целиком, как в веб-реализации.
                start += 2;
                continue;
            }

            break;
        }

        dropped = (prefixLength > 0 ? 1 : 0) + start;

        return new string(digits, start, Math.Min(count - start, NationalDigitsLength));
    }

    /// <summary>
    /// Проверяет, что символ — цифра именно ASCII: телефонная клавиатура присылает только их,
    /// а <c>char.IsDigit</c> пропустил бы ещё и арабско-индийские.
    /// </summary>
    /// <param name="symbol">Проверяемый символ.</param>
    /// <returns><c>true</c> для <c>0</c>–<c>9</c>.</returns>
    private static bool IsAsciiDigit(char symbol) => symbol is >= '0' and <= '9';
}
