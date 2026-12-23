namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Серверный снимок, из-за которого операция outbox стала <c>Conflict</c>.
/// </summary>
/// <remarks>
/// <para>
/// Запись сериализуется в <c>conflict_json</c> строки очереди. Публичный код конфликта
/// хранится здесь, а не только в <c>last_error_code</c>: после разрешения конфликта ошибки
/// строки очищаются, а снимок нужен экрану до принятия решения.
/// </para>
/// <para>
/// <see cref="CurrentJson"/> — raw JSON поля <c>data</c> из серверного расширения
/// <c>current</c>: его форму задаёт ресурс (<c>BookingResponse</c>, <c>MyReviewResponse</c>,
/// <c>MyProfileResponse</c>), поэтому клиент не навязывает один DTO всем видам операций.
/// Для удалённой сущности или отсутствующего <c>data</c> значение равно <c>null</c>.
/// </para>
/// </remarks>
/// <param name="Code">Первый публичный код ответа сервера, например <c>review.update.concurrencyConflict</c>.</param>
/// <param name="Resource">Имя ресурса из снимка: <c>bookings</c>, <c>reviews</c>, <c>profile</c> и т. п.</param>
/// <param name="EntityId">Идентификатор сущности, к которой относится конфликт.</param>
/// <param name="CurrentUpdatedAt">Версия серверного состояния — ожидаемая версия для повтора.</param>
/// <param name="CurrentDeleted"><c>true</c>, если снимок сообщает об удалённой сущности.</param>
/// <param name="CurrentJson">Raw JSON <c>data</c> снимка либо <c>null</c>.</param>
public sealed record OutboxConflict(
    string Code,
    string Resource,
    Guid EntityId,
    DateTimeOffset? CurrentUpdatedAt,
    bool CurrentDeleted,
    string? CurrentJson);

/// <summary>
/// Пара «операция — её конфликт» для экрана списка конфликтов.
/// </summary>
/// <remarks>
/// Отдельная запись не нужна хранилищу: экран может взять <see cref="OutboxOperation"/>
/// и его <see cref="OutboxOperation.Conflict"/>. Представление фиксирует минимальный набор
/// полей, по которому список отличает вид операции и открывает сравнение.
/// </remarks>
/// <param name="OperationId">Идентификатор операции очереди.</param>
/// <param name="Kind">Вид операции — по нему экран выбирает форму «Изменить».</param>
/// <param name="Conflict">Серверный снимок конфликта.</param>
public sealed record OutboxConflictView(
    Guid OperationId,
    OutboxOperationKind Kind,
    OutboxConflict Conflict);
