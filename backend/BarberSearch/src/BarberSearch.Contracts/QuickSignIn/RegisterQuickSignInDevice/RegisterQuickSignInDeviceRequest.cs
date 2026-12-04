namespace BarberSearch.Contracts.QuickSignIn.RegisterQuickSignInDevice;

/// <summary>
/// Данные запроса на регистрацию привязки устройства для входа по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Клиент генерирует <see cref="DeviceId"/> один раз на установку и хранит 32-байтный ключ
/// в <c>SecureStorage</c>; пары токенов на устройстве в этом режиме нет. Код и ключ уходят
/// на сервер открытым текстом по TLS: локальный хеш на телефоне давал бы только видимость
/// защиты, потому что 10 000 вариантов кода перебираются офлайн за минуты.
/// </para>
/// <para>
/// <see cref="DeviceName"/> и <see cref="Platform"/> принимаются для совместимости с уже
/// отгруженным мобильным клиентом, но не хранятся и не журналируются: в таблице привязок
/// их нет, а название устройства — пользовательский текст.
/// </para>
/// </remarks>
/// <param name="DeviceId">Идентификатор установки приложения; не секрет, глобально уникален.</param>
/// <param name="DeviceKey">Ключ устройства в base64; ровно 32 байта после декодирования.</param>
/// <param name="Pin">Код доступа: ровно 4 ASCII-цифры.</param>
/// <param name="DeviceName">Название устройства для человека; не хранится.</param>
/// <param name="Platform">Платформа устройства; не хранится.</param>
public record RegisterQuickSignInDeviceRequest(
    Guid DeviceId,
    string DeviceKey,
    string Pin,
    string? DeviceName,
    string? Platform);
