namespace BarberSearch.Application.Notifications;

/// <summary>
/// Окно создания напоминания о визите и допуск на опоздание тика — общий для push и Telegram.
/// </summary>
/// <remarks>
/// <para>
/// Окно: <c>now &lt; start_at &lt;= now + LeadMinutes</c>. Ровно <c>now + lead</c> попадает
/// (это последняя минута, когда напоминание ещё полезно), <c>now + lead + 1 с</c> — уже нет.
/// Бронь, созданная внутри окна, напоминания не получает: запись на 13:50, сделанная
/// в 13:40, не должна прислать «через час» в 13:40. После простоя тик может впервые увидеть
/// визит за десять минут до начала: окно формально открыто, но текст «Через час» — ложь.
/// Такие строки пропускаются, если до начала осталось меньше окна больше чем на два тика
/// (и не больше пяти минут).
/// </para>
/// <para>
/// Один расчёт на два канала: push и Telegram не должны разойтись в границах окна и допуска.
/// Запрос в хранилище — лишь сужение выборки, поэтому обработчики повторяют правило здесь.
/// </para>
/// </remarks>
/// <param name="LeadMinutes">Окно напоминания в минутах.</param>
/// <param name="LateTolerance">Допуск на опоздание тика: два интервала, но не больше пяти минут.</param>
public readonly record struct ReminderWindow(int LeadMinutes, TimeSpan LateTolerance)
{
    /// <summary>
    /// Окно по умолчанию: за 60 минут до визита.
    /// </summary>
    public const int DEFAULT_LEAD_MINUTES = 60;

    /// <summary>
    /// Интервал тика по умолчанию, секунды.
    /// </summary>
    public const int DEFAULT_INTERVAL_SECONDS = 60;

    /// <summary>
    /// Верхняя граница допуска на опоздание тика, секунды.
    /// </summary>
    private const int MAX_LATE_TOLERANCE_SECONDS = 300;

    /// <summary>
    /// Строит окно по настройкам канала; недопустимые значения заменяются значениями по умолчанию.
    /// </summary>
    /// <param name="leadMinutes">Окно из настроек; <c>&lt;= 0</c> — значение по умолчанию.</param>
    /// <param name="intervalSeconds">Интервал тика из настроек; <c>&lt;= 0</c> — значение по умолчанию.</param>
    public static ReminderWindow For(int leadMinutes, int intervalSeconds)
    {
        var lead = leadMinutes > 0 ? leadMinutes : DEFAULT_LEAD_MINUTES;
        var interval = intervalSeconds > 0 ? intervalSeconds : DEFAULT_INTERVAL_SECONDS;
        var toleranceSeconds = Math.Clamp(interval * 2, 1, MAX_LATE_TOLERANCE_SECONDS);

        return new ReminderWindow(lead, TimeSpan.FromSeconds(toleranceSeconds));
    }

    /// <summary>
    /// Верхняя граница окна: <c>now + LeadMinutes</c> (включительно).
    /// </summary>
    /// <param name="now">Текущий момент в UTC.</param>
    public DateTimeOffset EndFor(DateTimeOffset now) => now.AddMinutes(LeadMinutes);

    /// <summary>
    /// Попадает ли начало визита в окно <c>(now, now + LeadMinutes]</c>.
    /// </summary>
    /// <param name="startAt">Начало визита в UTC.</param>
    /// <param name="now">Текущий момент в UTC.</param>
    public bool Contains(DateTimeOffset startAt, DateTimeOffset now)
        => startAt > now && startAt <= EndFor(now);

    /// <summary>
    /// Была ли бронь создана внутри окна напоминания (такой визит напоминания не получает).
    /// </summary>
    /// <param name="startAt">Начало визита в UTC.</param>
    /// <param name="createdAt">Момент создания брони в UTC.</param>
    public bool WasCreatedInsideWindow(DateTimeOffset startAt, DateTimeOffset createdAt)
        => createdAt > startAt.AddMinutes(-LeadMinutes);

    /// <summary>
    /// Опоздал ли тик: до визита осталось меньше окна больше чем на допуск.
    /// </summary>
    /// <param name="startAt">Начало визита в UTC.</param>
    /// <param name="now">Текущий момент в UTC.</param>
    public bool IsLate(DateTimeOffset startAt, DateTimeOffset now)
        => startAt - now < TimeSpan.FromMinutes(LeadMinutes) - LateTolerance;
}
