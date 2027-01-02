namespace BarberSearch.Web.Telegram;

/// <summary>
/// Итог одного тика воркера Telegram-уведомлений.
/// </summary>
/// <remarks>
/// Счётчики нужны интеграционным тестам: они вызывают <c>RunTickAsync</c> напрямую и
/// проверяют, что тик создал и доставил ожидаемое. В журнал те же числа попадают одной
/// строкой <c>Information</c> на тик. <c>Created</c> считает только напоминания: событие
/// создания и смены статуса ставится в очередь обработчиками брони, а не воркером.
/// </remarks>
/// <param name="Created">Сколько напоминаний создано за тик.</param>
/// <param name="Sent">Сколько сообщений принято Telegram.</param>
/// <param name="Skipped">Сколько пропущено окончательно.</param>
/// <param name="Failed">Сколько неудачных попыток записано (с повтором или уже исчерпанных).</param>
public sealed record TelegramTickResult(int Created, int Sent, int Skipped, int Failed)
{
    /// <summary>
    /// Пустой итог: воркер выключен или ни один шаг не выполнился.
    /// </summary>
    public static TelegramTickResult Empty { get; } = new(0, 0, 0, 0);
}
