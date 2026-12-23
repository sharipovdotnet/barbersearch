namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Очередь исходящих операций текущего пользователя.
/// </summary>
/// <remarks>
/// Экраны не видят хранилище и движок: они ставят операцию, читают неподтверждённое
/// состояние и при ошибке просят повтор или удаление. Владелец берётся из сессии, ключ
/// идемпотентности создаётся один раз при постановке. При отсутствии сессии или сбое
/// хранилища запись не считается поставленной.
/// </remarks>
public interface IOutbox
{
    /// <summary>
    /// Ставит операцию в очередь текущего владельца.
    /// </summary>
    /// <param name="request">Вид, сущность и payload; готовый ключ — только для тестов.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог постановки и сохранённая (или слитая) операция.</returns>
    Task<OutboxEnqueueResult> EnqueueAsync(
        OutboxEnqueueRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает все операции текущего владельца в порядке <c>seq</c>, все статусы.
    /// </summary>
    /// <remarks>
    /// Без владельца или при сбое базы возвращается пустой список: экран не должен падать
    /// из-за очереди.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Операции текущего владельца.</returns>
    Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает операции текущего владельца одного вида и, при заданной сущности, одного ключа.
    /// </summary>
    /// <param name="kind">Вид операции.</param>
    /// <param name="entityKey">Ключ сущности либо <c>null</c>, чтобы не фильтровать по ней.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Подходящие операции в порядке <c>seq</c>.</returns>
    Task<IReadOnlyList<OutboxOperation>> GetOperationsAsync(
        OutboxOperationKind kind,
        string? entityKey = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает ожидающую или неуспешную операцию в <c>Pending</c> и просит синхронизацию.
    /// </summary>
    /// <remarks>
    /// Чистятся HTTP-код и коды ошибок, <c>NextAttemptAt</c> становится «сейчас»; ключ, payload
    /// и число попыток не меняются. Операция в полёте и конфликт не трогаются: для конфликта
    /// есть <see cref="IOutboxConflictResolver"/>.
    /// </remarks>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если операция найдена и возвращена в очередь.</returns>
    Task<bool> RetryAsync(Guid operationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет ожидающую, неуспешную или конфликтную операцию текущего владельца.
    /// </summary>
    /// <remarks>
    /// Операция в полёте не удаляется: иначе поздний ответ остался бы без строки, а экран
    /// не узнал бы, чем закончилась отправка.
    /// </remarks>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если операция удалена.</returns>
    Task<bool> DeleteAsync(Guid operationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет все строки текущего владельца — только для явного выхода.
    /// </summary>
    /// <remarks>
    /// Вместе со строками удаляются локальные квитанции подтверждённых броней текущего
    /// владельца: явный выход не должен оставлять следов прошлого аккаунта. Сбой базы
    /// возвращает <c>0</c>: выход всё равно продолжается, а строки остаются привязаны к
    /// владельцу и чужому аккаунту не видны.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Сколько строк удалено.</returns>
    Task<int> ClearCurrentOwnerAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Считает неотправленные операции текущего владельца для предупреждения при выходе.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Число операций в статусах <c>Pending</c>, <c>InFlight</c>, <c>Failed</c> и <c>Conflict</c>.
    /// </returns>
    Task<int> CountUnsentAsync(CancellationToken cancellationToken = default);
}
