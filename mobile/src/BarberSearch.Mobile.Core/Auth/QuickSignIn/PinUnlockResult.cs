namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Итог проверки кода на сервере.
/// </summary>
/// <remarks>
/// <para>
/// Разбор ответа живёт в <see cref="Api.BarberSearchApiException"/>, а результат — здесь, чтобы
/// сервис и экран не разбирали HTTP-коды сами. Пять случаев различаются тем, что человеку
/// показывать и списылась ли попытка:
/// </para>
/// <list type="bullet">
/// <item><see cref="Success"/> — пара в памяти, счётчик обнулён.</item>
/// <item><see cref="Invalid"/> — код неверный; <c>AttemptsLeft</c> из расширения сервера,
/// <c>null</c> — привязки нет (ключ не тот или её убрали), и попытка не тратится.</item>
/// <item><see cref="Revoked"/> — привязка отозвана: выход, смена пароля или третий неверный
/// код.</item>
/// <item><see cref="TooManyRequests"/> — флуд по IP; попытка не тратится.</item>
/// <item><see cref="Unavailable"/> — сети нет, таймаут или <c>5xx</c>; попытка не тратится.</item>
/// </list>
/// </remarks>
public abstract record PinUnlockResult
{
    private PinUnlockResult()
    {
    }

    /// <summary>
    /// Код верный: сервер выдал новую пару.
    /// </summary>
    /// <param name="Tokens">Пара для <c>TokenSession.AdoptAsync</c>.</param>
    public sealed record Success(StoredTokens Tokens) : PinUnlockResult;

    /// <summary>
    /// Код неверный или привязки нет.
    /// </summary>
    /// <param name="AttemptsLeft">
    /// Сколько попыток осталось по счётчику сервера; <c>null</c>, если привязка не найдена
    /// (тогда попытка не тратится).
    /// </param>
    public sealed record Invalid(int? AttemptsLeft) : PinUnlockResult;

    /// <summary>
    /// Привязка отозвана: выход, смена пароля или третий неверный код.
    /// </summary>
    public sealed record Revoked : PinUnlockResult;

    /// <summary>
    /// Слишком много запросов с этого адреса; попытка не тратится.
    /// </summary>
    public sealed record TooManyRequests : PinUnlockResult;

    /// <summary>
    /// Ответа нет: сеть, таймаут или <c>5xx</c>; попытка не тратится.
    /// </summary>
    public sealed record Unavailable : PinUnlockResult;
}
