using System.Security.Cryptography;
using System.Text;
using BarberSearch.Application.Notifications;

namespace BarberSearch.Application.TelegramVerifications;

/// <summary>
/// Одноразовый код подтверждения владения именем Telegram и его хеш.
/// </summary>
/// <remarks>
/// <para>
/// Код — префикс <see cref="PREFIX"/> плюс обычный 32-символьный base32-код привязки: боту
/// нужно однозначно отличить подтверждение имени от привязки чата, а длина кода привязки
/// (<see cref="TelegramLinkCode.LENGTH"/>) остаётся прежней. Префикс входит в хешируемое
/// значение, поэтому хеш кода подтверждения не совпадает с хешем кода привязки.
/// </para>
/// <para>
/// Случайность — криптографическая (<see cref="RandomNumberGenerator"/> внутри
/// <see cref="TelegramLinkCode.Generate"/>): код даёт право подтвердить владение именем.
/// В базе хранится только <see cref="Hash"/> — SHA-256 в hex, нижний регистр; поиск на вебхуке
/// идёт по хешу. Нормализация одинакова при генерации, проверке формата и хешировании:
/// регистр и пробелы не должны решать, сработает код или нет.
/// </para>
/// </remarks>
public static class TelegramVerificationCode
{
    /// <summary>
    /// Префикс кода подтверждения имени. Отличает его от кода привязки чата.
    /// </summary>
    public const string PREFIX = "V";

    /// <summary>
    /// Длина кода в символах: префикс и 32 символа base32.
    /// </summary>
    public const int LENGTH = 1 + TelegramLinkCode.LENGTH;

    /// <summary>
    /// Генерирует новый код подтверждения имени.
    /// </summary>
    public static string Generate()
        => PREFIX + TelegramLinkCode.Generate();

    /// <summary>
    /// Считает SHA-256 кода в hex (нижний регистр) — то, что хранится в агрегате.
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
    /// Отличает код подтверждения имени от кода привязки чата.
    /// </summary>
    /// <remarks>
    /// Проверяются префикс и длина: код привязки всегда 32 символа, код подтверждения — 33,
    /// поэтому маршрут бота однозначен. Это синтаксическая проверка, а не проверка подлинности:
    /// существование кода решает поиск по хешу.
    /// </remarks>
    /// <param name="code">Код из аргумента <c>/start</c>; <c>null</c> — кода нет.</param>
    public static bool IsVerificationCode(string? code)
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
