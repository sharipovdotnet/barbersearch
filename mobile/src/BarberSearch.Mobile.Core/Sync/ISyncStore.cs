namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Канонический слой синхронизации в отдельном файле <c>offline-sync.db</c>.
/// </summary>
/// <remarks>
/// <para>
/// Хранилище не разбирает курсор и не решает, когда начинать полную синхронизацию: это
/// делает delta-движок. Его задача — атомарно писать строки и курсор, вести поколение
/// полной синхронизации и не показывать данные одного владельца другому.
/// </para>
/// <para>
/// Все операции с базой сериализуются, а каждая запись открывает соединение и одну
/// транзакцию. Запись страницы и курсора неразделима: при сбое не сохраняется ни то, ни
/// другое. Если <see cref="ClearOwnerAsync"/> удалил состояние владельца, последующие
/// <c>Apply*</c>/<c>Complete*</c> со старым поколением обязаны бросить
/// <see cref="SyncStorageException"/>, а не восстановить строки.
/// </para>
/// <para>
/// Чтение состояния best-effort: при недоступной базе или неподдерживаемой версии схемы
/// возвращается пустое состояние. Запись не проглатывается молча.
/// </para>
/// </remarks>
public interface ISyncStore
{
    /// <summary>
    /// Читает состояние владельца и ресурса.
    /// </summary>
    /// <param name="ownerId">Владелец данных.</param>
    /// <param name="resource">Ресурс синхронизации.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Сохранённое состояние либо пустое, если строки ещё нет.</returns>
    Task<SyncState> GetStateAsync(Guid ownerId, SyncResource resource, CancellationToken ct = default);

    /// <summary>
    /// Применяет страницу инкрементальной синхронизации и сохраняет курсор одной транзакцией.
    /// </summary>
    /// <remarks>
    /// Курсор <c>null</c> не стирает сохранённый: сервер не должен двигать инкремент назад.
    /// Пустой список изменений допустим — курсор всё равно сохраняется. Если состояние
    /// владельца уже удалено очисткой, операция бросает <see cref="SyncStorageException"/>.
    /// </remarks>
    /// <param name="ownerId">Владелец данных.</param>
    /// <param name="resource">Ресурс синхронизации.</param>
    /// <param name="cursor">Новый курсор либо <c>null</c>, чтобы оставить прежний.</param>
    /// <param name="changes">Изменения страницы.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <exception cref="SyncStorageException">Состояние отсутствует или хранилище недоступно.</exception>
    Task ApplyIncrementalPageAsync(
        Guid ownerId,
        SyncResource resource,
        string? cursor,
        IReadOnlyList<SyncEntityChange> changes,
        CancellationToken ct = default);

    /// <summary>
    /// Начинает полную синхронизацию в новом поколении.
    /// </summary>
    /// <remarks>
    /// Старые строки и текущий курсор/поколение не меняются: офлайн-данные остаются
    /// доступны, пока полная синхронизация не завершена. <c>full_cursor</c> обнуляется.
    /// Если состояние отсутствует, оно создаётся с пустыми текущими курсором и поколением.
    /// </remarks>
    /// <param name="ownerId">Владелец данных.</param>
    /// <param name="resource">Ресурс синхронизации.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Поколение, которое нужно передать в последующие операции полной синхронизации.</returns>
    /// <exception cref="SyncStorageException">Хранилище недоступно или схема не поддерживается.</exception>
    Task<string> BeginFullSyncAsync(Guid ownerId, SyncResource resource, CancellationToken ct = default);

    /// <summary>
    /// Применяет страницу полной синхронизации и сохраняет её курсор одной транзакцией.
    /// </summary>
    /// <remarks>
    /// Строки пишутся в поколение полной синхронизации; повторная страница идемпотентна.
    /// Поколение должно совпадать с текущим <c>full_generation</c>, иначе операция бросает
    /// <see cref="SyncStorageException"/>: страница от чужой или уже завершённой полной
    /// синхронизации не должна попасть в данные.
    /// </remarks>
    /// <param name="ownerId">Владелец данных.</param>
    /// <param name="resource">Ресурс синхронизации.</param>
    /// <param name="generation">Поколение, возвращённое <see cref="BeginFullSyncAsync"/>.</param>
    /// <param name="nextCursor">Курсор следующей страницы либо <c>null</c>.</param>
    /// <param name="changes">Изменения страницы.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <exception cref="SyncStorageException">Поколение не совпадает или хранилище недоступно.</exception>
    Task ApplyFullPageAsync(
        Guid ownerId,
        SyncResource resource,
        string generation,
        string? nextCursor,
        IReadOnlyList<SyncEntityChange> changes,
        CancellationToken ct = default);

    /// <summary>
    /// Завершает полную синхронизацию: заменяет строки поколением, сохраняет курсор и
    /// очищает поля полной синхронизации одной транзакцией.
    /// </summary>
    /// <remarks>
    /// Удаляются только строки этого владельца и ресурса с другим поколением. Если
    /// полная синхронизация закончилась пустой страницей, старые строки удаляются, а
    /// курсор может стать <c>null</c> — это означает «данных нет». Поколение должно
    /// совпадать с текущим <c>full_generation</c>.
    /// </remarks>
    /// <param name="ownerId">Владелец данных.</param>
    /// <param name="resource">Ресурс синхронизации.</param>
    /// <param name="generation">Поколение завершаемой полной синхронизации.</param>
    /// <param name="cursor">Итоговый курсор либо <c>null</c>.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <exception cref="SyncStorageException">Поколение не совпадает или хранилище недоступно.</exception>
    Task CompleteFullSyncAsync(
        Guid ownerId,
        SyncResource resource,
        string generation,
        string? cursor,
        CancellationToken ct = default);

    /// <summary>
    /// Удаляет все строки и состояния только указанного владельца одной транзакцией.
    /// </summary>
    /// <remarks>
    /// Вызывается при явном выходе через <see cref="ISyncSessionCleaner"/>; при
    /// <c>401</c> и истечении сессии данные не очищаются. Другие владельцы и их курсоры
    /// не затрагиваются.
    /// </remarks>
    /// <param name="ownerId">Уходящий владелец.</param>
    /// <param name="ct">Токен отмены.</param>
    /// <exception cref="SyncStorageException">Хранилище недоступно или схема не поддерживается.</exception>
    Task ClearOwnerAsync(Guid ownerId, CancellationToken ct = default);
}
