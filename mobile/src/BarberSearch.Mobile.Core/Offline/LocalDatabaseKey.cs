namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Ключ шифрования локальных баз: 32 случайных байта и их base64-представление.
/// </summary>
/// <remarks>
/// <para>
/// Ключ не является паролем и не проходит KDF на каждом соединении: SQLCipher получает его как
/// raw key (hex), поэтому открытие базы не тратит время на вывод ключа. В <c>SecureStorage</c>
/// лежит base64-строка, а в памяти — те же байты.
/// </para>
/// <para>
/// <see cref="ToString"/> намеренно не печатает ни base64, ни hex: случайное попадание ключа в
/// журнал или текст ошибки недопустимо. Ключ не входит в очистку сессии и не удаляется при
/// выходе или <c>401</c>.
/// </para>
/// </remarks>
public sealed record LocalDatabaseKey(string KeyBase64, byte[] Key)
{
    /// <summary>
    /// Ключ в hex-виде, который принимает SQLCipher как raw key.
    /// </summary>
    /// <remarks>
    /// Значение не предназначено для журнала: оно используется только внутри <c>PRAGMA key</c>
    /// и <c>ATTACH ... KEY</c>.
    /// </remarks>
    public string RawKeyHex => Convert.ToHexString(Key);

    /// <summary>
    /// Скрывает ключ при случайном выводе объекта.
    /// </summary>
    /// <returns>Строка без значения ключа.</returns>
    public override string ToString() => nameof(LocalDatabaseKey) + "(***)";
}
