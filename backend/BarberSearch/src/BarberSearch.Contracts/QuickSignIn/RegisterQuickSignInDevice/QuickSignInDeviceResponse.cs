namespace BarberSearch.Contracts.QuickSignIn.RegisterQuickSignInDevice;

/// <summary>
/// Ответ на регистрацию привязки устройства.
/// </summary>
/// <remarks>
/// Возвращается с <c>201</c> и содержит только то, что клиенту нужно для разблокировки:
/// идентификатор устройства и момент создания привязки. Хешей и самого ключа в ответе нет.
/// </remarks>
/// <param name="DeviceId">Идентификатор зарегистрированного устройства.</param>
/// <param name="CreatedAt">
/// Момент создания привязки в UTC; при повторной регистрации того же устройства не меняется.
/// </param>
public record QuickSignInDeviceResponse(Guid DeviceId, DateTimeOffset CreatedAt);
