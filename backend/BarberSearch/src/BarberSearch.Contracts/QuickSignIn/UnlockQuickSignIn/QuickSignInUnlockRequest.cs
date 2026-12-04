namespace BarberSearch.Contracts.QuickSignIn.UnlockQuickSignIn;

/// <summary>
/// Данные запроса на разблокировку по 4-значному коду.
/// </summary>
/// <remarks>
/// Запрос анонимный: ни сессии, ни <c>ICurrentUser</c> у него нет, пользователь определяется
/// только по привязке устройства. Ответ при успехе — обычная пара access/refresh, та же,
/// что у входа по паролю.
/// </remarks>
/// <param name="DeviceId">Идентификатор устройства из регистрации.</param>
/// <param name="DeviceKey">Ключ устройства в base64; ровно 32 байта после декодирования.</param>
/// <param name="Pin">Код доступа: ровно 4 ASCII-цифры.</param>
public record QuickSignInUnlockRequest(Guid DeviceId, string DeviceKey, string Pin);
