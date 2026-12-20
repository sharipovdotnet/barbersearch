using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Auth;

/// <summary>
/// Настройки входа по коду на виртуальном устройстве: режим всегда выключен.
/// </summary>
/// <remarks>
/// <para>
/// В эмуляторе и симуляторе вход по четырёхзначному коду не предлагается: это отладочная
/// среда, а не телефон, и проверять на ней серверную привязку устройства незачем. Поэтому
/// <see cref="BarberSearch.Mobile.MauiProgram"/> не регистрирует <see cref="PinSignInService"/>, а этот
/// store не даёт старой записи в <c>Preferences</c> включить режим кода.
/// </para>
/// <para>
/// Хранилище остаётся зависимостью <see cref="SealedTokenStore"/> даже без сервиса кода:
/// если бы оно читало прежний флаг «код включён», обычная пара токенов перестала бы
/// сохраняться на диск. Поэтому <see cref="Read"/> всегда возвращает выключенные
/// настройки, а <see cref="Write"/> ничего не пишет.
/// </para>
/// </remarks>
public sealed class VirtualDevicePinSignInSettingsStore : IPinSignInSettingsStore
{
    /// <inheritdoc />
    public PinSignInSettings Read() => new();

    /// <inheritdoc />
    public void Write(PinSignInSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
    }
}
