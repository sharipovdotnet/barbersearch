namespace BarberSearch.Mobile.Core.Api.QuickSignIn;

/// <summary>
/// Доменные коды ошибок сервера для входа по коду.
/// </summary>
/// <remarks>
/// Совпадают с <c>ApiErrorCodes</c> бэкенда (§2.3 спецификации среза 23). Клиент различает
/// случаи по коду, а не по тексту <c>detail</c>: текст — для человека.
/// </remarks>
public static class QuickSignInErrorCodes
{
    /// <summary>
    /// PIN не из четырёх цифр.
    /// </summary>
    public const string PinFormat = "quickSignIn.pin.format";

    /// <summary>
    /// Код неверный или привязка не найдена — один ответ без оракула.
    /// </summary>
    public const string Invalid = "quickSignIn.invalid";

    /// <summary>
    /// Привязка отозвана: выход, смена пароля или три неудачи.
    /// </summary>
    public const string Revoked = "quickSignIn.revoked";

    /// <summary>
    /// У пользователя уже предельное число активных привязок.
    /// </summary>
    public const string DeviceLimit = "quickSignIn.device.limit";
}
