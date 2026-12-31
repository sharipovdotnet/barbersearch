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
/// Сообщение Telegram, из которого нужны только текст команды, чат и отправитель.
/// </summary>
/// <param name="Text">Текст сообщения; для привязки — <c>/start {code}</c>.</param>
/// <param name="Chat">Чат, из которого пришло сообщение.</param>
/// <param name="From">
/// Отправитель сообщения или <c>null</c>, если Bot API его не прислал. Для подтверждения
/// имени Telegram нужен только его <c>username</c>; остальные поля отправителя не хранятся.
/// </param>
public sealed record TelegramBotMessage(
    string? Text,
    TelegramBotChat? Chat,
    TelegramBotUser? From = null);

/// <summary>
/// Чат Telegram: идентификатор, по которому бот отправляет сообщения.
/// </summary>
/// <param name="Id">Идентификатор чата; хранится в настройках барбера.</param>
public sealed record TelegramBotChat(long Id);

/// <summary>
/// Отправитель сообщения Telegram, сведённый к имени пользователя.
/// </summary>
/// <remarks>
/// Имя нужно только для подтверждения владения именем Telegram: домен сравнивает его с
/// сохранённым именем после нормализации. Остальные данные аккаунта (идентификатор, имя
/// и фамилия) в Application не попадают — они не нужны и были бы лишними персональными данными.
/// </remarks>
/// <param name="Username">Имя пользователя без <c>@</c> в том виде, как его прислал Bot API.</param>
public sealed record TelegramBotUser(string? Username);
