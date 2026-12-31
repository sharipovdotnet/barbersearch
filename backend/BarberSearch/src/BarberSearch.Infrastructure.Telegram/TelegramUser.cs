using System.Text.Json.Serialization;

namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// Отправитель сообщения Telegram, из которого берётся только имя пользователя.
/// </summary>
/// <remarks>
/// Остальные поля <c>from</c> (идентификатор, имя, фамилия) не разбираются: для подтверждения
/// владения именем нужен только <c>username</c>, а лишние персональные данные в Application
/// не передаются.
/// </remarks>
/// <param name="Username">Имя пользователя без <c>@</c> или <c>null</c>, если Telegram его не прислал.</param>
public sealed record TelegramUser(
    [property: JsonPropertyName("username")] string? Username);
