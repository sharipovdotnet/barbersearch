using BarberSearch.Mobile.Core.Offline;

namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Обезличенное событие синхронизации для журнала.
/// </summary>
/// <remarks>
/// Набор полей намеренно ограничен идентификаторами, видом ресурса/операции, исходом,
/// HTTP-статусом, публичным кодом и количеством. Payload, ключа идемпотентности, текстов,
/// имён, телефонов, email и токенов здесь нет и быть не должно: адаптер журнала получает
/// только эти значения. <see cref="Event"/> — короткое имя события, <see cref="Outcome"/> —
/// исход, <see cref="ErrorCode"/> — публичный или локальный код без подробностей сервера.
/// </remarks>
/// <param name="Event">Имя события, например <c>sync.pull</c>.</param>
/// <param name="Resource">Ресурс синхронизации, если событие к нему относится.</param>
/// <param name="OperationId">Идентификатор операции outbox, если событие о ней.</param>
/// <param name="OperationKind">Вид операции outbox, если событие о ней.</param>
/// <param name="Outcome">Исход события, например <c>ok</c>, <c>skipped</c> или <c>failed</c>.</param>
/// <param name="HttpStatus">HTTP-статус ответа, если запрос дошёл до сервера.</param>
/// <param name="ErrorCode">Публичный или локальный код ошибки без пользовательских данных.</param>
/// <param name="Count">Количество изменений/ресурсов/операций, если оно имеет смысл.</param>
public sealed record SyncDiagnostic(
    string Event,
    SyncResource? Resource = null,
    Guid? OperationId = null,
    OutboxOperationKind? OperationKind = null,
    string? Outcome = null,
    int? HttpStatus = null,
    string? ErrorCode = null,
    int? Count = null);
