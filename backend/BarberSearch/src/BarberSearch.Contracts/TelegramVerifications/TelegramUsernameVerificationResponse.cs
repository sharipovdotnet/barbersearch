namespace BarberSearch.Contracts.TelegramVerifications;

/// <summary>
/// Ответ на запрос подтверждения имени Telegram: одноразовый код и готовая ссылка на бота.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Code"/> начинается с префикса <c>V</c> и содержит 33 символа: по нему бот
/// отличает подтверждение имени от привязки чата. <see cref="DeepLink"/> ведёт в бота с
/// параметром <c>start</c>: Telegram сам отправит боту <c>/start {code}</c>, и вебхук
/// подтвердит владение именем, если отправитель совпадает с ним.
/// </para>
/// <para>
/// Код одноразовый и живёт 10 минут; после подтверждения или истечения он не сработает,
/// поэтому клиент не должен кэшировать ответ дольше, чем до <see cref="ExpiresAt"/>.
/// </para>
/// </remarks>
/// <param name="Code">Одноразовый код подтверждения (33 символа: префикс <c>V</c> и base32).</param>
/// <param name="DeepLink">Ссылка <c>https://t.me/{bot}?start={code}</c>.</param>
/// <param name="ExpiresAt">Срок действия кода в UTC.</param>
public record TelegramUsernameVerificationResponse(
    string Code,
    string DeepLink,
    DateTimeOffset ExpiresAt);
