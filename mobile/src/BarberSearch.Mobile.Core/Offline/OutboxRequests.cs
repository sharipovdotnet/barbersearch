namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Запрос на постановку операции в очередь.
/// </summary>
/// <remarks>
/// <paramref name="IdempotencyKey"/> задают только фреймворк и тесты: экраны передают
/// <c>null</c>, и ключ создаётся один раз внутри <see cref="IOutbox"/>. Повторная постановка
/// с тем же ключом возвращает существующую строку.
/// </remarks>
/// <param name="Kind">Вид операции.</param>
/// <param name="EntityKey">Ключ сущности из <see cref="OutboxEntityKeys"/>.</param>
/// <param name="PayloadJson">Тело запроса в JSON настроек <c>ApiJson.Options</c>.</param>
/// <param name="IdempotencyKey">Готовый ключ идемпотентности либо <c>null</c>.</param>
public sealed record OutboxEnqueueRequest(
    OutboxOperationKind Kind,
    string EntityKey,
    string PayloadJson,
    string? IdempotencyKey = null);

/// <summary>
/// Результат постановки операции в очередь.
/// </summary>
/// <param name="Outcome">Что произошло с попыткой.</param>
/// <param name="Operation">Сохранённая или найденная операция; <c>null</c> при отказе.</param>
public sealed record OutboxEnqueueResult(
    OutboxOperationOutcome Outcome,
    OutboxOperation? Operation);

/// <summary>
/// Итог одного прогона синхронизации.
/// </summary>
/// <param name="Offline">Сеть по подсказке платформы отсутствует, HTTP не выполнялся.</param>
/// <param name="PausedForSession">Прогон остановлен из-за сессии или чужого владельца.</param>
/// <param name="CompletedCount">Сколько операций подтверждено сервером в этом прогоне.</param>
/// <param name="FailedCount">Сколько операций получило окончательный отказ в этом прогоне.</param>
/// <param name="PendingCount">Сколько неотправленных строк осталось у текущего владельца.</param>
/// <param name="ConflictCount">
/// Сколько операций получило конфликт с сервером в этом прогоне. Они не отправляются до
/// решения человека и входят в <paramref name="PendingCount"/> как неразрешённые строки.
/// </param>
public sealed record OutboxSyncResult(
    bool Offline,
    bool PausedForSession,
    int CompletedCount,
    int FailedCount,
    int PendingCount,
    int ConflictCount = 0);
