using BarberSearch.Contracts.Common;
using BarberSearch.Domain;
using Shared;

namespace BarberSearch.Application.QuickSignIn;

/// <summary>
/// Проверка формата входа по коду: код и ключ устройства.
/// </summary>
/// <remarks>
/// <para>
/// Формат проверяется до хеширования и до открытия транзакции: PBKDF2 не должен тратиться
/// на заведомо кривой ввод, а битый base64 не должен доходить до <c>Convert.FromBase64String</c>
/// и превращаться в <c>500</c>.
/// </para>
/// <para>
/// Проверки намеренно не различают «кривой формат» и «неверные данные» для постороннего:
/// формат видит и тот, у кого нет ключа устройства, поэтому коды формата — <c>400</c>
/// с <c>invalidField</c>, а не участие в проверке привязки.
/// </para>
/// </remarks>
internal static class QuickSignInCredentials
{
    /// <summary>
    /// Признак кода правильного формата: ровно <c>QUICK_SIGN_IN_PIN_LENGTH</c> ASCII-цифр.
    /// </summary>
    public static bool IsValidPin(string? pin)
        => pin is { Length: Constants.QUICK_SIGN_IN_PIN_LENGTH }
           && pin.All(character => character is >= '0' and <= '9');

    /// <summary>
    /// Признак ключа правильного формата: base64 и ровно <c>QUICK_SIGN_IN_DEVICE_KEY_BYTES</c>
    /// байт после декодирования.
    /// </summary>
    public static bool IsValidDeviceKey(string? deviceKey)
    {
        if (string.IsNullOrWhiteSpace(deviceKey))
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[Constants.QUICK_SIGN_IN_DEVICE_KEY_BYTES];

        return Convert.TryFromBase64String(deviceKey, buffer, out var bytesWritten)
               && bytesWritten == Constants.QUICK_SIGN_IN_DEVICE_KEY_BYTES;
    }

    /// <summary>
    /// Проверяет формат кода и ключа; <c>null</c> — оба корректны.
    /// </summary>
    /// <param name="pin">Код доступа.</param>
    /// <param name="deviceKey">Ключ устройства в base64.</param>
    public static Failure? Validate(string? pin, string? deviceKey)
    {
        var errors = new List<Error>();

        if (!IsValidPin(pin))
        {
            errors.Add(Error.Validation(
                ApiErrorCodes.QuickSignIn.PinFormat,
                $"The PIN must be exactly {Constants.QUICK_SIGN_IN_PIN_LENGTH} digits.",
                "pin"));
        }

        if (!IsValidDeviceKey(deviceKey))
        {
            errors.Add(Error.Validation(
                ApiErrorCodes.QuickSignIn.DeviceKeyFormat,
                "The device key must be base64 of exactly "
                + $"{Constants.QUICK_SIGN_IN_DEVICE_KEY_BYTES} bytes.",
                "deviceKey"));
        }

        return errors.Count == 0 ? null : new Failure(errors);
    }
}
