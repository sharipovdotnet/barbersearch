namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Внутренний слой хранения очереди: строки владельца и переходы их состояний.
/// </summary>
/// <remarks>
/// Экранам этот слой не виден: они работают с <see cref="IOutbox"/>. Все переходы состояния
/// выполняются одной операцией хранилища, чтобы строка не осталась в полусостоянии после
/// убийства процесса или сбоя записи. Чтения best-effort у боевого хранилища, записи — нет.
/// </remarks>
public interface IOutboxStore
{
    /// <summary>
    /// Вставляет операцию с учётом уникальности ключа и слияния по виду.
    /// </summary>
    /// <param name="ownerId">Владелец операции.</param>
    /// <param name="request">Вид, сущность, payload и готовый ключ.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Новая, слитая или уже существующая по ключу операция.</returns>
    /// <exception cref="OutboxStorageException">Хранилище недоступно или схема не поддерживается.</exception>
    Task<OutboxOperation> EnqueueAsync(
        Guid ownerId,
        OutboxEnqueueRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает все операции владельца в порядке <c>seq</c>.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Операции; пустой список при сбое чтения или неподдерживаемой схеме.</returns>
    Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает операции владельца одного вида (и, при заданной сущности, одного ключа).
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="kind">Вид операции.</param>
    /// <param name="entityKey">Ключ сущности либо <c>null</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Операции в порядке <c>seq</c>.</returns>
    Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        Guid ownerId,
        OutboxOperationKind kind,
        string? entityKey = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает одну операцию владельца.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Операция либо <c>null</c>, если её нет или чтение не удалось.</returns>
    Task<OutboxOperation?> GetOperationAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает ожидающую или неуспешную операцию в <c>Pending</c>, очищая ошибку.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обновлённая операция либо <c>null</c>, если она не найдена или в полёте.</returns>
    Task<OutboxOperation?> RetryAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет ожидающую или неуспешную операцию и возвращает её снимок.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Снимок удалённой операции либо <c>null</c>.</returns>
    Task<OutboxOperation?> DeleteAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет все операции и квитанции владельца любого статуса и возвращает снимки операций.
    /// </summary>
    /// <remarks>
    /// Операции и квитанции удаляются одной транзакцией: явный выход не должен оставить
    /// подтверждённую бронь без очереди или наоборот. Квитанции другого владельца не трогаются.
    /// </remarks>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Удалённые операции в порядке <c>seq</c>.</returns>
    Task<IReadOnlyList<OutboxOperation>> ClearOwnerAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Считает все строки владельца.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Число операций владельца; <c>0</c> при сбое чтения.</returns>
    Task<int> CountUnsentAsync(Guid ownerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Переводит все строки <c>InFlight</c> в <c>Pending</c>, не меняя ключ и число попыток.
    /// </summary>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько строк восстановлено.</returns>
    Task<int> RecoverInFlightAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет строки <c>Failed</c>, ставшие неуспешными раньше указанного момента.
    /// </summary>
    /// <param name="olderThan">Граница возраста в UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько строк удалено.</returns>
    Task<int> DeleteExpiredFailedAsync(
        DateTimeOffset olderThan,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет просроченные квитанции одного владельца.
    /// </summary>
    /// <remarks>
    /// Прочитанные квитанции живут меньше любых: после показа результат уже не нужен.
    /// Непрочитанная квитанция хранится дольше, чтобы человек не потерял уведомление о брони,
    /// подтверждённой в фоне. Чужие квитанции не трогаются: на одном устройстве могут
    /// сменяться аккаунты, и очистка текущего не должна стирать результат прошлого.
    /// </remarks>
    /// <param name="ownerId">Владелец, чьи квитанции очищаются.</param>
    /// <param name="seenCutoff">Граница возраста для прочитанных квитанций.</param>
    /// <param name="anyCutoff">Граница возраста для любых квитанций.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько квитанций удалено.</returns>
    Task<int> DeleteExpiredReceiptsAsync(
        Guid ownerId,
        DateTimeOffset seenCutoff,
        DateTimeOffset anyCutoff,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Захватывает ожидающую операцию: <c>InFlight</c>, <c>attempts + 1</c>, <c>locked_at</c>.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Захваченная операция либо <c>null</c>, если её уже нет или она не ожидает.</returns>
    Task<OutboxOperation?> ClaimAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет подтверждённую операцию и возвращает её снимок до удаления.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Снимок удалённой операции либо <c>null</c>, если строки уже нет.</returns>
    Task<OutboxOperation?> CompleteAsync(
        Guid ownerId,
        Guid operationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет подтверждённую операцию и в той же транзакции пишет квитанцию о брони.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Строка должна существовать у владельца, не быть <c>Conflict</c> и совпадать по виду и
    /// ключу сущности: иначе квитанция не пишется и строка не удаляется. Это защищает от
    /// записи квитанции по чужой строке или по операции, которую человек ещё не решил.
    /// </para>
    /// <para>
    /// При любой ошибке транзакция откатывается: строка остаётся в прежнем состоянии, а
    /// квитанция не появляется. Атомарность важна, потому что повтор брони идемпотентен, а
    /// потерянная квитанция — нет.
    /// </para>
    /// </remarks>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор подтверждённой операции.</param>
    /// <param name="kind">Ожидаемый вид операции.</param>
    /// <param name="entityKey">Ожидаемый ключ сущности.</param>
    /// <param name="bookingId">
    /// Идентификатор подтверждённой брони: серверный для создания, из payload для переноса.
    /// </param>
    /// <param name="completedAt">Момент подтверждения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Снимок удалённой операции либо <c>null</c>, если строка не подходит.</returns>
    Task<OutboxOperation?> CompleteWithReceiptAsync(
        Guid ownerId,
        Guid operationId,
        OutboxOperationKind kind,
        string entityKey,
        Guid? bookingId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает все квитанции владельца в порядке <c>seq</c>.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Квитанции; пустой список при сбое чтения или неподдерживаемой схеме.</returns>
    Task<IReadOnlyList<OutboxReceipt>> GetReceiptsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Отмечает квитанцию владельца показанной.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции, которой принадлежит квитанция.</param>
    /// <param name="seenAt">Момент показа.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если непрочитанная квитанция найдена и отмечена.</returns>
    Task<bool> MarkReceiptSeenAsync(
        Guid ownerId,
        Guid operationId,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет все квитанции владельца.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько квитанций удалено.</returns>
    Task<int> ClearReceiptsAsync(
        Guid ownerId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает результат неуспешной попытки: новый статус, ошибку и паузу.
    /// </summary>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="status"><c>Pending</c> или <c>Failed</c>.</param>
    /// <param name="httpStatus">HTTP-код ответа либо <c>null</c>.</param>
    /// <param name="errorCode">Первый публичный код, <c>transport</c> или <c>auth.401</c>.</param>
    /// <param name="errorCodes">Все публичные коды ответа.</param>
    /// <param name="nextAttemptAt">Пауза для следующей попытки либо <c>null</c>.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обновлённая операция либо <c>null</c>, если строки уже нет.</returns>
    Task<OutboxOperation?> MarkAsync(
        Guid ownerId,
        Guid operationId,
        OutboxOperationStatus status,
        int? httpStatus,
        string? errorCode,
        IReadOnlyList<string> errorCodes,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Переводит захваченную операцию в <c>Conflict</c> и сохраняет серверный снимок.
    /// </summary>
    /// <remarks>
    /// Строка должна быть <c>InFlight</c>: поздний результат уже удалённой или разрешённой
    /// строки не воскрешает её. Ошибки и пауза сбрасываются, <c>locked_at</c> очищается.
    /// </remarks>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="conflict">Серверный снимок конфликта.</param>
    /// <param name="httpStatus">HTTP-код ответа.</param>
    /// <param name="errorCode">Первый публичный код ответа.</param>
    /// <param name="errorCodes">Все публичные коды ответа.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обновлённая операция либо <c>null</c>, если строки нет или она не в полёте.</returns>
    Task<OutboxOperation?> MarkConflictAsync(
        Guid ownerId,
        Guid operationId,
        OutboxConflict conflict,
        int? httpStatus,
        string? errorCode,
        IReadOnlyList<string> errorCodes,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Разрешает конфликт: заменяет payload и возвращает строку в <c>Pending</c>.
    /// </summary>
    /// <remarks>
    /// Ключ идемпотентности, вид, ключ сущности и число попыток не меняются. Снимок и ошибки
    /// очищаются, поэтому строка снова отправляется штатно.
    /// </remarks>
    /// <param name="ownerId">Владелец.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="payloadJson">Новый payload с актуальной ожидаемой версией.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Обновлённая операция либо <c>null</c>, если строка не в <c>Conflict</c>.</returns>
    Task<OutboxOperation?> ResolveConflictAsync(
        Guid ownerId,
        Guid operationId,
        string payloadJson,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает служебное значение <c>outbox_meta</c>.
    /// </summary>
    /// <param name="key">Ключ метаданных.</param>
    /// <param name="value">Значение.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task SetMetaAsync(
        string key,
        string value,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает служебное значение <c>outbox_meta</c>.
    /// </summary>
    /// <param name="key">Ключ метаданных.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Значение либо <c>null</c>.</returns>
    Task<string?> GetMetaAsync(string key, CancellationToken cancellationToken = default);
}
