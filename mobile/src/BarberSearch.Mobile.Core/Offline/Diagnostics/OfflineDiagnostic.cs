namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Обезличенное событие локальной диагностики.
/// </summary>
/// <remarks>
/// <para>
/// Набор полей намеренно закрыт: область, имя события, исход, вид операции outbox,
/// количество, длительность, размер, HTTP-статус и публичный код ошибки. Payload, JSON,
/// имена, телефоны, email, тексты, токены, ключи идемпотентности, URL, владелец, номера и
/// даты пользователя сюда не передаются.
/// </para>
/// <para>
/// Приёмник не должен трактовать значения как пользовательские: <see cref="ErrorCode"/>
/// приходит из публичных кодов API или коротких локальных кодов, <see cref="Outcome"/> —
/// короткий машинный исход.
/// </para>
/// </remarks>
/// <param name="Area">Область события.</param>
/// <param name="Event">Короткое имя события, например <c>Outbox.Run</c>.</param>
/// <param name="Outcome">Короткий исход, например <c>ok</c>, <c>miss</c> или <c>failed</c>.</param>
/// <param name="OperationKind">Вид операции outbox, если событие к ней относится.</param>
/// <param name="Count">Количество объектов, операций или изменений, если оно имеет смысл.</param>
/// <param name="DurationMs">Длительность операции в миллисекундах.</param>
/// <param name="Bytes">Размер в байтах: файла, ответа или перенесённых данных.</param>
/// <param name="HttpStatus">HTTP-статус, если запрос дошёл до сервера.</param>
/// <param name="ErrorCode">Публичный или короткий локальный код ошибки без подробностей.</param>
public sealed record OfflineDiagnostic(
    OfflineDiagnosticArea Area,
    string Event,
    string? Outcome = null,
    OutboxOperationKind? OperationKind = null,
    int? Count = null,
    long? DurationMs = null,
    long? Bytes = null,
    int? HttpStatus = null,
    string? ErrorCode = null);
