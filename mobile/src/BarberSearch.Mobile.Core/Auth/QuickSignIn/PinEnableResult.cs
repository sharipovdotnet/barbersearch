namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Итог включения или смены кода.
/// </summary>
/// <remarks>
/// Экран показывает одну строку ошибки и возвращает <c>Switch</c> в прежнее положение, поэтому
/// случаи различаются только текстом: <see cref="Format"/> — код не из четырёх цифр (запроса не
/// было), <see cref="TooMany"/> — <c>429</c>, <see cref="Network"/> — сеть или <c>5xx</c>,
/// <see cref="Failed"/> — любой другой отказ, включая отсутствие сессии. Настройки при любой
/// неудаче не пишутся, устройство не сохраняется.
/// </remarks>
public abstract record PinEnableResult
{
    private PinEnableResult()
    {
    }

    /// <summary>
    /// Код задан: привязка сохранена, настройки записаны.
    /// </summary>
    public sealed record Success : PinEnableResult;

    /// <summary>
    /// Код не из четырёх цифр; на сервер запрос не уходил.
    /// </summary>
    public sealed record Format : PinEnableResult;

    /// <summary>
    /// Слишком много запросов; человеку нужно подождать минуту.
    /// </summary>
    public sealed record TooMany : PinEnableResult;

    /// <summary>
    /// Ответа нет: сеть, таймаут или <c>5xx</c>.
    /// </summary>
    public sealed record Network : PinEnableResult;

    /// <summary>
    /// Любой другой отказ: нет сессии, отказ сервера, пустой ответ.
    /// </summary>
    public sealed record Failed : PinEnableResult;
}
