using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Domain.Common.ValueObjects;

/// <summary>
/// Имя пользователя Telegram в каноническом виде.
/// </summary>
/// <remarks>
/// <para>
/// Объект-значение хранит только канонический вид: без пробелов по краям, без ведущего
/// <c>@</c> и в нижнем регистре. Telegram не различает регистр в именах пользователей, поэтому
/// <c>@Ivan_Barber</c> и <c>ivan_barber</c> — одно и то же имя; без нормализации одно имя
/// давало бы два разных значения и не находило бы себя при сравнении.
/// </para>
/// <para>
/// Имя состоит из 5..32 символов: латинские буквы, цифры и подчёркивание. Исходная строка
/// может содержать ведущий <c>@</c> — его может набрать пользователь; он снимается один раз
/// и в каноническое значение не входит.
/// </para>
/// <para>
/// Пустое значение — это «имени нет»: <see cref="Validate"/> считает <c>null</c>, пустую
/// и пробельную строку отсутствием имени и возвращает <c>null</c> без ошибки. Обязательность
/// решает вызывающий сценарий; <see cref="Create"/> требует непустое значение.
/// </para>
/// </remarks>
public sealed class TelegramUsername : IEquatable<TelegramUsername>
{
    /// <summary>
    /// Код ошибки по умолчанию для недопустимого имени.
    /// </summary>
    public const string DEFAULT_ERROR_CODE = "telegramUsername";

    private const string INVALID_MESSAGE =
        "Telegram username must be 5 to 32 characters and contain only Latin letters, digits and underscores.";

    private TelegramUsername(string value) => Value = value;

    /// <summary>
    /// Каноническое имя: без пробелов по краям, ведущего <c>@</c> и в нижнем регистре.
    /// </summary>
    public string Value { get; }

    /// <summary>
    /// Создаёт имя из произвольной записи: нормализует и проверяет длину и алфавит.
    /// </summary>
    /// <remarks>
    /// Пустое значение — ошибка: обязательность имени решает сценарий, но <see cref="Create"/>
    /// требует непустое значение, как <c>Email.Create</c>. Код ошибки передаёт вызывающий:
    /// он — часть публичного контракта операции.
    /// </remarks>
    /// <param name="value">Исходное значение; ведущий <c>@</c> допускается.</param>
    /// <param name="code">Код ошибки — часть контракта вызывающего сценария.</param>
    /// <param name="invalidField">Имя поля запроса для <c>invalidField</c> в ответе.</param>
    public static Result<TelegramUsername, Error> Create(
        string? value,
        string code = DEFAULT_ERROR_CODE,
        string invalidField = "telegramUsername")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Error.Validation(code, INVALID_MESSAGE, invalidField);
        }

        var normalized = Normalize(value);

        return IsValid(normalized)
            ? new TelegramUsername(normalized)
            : Error.Validation(code, INVALID_MESSAGE, invalidField);
    }

    /// <summary>
    /// Проверяет и нормализует необязательное имя.
    /// </summary>
    /// <remarks>
    /// Отсутствие имени — это <c>null</c>, пустая или пробельная строка: метод возвращает
    /// <c>null</c> без ошибки и <paramref name="username"/> = <c>null</c>. Любая непустая
    /// строка обязана быть корректным именем Telegram.
    /// </remarks>
    /// <param name="value">Исходное значение либо <c>null</c>.</param>
    /// <param name="code">Код ошибки — часть контракта вызывающего сценария.</param>
    /// <param name="invalidField">Имя поля запроса для <c>invalidField</c> в ответе.</param>
    /// <param name="username">
    /// Каноническое имя при успехе; <c>null</c>, если имя не задано или значение недопустимо.
    /// </param>
    /// <returns>Ошибка валидации либо <c>null</c>, если значение допустимо.</returns>
    public static Error? Validate(
        string? value,
        string code,
        string invalidField,
        out TelegramUsername? username)
    {
        username = null;

        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = Normalize(value);

        if (!IsValid(normalized))
        {
            return Error.Validation(code, INVALID_MESSAGE, invalidField);
        }

        username = new TelegramUsername(normalized);

        return null;
    }

    /// <summary>
    /// Проверяет длину и алфавит уже нормализованного имени.
    /// </summary>
    /// <remarks>
    /// Допустимы только латинские буквы, цифры и подчёркивание: <c>@</c> в каноническое
    /// значение не входит, а кириллица, дефис, точка и пробел — не часть имени Telegram.
    /// </remarks>
    /// <param name="normalizedValue">Нормализованное имя; <c>null</c> и пустая строка — не имя.</param>
    public static bool IsValid(string? normalizedValue)
    {
        if (normalizedValue is null ||
            normalizedValue.Length is < Constants.MIN_TELEGRAM_USERNAME_LENGTH
                or > Constants.MAX_TELEGRAM_USERNAME_LENGTH)
        {
            return false;
        }

        foreach (var symbol in normalizedValue)
        {
            if (!char.IsAsciiLetterOrDigit(symbol) && symbol != '_')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Приводит имя к каноническому виду: срезает пробелы по краям, снимает один ведущий
    /// <c>@</c> и переводит в нижний регистр.
    /// </summary>
    /// <param name="value">Исходное значение; <c>null</c> и пробельная строка дают пустую.</param>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim();

        if (normalized.StartsWith('@'))
        {
            normalized = normalized[1..];
        }

        return normalized.ToLowerInvariant();
    }

    /// <summary>
    /// Восстанавливает имя из значения в хранилище без проверки формата.
    /// </summary>
    /// <remarks>
    /// Нужно материализации колонки: исторические строки не должны ронять чтение, даже если
    /// записаны с ведущим <c>@</c> или в другом регистре. Значение всё равно приводится
    /// к каноническому виду, поэтому в агрегате и при сравнении лежит только он. Запись
    /// проходит через <see cref="Create"/> или <see cref="Validate"/>.
    /// </remarks>
    /// <param name="value">Значение из хранилища.</param>
    public static TelegramUsername FromStorage(string value) => new(Normalize(value));

    /// <inheritdoc />
    public bool Equals(TelegramUsername? other)
        => other is not null &&
           string.Equals(Value, other.Value, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is TelegramUsername other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
        => StringComparer.OrdinalIgnoreCase.GetHashCode(Value);

    /// <inheritdoc />
    public override string ToString() => Value;

    /// <summary>
    /// Отдаёт каноническую строку явным приведением.
    /// </summary>
    /// <param name="username">Имя пользователя Telegram.</param>
    public static explicit operator string(TelegramUsername username) => username.Value;

    public static bool operator ==(TelegramUsername? left, TelegramUsername? right)
        => object.Equals(left, right);

    public static bool operator !=(TelegramUsername? left, TelegramUsername? right)
        => !object.Equals(left, right);
}
