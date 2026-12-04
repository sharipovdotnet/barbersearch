namespace BarberSearch.Contracts.QuickSignIn.RevokeQuickSignInDevice;

/// <summary>
/// Данные запроса на снятие привязки устройства.
/// </summary>
/// <remarks>
/// Право на отзыв даёт пара «идентификатор устройства + ключ устройства»: код не нужен,
/// иначе выход из аккаунта зависел бы от памяти человека. Ответ всегда <c>204</c> —
/// существование привязки по нему не определить.
/// </remarks>
/// <param name="DeviceId">Идентификатор устройства.</param>
/// <param name="DeviceKey">Ключ устройства в base64; при битом значении ответ тоже <c>204</c>.</param>
public record RevokeQuickSignInDeviceRequest(Guid DeviceId, string DeviceKey);
