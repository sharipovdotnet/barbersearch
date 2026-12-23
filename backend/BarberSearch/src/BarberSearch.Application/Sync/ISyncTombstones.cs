namespace BarberSearch.Application.Sync;

/// <summary>
/// Запись и очистка tombstone-удалений синхронизации из обработчиков Application.
/// </summary>
/// <remarks>
/// <para>
/// Tombstone — инфраструктурная таблица <c>sync_tombstones</c>, домен о ней не знает:
/// удаление отзыва и избранного остаётся жёстким, а запись tombstone живёт в той же
/// транзакции <c>IUnitOfWork</c>, что и удаление. Оба метода обязаны вызываться внутри
/// такой транзакции: <see cref="StageDeletionAsync"/> только добавляет строку в контекст,
/// и её сохраняет ближайший <c>SaveChanges</c> обработчика.
/// </para>
/// <para>
/// <see cref="RemoveDeletionAsync"/> выполняется немедленно (в транзакции обработчика):
/// повторное добавление избранного убирает прежний tombstone, иначе новая строка не
/// появится в delta как живая.
/// </para>
/// </remarks>
public interface ISyncTombstones
{
    /// <summary>
    /// Ставит tombstone <c>(userId, resource, entityId, deletedAt)</c> в очередь сохранения;
    /// прежняя строка с тем же ключом заменяется актуальным моментом удаления.
    /// </summary>
    /// <param name="userId">Владелец ресурса.</param>
    /// <param name="resource">Имя tombstone-ресурса: <c>favorites</c> или <c>reviews</c>.</param>
    /// <param name="entityId">Идентификатор сущности: профиль барбера либо отзыв.</param>
    /// <param name="deletedAt">Момент удаления в UTC — часы <c>TimeProvider</c> приложения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task StageDeletionAsync(
        Guid userId,
        string resource,
        Guid entityId,
        DateTimeOffset deletedAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет tombstone сущности: повторное добавление избранного с тем же
    /// <c>barberProfileId</c> возвращает строку в delta как живую.
    /// </summary>
    /// <param name="userId">Владелец ресурса.</param>
    /// <param name="resource">Имя tombstone-ресурса: <c>favorites</c> или <c>reviews</c>.</param>
    /// <param name="entityId">Идентификатор сущности.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task RemoveDeletionAsync(
        Guid userId,
        string resource,
        Guid entityId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет tombstone-строки старше <paramref name="cutoff"/> и возвращает их число.
    /// </summary>
    /// <remarks>
    /// Вызывается фоновой очисткой ретенции. Курсор старше окна получает
    /// <c>409 sync.cursor.reset</c>, поэтому удалённые tombstone уже не нужны: клиент
    /// всё равно сделает полную синхронизацию. Свежие строки не трогаются.
    /// </remarks>
    /// <param name="cutoff">Момент отсечения в UTC: удаляются строки с <c>deleted_at &lt; cutoff</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<int> DeleteOlderThanAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken = default);
}
