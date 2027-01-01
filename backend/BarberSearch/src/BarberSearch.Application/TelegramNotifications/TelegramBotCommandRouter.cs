using BarberSearch.Application.TelegramVerifications;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Команда бота, разобранная по аргументу <c>/start {code}</c>.
/// </summary>
public enum TelegramBotCommand
{
    /// <summary>
    /// Кода нет (обычное сообщение или <c>/start</c> без аргумента): бот молчит.
    /// </summary>
    None,

    /// <summary>
    /// Барберский код привязки (32 символа) либо неизвестный код — обратная совместимость.
    /// </summary>
    LinkBarber,

    /// <summary>
    /// Клиентский код привязки (33 символа, префикс <c>C</c>).
    /// </summary>
    LinkClient,

    /// <summary>
    /// Код подтверждения имени Telegram (33 символа, префикс <c>V</c>).
    /// </summary>
    VerifyUsername
}

/// <summary>
/// Однозначная маршрутизация команды <c>/start {code}</c> для вебхука и polling-воркера.
/// </summary>
/// <remarks>
/// Маршрут определяется только синтаксисом аргумента: 32 символа — барберская привязка,
/// 33 символа с префиксом <c>V</c> — подтверждение имени, 33 символа с префиксом <c>C</c> —
/// клиентская привязка. Всё остальное (включая 33 символа с другим префиксом) уходит в
/// барберский обработчик и получает его «Код устарел…»: так старые и мусорные коды не
/// меняют наблюдаемое поведение. Отсутствие кода — <see cref="TelegramBotCommand.None"/>.
/// </remarks>
public static class TelegramBotCommandRouter
{
    /// <summary>
    /// Определяет команду по аргументу <c>/start</c>.
    /// </summary>
    /// <param name="code">Аргумент команды или <c>null</c>, если его нет.</param>
    public static TelegramBotCommand Route(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return TelegramBotCommand.None;
        }

        if (TelegramVerificationCode.IsVerificationCode(code))
        {
            return TelegramBotCommand.VerifyUsername;
        }

        return TelegramClientLinkCode.IsClientLinkCode(code)
            ? TelegramBotCommand.LinkClient
            : TelegramBotCommand.LinkBarber;
    }
}
