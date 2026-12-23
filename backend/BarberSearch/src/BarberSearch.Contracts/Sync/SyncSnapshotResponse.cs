namespace BarberSearch.Contracts.Sync;

/// <summary>
/// Актуальный снимок сущности — расширение <c>current</c> конфликтного <c>409</c>.
/// </summary>
/// <remarks>
/// Не является элементом страницы delta: это то же состояние, что отдаёт чтение ресурса,
/// с версией <see cref="UpdatedAt"/>, чтобы клиент показал конфликт и предложил человеку
/// выбор. Отсутствие снимка в <c>409</c> не меняет код ошибки: клиент ведёт себя как
/// раньше, опираясь на <c>errorCodes</c>.
/// </remarks>
/// <param name="Resource">Имя ресурса — <c>bookings</c>, <c>favorites</c>, <c>reviews</c>, <c>profile</c> или <c>support</c>.</param>
/// <param name="Id">Идентификатор сущности.</param>
/// <param name="UpdatedAt">Версия текущего состояния в UTC.</param>
/// <param name="Data">Текущее состояние в том же DTO, что у обычного чтения/строки delta.</param>
public record SyncSnapshotResponse<T>(
    string Resource,
    Guid Id,
    DateTimeOffset UpdatedAt,
    T Data) where T : class;
