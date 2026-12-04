namespace BarberSearch.Application.QuickSignIn;

/// <summary>
/// Перец из проверенной на старте конфигурации <c>App:PinPepper</c>.
/// </summary>
/// <remarks>
/// <para>
/// Значение приходит из <c>StartupSettings</c>: длина не короче <c>PIN_PEPPER_MIN_LENGTH</c>
/// уже проверена там, до старта хоста, поэтому приложение без перца не поднимается.
/// Сам перец не логируется и не попадает ни в одно сообщение об ошибке.
/// </para>
/// <para>
/// Один экземпляр на приложение: состояние отсутствует, а <see cref="Apply"/> детерминирован
/// и зависит только от кода и перца.
/// </para>
/// </remarks>
public sealed class PinPepper : IPinPepper
{
    private readonly string _pepper;

    /// <summary>
    /// Создаёт перец из проверенного значения конфигурации.
    /// </summary>
    /// <param name="pepper">Значение <c>App:PinPepper</c>; непустое, не короче 32 символов.</param>
    public PinPepper(string pepper)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pepper);

        _pepper = pepper;
    }

    /// <inheritdoc />
    public string Apply(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);

        return pin + _pepper;
    }
}
