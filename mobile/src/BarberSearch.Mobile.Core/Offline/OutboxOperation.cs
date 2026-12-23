namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Снимок строки outbox для экранов и движка.
/// </summary>
/// <remarks>
/// <para>
/// Запись неизменяемая: экран и движок видят одно состояние и не могут случайно поправить
/// его в обход хранилища. Поля ошибок — только публичные коды и HTTP-код, без английского
/// <c>detail</c>, payload и пользовательских текстов.
/// </para>
/// <para>
/// <paramref name="LastErrorCodes"/> содержит все публичные коды ответа, а
/// <paramref name="LastErrorCode"/> — первый из них (либо <c>transport</c>/<c>auth.401</c>):
/// по первому коду экран и <see cref="OutboxText"/> выбирают причину.
/// </para>
/// </remarks>
/// <param name="Id">Идентификатор операции.</param>
/// <param name="OwnerId">Владелец операции — пользователь, которому принадлежит сессия.</param>
/// <param name="Kind">Вид операции.</param>
/// <param name="EntityKey">Ключ сущности: операции одной сущности идут строго по порядку.</param>
/// <param name="PayloadJson">Тело запроса в JSON настроек <c>ApiJson.Options</c>.</param>
/// <param name="IdempotencyKey">Ключ идемпотентности строки; создаётся один раз и не меняется.</param>
/// <param name="Status">Текущее состояние строки.</param>
/// <param name="Attempts">Сколько раз операция захватывалась на отправку.</param>
/// <param name="CreatedAt">Момент постановки в очередь (UTC).</param>
/// <param name="UpdatedAt">Момент последнего изменения (UTC).</param>
/// <param name="NextAttemptAt">Момент, раньше которого повтор не нужен, либо <c>null</c>.</param>
/// <param name="LastHttpStatus">HTTP-код последнего отказа либо <c>null</c>.</param>
/// <param name="LastErrorCode">Первый публичный код ошибки, <c>transport</c> или <c>auth.401</c>.</param>
/// <param name="LastErrorCodes">Все публичные коды последнего отказа.</param>
/// <param name="Conflict">
/// Серверный снимок для строки в статусе <c>Conflict</c>; у остальных статусов и прежних
/// строк очереди равен <c>null</c>.
/// </param>
public sealed record OutboxOperation(
    Guid Id,
    Guid OwnerId,
    OutboxOperationKind Kind,
    string EntityKey,
    string PayloadJson,
    string IdempotencyKey,
    OutboxOperationStatus Status,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? NextAttemptAt,
    int? LastHttpStatus,
    string? LastErrorCode,
    IReadOnlyList<string> LastErrorCodes,
    OutboxConflict? Conflict = null);
