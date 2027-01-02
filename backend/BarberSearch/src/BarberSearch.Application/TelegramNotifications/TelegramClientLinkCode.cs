using System.Security.Cryptography;
using System.Text;
using BarberSearch.Application.Notifications;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Одноразовый код привязки клиентского Telegram-чата и его хеш.
/// </summary>
/// <remarks>
/// <para>
/// Код — префикс <see cref="PREFIX"/> плюс обычный 32-символьный base32-код привязки: боту
/// нужно однозначно отличить клиентскую привязку от барберской (32 символа) и подтверждения
/// имени Telegram (префикс <c>V</c>, 33 символа). Префикс входит в хешируемое значение,
/// поэтому хеш клиентского кода не совпадает ни с хешем барберского кода, ни с хешем
/// подтверждения имени.
/// </para>
/// <para>
/// В базе хранится только <see cref="Hash"/> — SHA-256 в hex, нижний регистр; поиск на
/// вебхуке идёт по хешу. Нормализация одинакова при генерации, проверке формата и
/// хешировании: регистр и пробелы не должны решать, сработает код или нет.
/// </para>
/// </remarks>
public static class TelegramClientLinkCode
{
    /// <summary>
    /// Префикс клиентского кода привязки. Отличает его от барберского кода и подтверждения имени.
    /// </summary>
    public const string PREFIX = "C";

    /// <summary>
    /// Длина кода в символах: префикс и 32 символа base32.
    /// </summary>
    public const int LENGTH = 1 + TelegramLinkCode.LENGTH;

    /// <summary>
    /// Генерирует новый клиентский код привязки.
    /// </summary>
    public static string Generate()
        => PREFIX + TelegramLinkCode.Generate();

    /// <summary>
    /// Считает SHA-256 кода в hex (нижний регистр) — то, что хранится в настройках клиента.
    /// </summary>
    /// <param name="code">Код из ссылки или из сообщения боту; регистр и пробелы не важны.</param>
    public static string Hash(string code)
    {
        ArgumentNullException.ThrowIfNull(code);

        var normalized = Normalize(code);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));

        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>
    /// Отличает клиентский код привязки от барберского кода и кода подтверждения имени.
    /// </summary>
    /// <remarks>
    /// Проверяются префикс и длина: барберский код всегда 32 символа, код подтверждения имени
    /// и клиентский код — 33. Это синтаксическая проверка, а не проверка подлинности:
    /// существование кода решает поиск по хешу.
    /// </remarks>
    /// <param name="code">Код из аргумента <c>/start</c>; <c>null</c> — кода нет.</param>
    public static bool IsClientLinkCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalized = Normalize(code);

        return normalized.Length == LENGTH
               && normalized.StartsWith(PREFIX, StringComparison.Ordinal);
    }

    /// <summary>
    /// Приводит код к каноническому виду: срезает пробелы по краям и переводит в верхний регистр.
    /// </summary>
    /// <param name="code">Код в любом регистре.</param>
    public static string Normalize(string code)
    {
        ArgumentNullException.ThrowIfNull(code);

        return code.Trim().ToUpperInvariant();
    }
}
