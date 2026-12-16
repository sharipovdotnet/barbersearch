namespace BarberSearch.Application.Notifications;

/// <summary>
/// Входящее обновление Telegram Bot API, сведённое к данным привязки чата.
/// </summary>
/// <remarks>
/// Application не видит ни <c>HttpClient</c>, ни JSON Bot API: реализация порта
/// <see cref="ITelegramUpdateReceiver"/> живёт в <c>BarberSearch.Infrastructure.Telegram</c>
/// и отдаёт уже разобранные значения. Остальные поля обновления (например,
/// <c>edited_message</c>) не нужны и в тип не попадают.
/// </remarks>
/// <param name="UpdateId">Идентификатор обновления; ключ идемпотентности <c>telegram_updates</c>.</param>
/// <param name="Message">Сообщение, если обновление — сообщение; иначе <c>null</c>.</param>
public sealed record TelegramBotUpdate(long UpdateId, TelegramBotMessage? Message);

/// <summary>
/// Сообщение Telegram, из которого нужны только текст команды и чат.
/// </summary>
/// <param name="Text">Текст сообщения; для привязки — <c>/start {code}</c>.</param>
/// <param name="Chat">Чат, из которого пришло сообщение.</param>
public sealed record TelegramBotMessage(string? Text, TelegramBotChat? Chat);

/// <summary>
/// Чат Telegram: идентификатор, по которому бот отправляет сообщения.
/// </summary>
/// <param name="Id">Идентификатор чата; хранится в настройках барбера.</param>
public sealed record TelegramBotChat(long Id);
