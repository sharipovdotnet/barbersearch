namespace BarberSearch.Mobile.Core.Api.QuickSignIn;

/// <summary>
/// Тела запросов входа по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Контракты объявлены здесь, а не взяты ссылкой из <c>BarberSearch.Contracts</c>, потому что
/// серверного среза ещё нет: как только <c>BarberSearch.Contracts/QuickSignIn</c> появится,
/// эти записи заменяются ссылкой на него, а имена и порядок полей уже совпадают с §2.2
/// спецификации среза 23.
/// </para>
/// <para>
/// Ни одно тело не содержит пары токенов и не пишется в логи: код уходит на сервер только в
/// этих двух запросах и нигде не сохраняется.
/// </para>
/// </remarks>
/// <param name="DeviceId">Идентификатор привязки, сгенерированный приложением.</param>
/// <param name="DeviceKey">Ключ устройства в base64 — ровно 32 байта.</param>
/// <param name="Pin">Код из четырёх цифр.</param>
/// <param name="DeviceName">Имя телефона для аудита; необязательно.</param>
/// <param name="Platform">Платформа телефона для аудита; необязательно.</param>
public sealed record RegisterQuickSignInDeviceRequest(
    Guid DeviceId,
    string DeviceKey,
    string Pin,
    string? DeviceName,
    string? Platform);

/// <summary>
/// Запрос проверки кода.
/// </summary>
/// <param name="DeviceId">Идентификатор привязки.</param>
/// <param name="DeviceKey">Ключ устройства в base64.</param>
/// <param name="Pin">Код из четырёх цифр.</param>
public sealed record QuickSignInUnlockRequest(Guid DeviceId, string DeviceKey, string Pin);

/// <summary>
/// Запрос отзыва привязки: кода в нём нет — человек мог его забыть.
/// </summary>
/// <param name="DeviceId">Идентификатор привязки.</param>
/// <param name="DeviceKey">Ключ устройства в base64 — им и подтверждается право на отзыв.</param>
public sealed record RevokeQuickSignInDeviceRequest(Guid DeviceId, string DeviceKey);
