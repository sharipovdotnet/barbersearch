using System.Text.Json.Serialization;

namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// Сообщение Telegram, из которого берутся чат, текст команды и отправитель.
/// </summary>
/// <param name="Text">Текст сообщения; для привязки — <c>/start {code}</c>.</param>
/// <param name="Chat">Чат, из которого пришло сообщение.</param>
/// <param name="From">
/// Отправитель сообщения или <c>null</c>, если поля <c>from</c> в обновлении нет. Нужен для
/// подтверждения имени Telegram по <c>username</c>.
/// </param>
public sealed record TelegramMessage(
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("chat")] TelegramChat? Chat,
    [property: JsonPropertyName("from")] TelegramUser? From = null);
