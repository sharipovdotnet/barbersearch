namespace BarberSearch.Application.Notifications;

/// <summary>
/// Разбор команды <c>/start {code}</c> из текста сообщения Telegram.
/// </summary>
/// <remarks>
/// Общий помощник для вебхука и polling-воркера: оба режима должны одинаково понимать
/// <c>/start</c>, <c>/start@Bot</c> и ведущие/хвостовые пробелы. Код возвращается сырым;
/// нормализует его <see cref="TelegramLinkCode"/>.
/// </remarks>
public static class TelegramStartCommand
{
    /// <summary>
    /// Достаёт код из текста <c>/start {code}</c> (в том числе <c>/start@Bot {code}</c>).
    /// </summary>
    /// <param name="text">Текст сообщения.</param>
    /// <returns>
    /// Код привязки или <c>null</c>: сообщение не <c>/start</c>, у команды нет аргумента
    /// или текста нет. На обычные сообщения бот не отвечает.
    /// </returns>
    public static string? ExtractCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            return null;
        }

        var command = parts[0];

        var isStart = command.Equals("/start", StringComparison.OrdinalIgnoreCase)
                      || command.StartsWith("/start@", StringComparison.OrdinalIgnoreCase);

        if (!isStart || parts.Length < 2)
        {
            return null;
        }

        return parts[1];
    }
}
